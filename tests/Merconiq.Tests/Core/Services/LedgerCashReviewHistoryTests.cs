using Merconiq.Core.Services;

namespace Merconiq.Tests.Core.Services;

public sealed class LedgerCashReviewHistoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly LedgerCashScopeRevision Scope = new(
        3, "audit-tenant", 2, new(2026, 1, 1), new(2026, 12, 31), [7]);

    [Fact]
    public void HistoricalCutoffsPreserveEarlierResultsAroundCorrectionsAndWithdrawals()
    {
        var original = Entry(1, 9, null, 1, LedgerCashCategory.Operating);
        var correction = Entry(2, 9, 1, 2, LedgerCashCategory.Financing);
        var withdrawal = Entry(3, 9, 2, 3, null);
        var replacement = Entry(4, 9, 3, 4, LedgerCashCategory.Investing);
        LedgerCashReviewDecision[] history = [replacement, withdrawal, original, correction];

        Assert.Empty(LedgerCashReviewHistory.ResolveAsOf(Scope, Start, history));
        Assert.Equal(LedgerCashCategory.Operating, At(1));
        Assert.Equal(LedgerCashCategory.Financing, At(2));
        Assert.Empty(LedgerCashReviewHistory.ResolveAsOf(Scope, Start.AddHours(3), history));
        Assert.Equal(LedgerCashCategory.Investing, At(4));

        LedgerCashCategory At(int hour) =>
            Assert.Single(LedgerCashReviewHistory.ResolveAsOf(Scope, Start.AddHours(hour), history)).Category;
    }

    [Fact]
    public void ProjectsIndependentLinesInStableOrderAndTreatsEquivalentTimeZonesAlike()
    {
        var history = new[] { Entry(1, 9, null, 1), Entry(2, 8, null, 1) };
        var result = LedgerCashReviewHistory.ResolveAsOf(Scope, Start.AddHours(1).ToOffset(TimeSpan.FromHours(3)), history);
        Assert.Equal([8, 9], result.Select(x => x.JournalLineId));
        Assert.All(result, x => Assert.Equal((Scope.TenantId, Scope.CompanyId, Scope.RevisionId),
            (x.TenantId, x.CompanyId, x.ScopeRevisionId)));
    }

    [Fact]
    public void RefusesOrphanCrossLineTieAndForkedCorrections()
    {
        var initial = Entry(1, 9, null, 1);
        var correction = Entry(2, 9, 1, 2);
        LedgerCashReviewDecision[][] badHistories =
        [
            [correction],
            [initial, Entry(2, 10, 1, 2)],
            [initial, Entry(2, 9, 1, 1)],
            [initial, correction, Entry(3, 9, 1, 3)],
            [initial, Entry(1, 10, null, 2)],
            [initial, Entry(2, 9, null, 2)],
            [Entry(1, 9, null, 1, null)],
            [initial, Entry(2, 9, 1, 2, null), Entry(3, 9, 2, 3, null)]
        ];

        foreach (var history in badHistories)
            Assert.Throws<ArgumentException>(() => LedgerCashReviewHistory.ResolveAsOf(Scope, Start.AddHours(3), history));
    }

    [Fact]
    public void RefusesForeignAndMalformedDecisions()
    {
        var initial = Entry(1, 9, null, 1);
        foreach (var bad in new[]
        {
            initial with { TenantId = "another" },
            initial with { CompanyId = 8 },
            initial with { ScopeRevisionId = 7 },
            initial with { JournalLineId = 0 },
            initial with { Category = (LedgerCashCategory)9 }
        })
            Assert.Throws<ArgumentException>(() => LedgerCashReviewHistory.ResolveAsOf(Scope, Start.AddHours(1), [bad]));
    }

    private static LedgerCashReviewDecision Entry(
        long id, int line, long? previous, int hour,
        LedgerCashCategory? category = LedgerCashCategory.Operating) =>
        new(id, Scope.TenantId, Scope.CompanyId, Scope.RevisionId, line, previous, Start.AddHours(hour), category);
}
