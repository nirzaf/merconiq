using Merconiq.Core.Models;
using Merconiq.Core.Services;

namespace Merconiq.Tests.Core.Services;

public sealed class LedgerCashClassificationTests
{
    private static readonly DateOnly January = new(2026, 1, 1);

    [Fact]
    public void ExplicitAssignmentsKeepGrossCompoundActivityAndExcludeInternalTransfers()
    {
        var report = LedgerCashClassification.Calculate(Evidence(), new Dictionary<int, LedgerCashCategory>
        {
            [1] = LedgerCashCategory.Operating, [2] = LedgerCashCategory.Financing,
            [3] = LedgerCashCategory.Financing, [4] = LedgerCashCategory.Investing
        });

        Assert.True(report.IsFullyClassified);
        Assert.Equal(120m, report.Operating.Net);
        Assert.Equal(-40m, report.Investing.Net);
        Assert.Equal(1040m, report.Financing.Net);
        Assert.Equal(1120m, report.Reconciliation.NetMovement);
        Assert.Equal(1620m, report.Reconciliation.ClosingBalance);
        Assert.Equal(new LedgerCashGross(75m, 75m), report.InternalTransfers);
    }

    [Fact]
    public void EqualUnclassifiedReceiptsAndPaymentsStillMakeTheReportIncomplete()
    {
        var report = LedgerCashClassification.Calculate(Evidence(), new Dictionary<int, LedgerCashCategory>
        {
            [1] = LedgerCashCategory.Operating, [2] = LedgerCashCategory.Financing
        });

        Assert.Equal(0m, report.Unclassified.Net);
        Assert.Equal(new LedgerCashGross(40m, 40m), report.Unclassified);
        Assert.False(report.IsFullyClassified);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(99)]
    public void RejectsAssignmentsToInternalTransfersOrUnknownLines(int id)
    {
        Assert.Throws<ArgumentException>(() => LedgerCashClassification.Calculate(
            Evidence(), new Dictionary<int, LedgerCashCategory> { [id] = LedgerCashCategory.Financing }));
    }

    [Fact]
    public void ReversalNeverInheritsAnAssignmentFromAnotherLine()
    {
        var evidence = new LedgerCashEvidence(new(1, January, January.AddMonths(1), [1, 2], 0m, 0m),
            [
                Movement(1, 100m, 0m, 100m, new LedgerCashLineEvidence(1, 1, 1, 100m, 0m)),
                Movement(2, 0m, 100m, 100m, new LedgerCashLineEvidence(2, 1, 1, 0m, 100m))
                    with { ReversalOfJournalEntryId = 1, PostingDate = January.AddMonths(1) }
            ]);
        var report = LedgerCashClassification.Calculate(evidence, new Dictionary<int, LedgerCashCategory>
        {
            [1] = LedgerCashCategory.Financing
        });
        Assert.Equal(100m, report.Financing.Net);
        Assert.Equal(-100m, report.Unclassified.Net);
        Assert.False(report.IsFullyClassified);
    }

    [Fact]
    public void RejectsAStatementThatDoesNotReconcileToTheSnapshot()
    {
        var evidence = Evidence();
        Assert.Throws<ArgumentException>(() => LedgerCashClassification.Calculate(
            evidence with { Reconciliation = evidence.Reconciliation with { ClosingBalance = 1600m } },
            new Dictionary<int, LedgerCashCategory>()));
    }

    [Fact]
    public void ReviewedAssignmentsPreserveBothCompoundCashLegs()
    {
        var report = LedgerCashClassification.CalculateReviewed(
            Evidence() with { TenantId = "tenant-a" }, Scope(),
            [Assignment(3, LedgerCashCategory.Financing), Assignment(4, LedgerCashCategory.Investing)]);

        Assert.Equal(new LedgerCashGross(40m, 0m), report.Financing);
        Assert.Equal(new LedgerCashGross(0m, 40m), report.Investing);
        Assert.Equal(new LedgerCashGross(1120m, 0m), report.Unclassified);
        Assert.False(report.IsFullyClassified);
    }

    [Theory]
    [InlineData("tenant-b", 1, 7, 3)]
    [InlineData("tenant-a", 2, 7, 3)]
    [InlineData("tenant-a", 1, 8, 3)]
    [InlineData("tenant-a", 1, 7, 5)]
    [InlineData("tenant-a", 1, 7, 99)]
    public void ReviewedAssignmentsRejectWrongProvenanceTransfersAndUnknownLines(
        string tenant, int company, int revision, int line)
    {
        Assert.Throws<ArgumentException>(() => LedgerCashClassification.CalculateReviewed(
            Evidence() with { TenantId = "tenant-a" }, Scope(),
            [new(tenant, company, revision, line, LedgerCashCategory.Financing)]));
    }

    [Fact]
    public void ReviewedAssignmentsRejectDuplicates()
    {
        var approval = Assignment(3, LedgerCashCategory.Financing);
        Assert.Throws<ArgumentException>(() => LedgerCashClassification.CalculateReviewed(
            Evidence() with { TenantId = "tenant-a" }, Scope(), [approval, approval]));
    }

    [Fact]
    public void ReviewedAssignmentsRequireABoundSnapshotAndAnExactApprovedScope()
    {
        Assert.Throws<ArgumentException>(() =>
            LedgerCashClassification.CalculateReviewed(Evidence(), Scope(), []));
        var evidence = Evidence() with { TenantId = "tenant-a" };
        Assert.Throws<ArgumentException>(() =>
            LedgerCashClassification.CalculateReviewed(evidence, Scope() with { AccountIds = [1, 3] }, []));
        Assert.Throws<InvalidOperationException>(() =>
            LedgerCashClassification.CalculateReviewed(evidence, Scope() with { TenantId = "tenant-b" }, []));
        Assert.Throws<InvalidOperationException>(() =>
            LedgerCashClassification.CalculateReviewed(evidence, Scope() with { EffectiveThrough = January }, []));
    }

    private static LedgerCashScopeRevision Scope() => new(7, "tenant-a", 1, January, January.AddDays(30), [2, 1]);
    private static ApprovedLedgerCashLineAssignment Assignment(int lineId, LedgerCashCategory category) =>
        new("tenant-a", 1, 7, lineId, category);

    private static LedgerCashEvidence Evidence() =>
        new(new(1, January, January.AddDays(30), [1, 2], 500m, 1620m),
            [
                Movement(1, 120m, 0m, 120m, new LedgerCashLineEvidence(1, 1, 1, 120m, 0m)),
                Movement(2, 1000m, 0m, 1000m, new LedgerCashLineEvidence(2, 1, 1, 1000m, 0m)),
                Movement(3, 40m, 40m, 80m, new(3, 1, 1, 40m, 0m), new(4, 2, 1, 0m, 40m)),
                Movement(4, 75m, 75m, 75m, new(5, 1, 1, 0m, 75m), new(6, 2, 2, 75m, 0m))
            ]);

    private static LedgerCashJournalMovement Movement(
        int id, decimal debit, decimal credit, decimal total, params LedgerCashLineEvidence[] lines) =>
        new(id, January, null, debit, credit, total, total) { CashLines = lines };
}
