using Merconiq.Core.Models;

namespace Merconiq.Core.Services;

public enum LedgerCashCategory
{
    Operating,
    Investing,
    Financing
}

/// <summary>An already approved cash-line assignment supplied by a trusted review reader.
/// This record does not persist approval or establish that its caller has authority.</summary>
public sealed record ApprovedLedgerCashLineAssignment(
    string TenantId, int CompanyId, int ScopeRevisionId, int JournalLineId, LedgerCashCategory Category);

public readonly record struct LedgerCashGross(decimal Receipts, decimal Payments)
{
    public decimal Net => Receipts - Payments;

    internal LedgerCashGross Add(LedgerCashLineEvidence line) =>
        new(Receipts + line.Debit, Payments + line.Credit);
}

public sealed record LedgerCashClassificationResult(
    LedgerCashReconciliation Reconciliation,
    LedgerCashGross Operating,
    LedgerCashGross Investing,
    LedgerCashGross Financing,
    LedgerCashGross Unclassified,
    LedgerCashGross InternalTransfers)
{
    public bool IsFullyClassified => Unclassified == default;
}

/// <summary>Summarizes exact cash-line assignments in a single ledger snapshot.
/// The caller must supply assignments authorized for that company, scope and period.
/// This calculator grants no approval, infers no reversal linkage and persists nothing.</summary>
public static class LedgerCashClassification
{
    /// <summary>Applies the approved review state recorded by the cutoff to the supplied ledger snapshot.
    /// The trusted reader must supply full decision chains for lines in that snapshot only.
    /// The cutoff applies to reviews, not to the time at which the ledger snapshot was taken.</summary>
    public static LedgerCashClassificationResult CalculateReviewedAsOf(
        LedgerCashEvidence evidence, LedgerCashScopeRevision approvedScope, DateTimeOffset reviewCutoff,
        IReadOnlyCollection<LedgerCashReviewDecision> reviewHistory)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(reviewHistory);

        var cashLines = evidence.JournalMovements.SelectMany(j => j.CashLines)
            .Select(line => line.JournalLineId).ToHashSet();
        if (reviewHistory.Any(d => d.RecordedAt <= reviewCutoff && !cashLines.Contains(d.JournalLineId)))
            throw new ArgumentException("The review history contains a decision outside this ledger snapshot.",
                nameof(reviewHistory));

        return CalculateReviewed(evidence, approvedScope,
            LedgerCashReviewHistory.ResolveAsOf(approvedScope, reviewCutoff, reviewHistory));
    }

    /// <summary>Matches already-approved scope and classifications to one tenant-bound
    /// snapshot. Missing assignments, including reversals, stay unclassified.</summary>
    public static LedgerCashClassificationResult CalculateReviewed(
        LedgerCashEvidence evidence,
        LedgerCashScopeRevision approvedScope,
        IReadOnlyCollection<ApprovedLedgerCashLineAssignment> approvedAssignments)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(approvedScope);
        ArgumentNullException.ThrowIfNull(approvedAssignments);
        if (string.IsNullOrWhiteSpace(evidence.TenantId))
            throw new ArgumentException("Reviewed classification requires a tenant-bound ledger snapshot.", nameof(evidence));

        var period = evidence.Reconciliation;
        var scope = LedgerCashScopePolicy.Resolve(
            evidence.TenantId, period.CompanyId, period.FromDate, period.ToDate, [approvedScope]);
        if (period.AccountIds.Count != scope.AccountIds.Count
            || !period.AccountIds.ToHashSet().SetEquals(scope.AccountIds))
            throw new ArgumentException("The approved account scope does not match the snapshot.", nameof(approvedScope));

        var assignments = new Dictionary<int, LedgerCashCategory>();
        foreach (var assignment in approvedAssignments)
        {
            if (assignment.TenantId != evidence.TenantId || assignment.CompanyId != period.CompanyId
                || assignment.ScopeRevisionId != scope.RevisionId)
                throw new ArgumentException("The assignment does not belong to this tenant, company, and scope.",
                    nameof(approvedAssignments));
            if (!assignments.TryAdd(assignment.JournalLineId, assignment.Category))
                throw new ArgumentException("A cash line must have a single active approved assignment.",
                    nameof(approvedAssignments));
        }

        return Calculate(evidence, assignments);
    }

    public static LedgerCashClassificationResult Calculate(
        LedgerCashEvidence evidence,
        IReadOnlyDictionary<int, LedgerCashCategory> assignments)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assignments);

        var period = evidence.Reconciliation;
        var accountIds = period.AccountIds.ToHashSet();
        var journals = new HashSet<int>();
        var seenLines = new HashSet<int>();
        int appliedCount = 0;
        LedgerCashGross operating = default, investing = default, financing = default,
            unclassified = default, transfers = default;

        foreach (var journal in evidence.JournalMovements)
        {
            if (journal.JournalEntryId <= 0 || !journals.Add(journal.JournalEntryId)
                || journal.PostingDate < period.FromDate || journal.PostingDate > period.ToDate
                || journal.JournalDebit != journal.JournalCredit || journal.CashDebit > journal.JournalDebit
                || journal.CashCredit > journal.JournalCredit || journal.CashLines.Count == 0)
                throw new ArgumentException("Journal evidence is inconsistent with this ledger snapshot.", nameof(evidence));

            LedgerCashGross journalGross = default;
            foreach (var line in journal.CashLines)
            {
                if (line.JournalLineId <= 0 || !seenLines.Add(line.JournalLineId)
                    || !accountIds.Contains(line.ChartOfAccountId) || line.Debit < 0m || line.Credit < 0m
                    || (line.Debit == 0m) == (line.Credit == 0m))
                    throw new ArgumentException("Cash line evidence is invalid or duplicated.", nameof(evidence));

                journalGross = journalGross.Add(line);
                var classified = assignments.TryGetValue(line.JournalLineId, out var category);
                if (journal.IsEntirelyWithinCashScope)
                {
                    if (classified)
                        throw new ArgumentException("An internal cash transfer cannot receive an external classification.", nameof(assignments));
                    transfers = transfers.Add(line);
                    continue;
                }

                if (!classified)
                {
                    unclassified = unclassified.Add(line);
                    continue;
                }

                appliedCount++;
                switch (category)
                {
                    case LedgerCashCategory.Operating: operating = operating.Add(line); break;
                    case LedgerCashCategory.Investing: investing = investing.Add(line); break;
                    case LedgerCashCategory.Financing: financing = financing.Add(line); break;
                    default: throw new ArgumentOutOfRangeException(nameof(assignments), "Unknown cash-flow category.");
                }
            }

            if (journalGross != new LedgerCashGross(journal.CashDebit, journal.CashCredit))
                throw new ArgumentException("Cash line amounts do not reconcile to their journal.", nameof(evidence));
        }

        if (appliedCount != assignments.Count)
            throw new ArgumentException("Every assignment must identify a cash line in this snapshot.", nameof(assignments));
        if (operating.Net + investing.Net + financing.Net + unclassified.Net != period.NetMovement)
            throw new ArgumentException("Cash movements do not reconcile to opening and closing cash.", nameof(evidence));

        return new(period, operating, investing, financing, unclassified, transfers);
    }
}
