using Merconiq.Core.Entities;

namespace Merconiq.Infrastructure.Services;

/// <summary>
/// Exact evidence selected by a trusted caller. This does not establish approval or caller authority.
/// </summary>
public sealed record CashBridgeReviewSelection(
    int CompanyId, int ScopeRevisionId, DateTimeOffset ReviewCutoff,
    CashBridgeCandidateLine Evidence);

/// <summary>A partial accrual-to-cash comparison. A zero gap is not completion or approval.</summary>
public sealed record CashBridgePreviewResult(
    decimal NetProfit, IReadOnlyList<CashBridgePreviewAdjustment> Adjustments,
    IReadOnlyList<int> UnselectedCandidateLineIds, decimal AdjustedAccrualSubtotal,
    decimal ClassifiedOperatingCash, decimal DifferenceToClassifiedOperatingCash,
    decimal UnclassifiedCashReceipts, decimal UnclassifiedCashPayments);

public sealed record CashBridgePreviewAdjustment(int JournalLineId, decimal Amount);

/// <summary>Only effective recorded decisions are listed. Unreviewed selected lines have no decision.</summary>
public sealed record RecordedDepreciationBridgePreview(CashBridgePreviewResult Preview,
    IReadOnlyList<DepreciationBridgeReview> Reviews);

public sealed record DepreciationBridgeReview(int JournalLineId, long ReviewId, bool Approved);

/// <summary>
/// Applies only explicitly selected noncash profit lines to a read-only preview.
/// Working capital, missing classifications and approval are deliberately not inferred.
/// </summary>
public static class CashBridgePreview
{
    public static CashBridgePreviewResult Calculate(ReviewedCashBridgeEvidence snapshot,
        IReadOnlyCollection<CashBridgeReviewSelection> selections)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(selections);

        var reviewed = snapshot.Basis.Reviewed;
        var cash = reviewed.Classifications;
        var period = cash.Reconciliation;
        var profit = snapshot.Basis.ProfitAndLoss;
        if (reviewed.ScopeRevisionId <= 0 || reviewed.ReviewCutoff == default ||
            profit.CompanyId != period.CompanyId || profit.FromDate != period.FromDate ||
            profit.ToDate != period.ToDate)
            throw new ArgumentException("Profit and cash evidence must describe the same company and period.", nameof(snapshot));

        var byId = new Dictionary<int, CashBridgeCandidateLine>();
        foreach (var line in snapshot.CandidateLines)
        {
            if (line.JournalLineId <= 0 || line.JournalEntryId <= 0 || line.AccountId <= 0 ||
                line.PostingDate < period.FromDate || line.PostingDate > period.ToDate ||
                period.AccountIds.Contains(line.AccountId) ||
                line.CurrentAccountClass is not (AccountClass.Income or AccountClass.Expense) ||
                line.Debit < 0m || line.Credit < 0m || (line.Debit == 0m) == (line.Credit == 0m) ||
                !byId.TryAdd(line.JournalLineId, line))
                throw new ArgumentException("Noncash candidate evidence is inconsistent.", nameof(snapshot));
        }

        var applied = new Dictionary<int, CashBridgePreviewAdjustment>();
        foreach (var selected in selections)
        {
            if (selected.CompanyId != period.CompanyId || selected.ScopeRevisionId != reviewed.ScopeRevisionId ||
                selected.ReviewCutoff != reviewed.ReviewCutoff ||
                !byId.TryGetValue(selected.Evidence.JournalLineId, out var current) || current != selected.Evidence ||
                !applied.TryAdd(current.JournalLineId, new(current.JournalLineId, -current.ProfitContribution)))
                throw new ArgumentException("Select distinct, unchanged evidence from this exact company, scope and cutoff.",
                    nameof(selections));
        }

        var adjustments = applied.Values.OrderBy(row => row.JournalLineId).ToArray();
        var subtotal = profit.NetProfit + adjustments.Sum(row => row.Amount);
        return new(profit.NetProfit, adjustments, byId.Keys.Except(applied.Keys).Order().ToArray(),
            subtotal, cash.Operating.Net, cash.Operating.Net - subtotal,
            cash.Unclassified.Receipts, cash.Unclassified.Payments);
    }
}
