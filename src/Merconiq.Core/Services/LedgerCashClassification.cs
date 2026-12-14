using Merconiq.Core.Models;

namespace Merconiq.Core.Services;

public enum LedgerCashCategory
{
    Operating,
    Investing,
    Financing
}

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
