using Merconiq.Core.Services;

namespace Merconiq.Tests.Core.Services;

public sealed class LedgerCashScopePolicyTests
{
    private static readonly DateOnly Jan1 = new(2026, 1, 1), Jan31 = new(2026, 1, 31);
    private static readonly DateOnly Feb1 = new(2026, 2, 1), Feb28 = new(2026, 2, 28);

    [Fact]
    public void ResolvesHistoricalScopeWithoutUsingOtherTenantsOrCompanies()
    {
        var history = new[]
        {
            Revision(2, Feb1, Feb28, [7, 8]),
            Revision(1, Jan1, Jan31, [7, 5]),
            Revision(3, Jan1, Jan31, [99]) with { TenantId = "other" },
            Revision(4, Jan1, Jan31, [98]) with { CompanyId = 2 }
        };
        var january = LedgerCashScopePolicy.Resolve("tenant", 1, Jan1, Jan31, history);
        var february = LedgerCashScopePolicy.Resolve("tenant", 1, Feb1, Feb28, history);

        Assert.Equal(1, january.RevisionId);
        Assert.Equal([5, 7], january.AccountIds);
        Assert.Equal(2, february.RevisionId);
        Assert.Equal([7, 8], february.AccountIds);
    }

    [Fact]
    public void RefusesToCombineAdjacentRevisionsAsPartOfOneReport()
    {
        Assert.Throws<InvalidOperationException>(() => LedgerCashScopePolicy.Resolve("tenant", 1, Jan31, Feb1,
            [Revision(1, Jan1, Jan31, [7]), Revision(2, Feb1, Feb28, [8])]));
    }

    [Fact]
    public void RefusesOverlapsIncludingASharedBoundaryDay()
    {
        Assert.Throws<ArgumentException>(() => LedgerCashScopePolicy.Resolve("tenant", 1, Jan1, Jan31,
            [Revision(1, Jan1, Jan31, [7]), Revision(2, Jan31, Feb28, [8])]));
    }

    [Fact]
    public void RefusesToUseAForeignOrOutOfPeriodPolicyAsFallback()
    {
        Assert.Throws<InvalidOperationException>(() => LedgerCashScopePolicy.Resolve("tenant", 1, Jan1, Jan31,
            [Revision(1, Feb1, Feb28, [7]), Revision(2, Jan1, Jan31, [9]) with { TenantId = "other" }]));
    }

    [Fact]
    public void RefusesDuplicateOrInvalidAccounts()
    {
        Assert.Throws<ArgumentException>(() => LedgerCashScopePolicy.Resolve("tenant", 1, Jan1, Jan31,
            [Revision(1, Jan1, Jan31, [7, 7])]));
        Assert.Throws<ArgumentException>(() => LedgerCashScopePolicy.Resolve("tenant", 1, Jan1, Jan31,
            [Revision(1, Jan1, Jan31, [0])]));
    }

    [Fact]
    public void ResolvedAccountsAreIndependentOfTheSuppliedCollection()
    {
        int[] ids = [7];
        var result = LedgerCashScopePolicy.Resolve("tenant", 1, Jan1, Jan31,
            [Revision(1, Jan1, Jan31, ids)]);
        ids[0] = 1000;
        Assert.Equal(7, Assert.Single(result.AccountIds));
    }

    private static LedgerCashScopeRevision Revision(int id, DateOnly from, DateOnly through, int[] accounts) =>
        new(id, "tenant", 1, from, through, accounts);
}
