namespace Merconiq.Core.Services;

/// <summary>A decision already authorized and recorded by a trusted source.
/// A null category explicitly withdraws the previous classification.</summary>
public sealed record LedgerCashReviewDecision(
    long DecisionId, string TenantId, int CompanyId, int ScopeRevisionId,
    int JournalLineId, long? SupersedesDecisionId, DateTimeOffset RecordedAt,
    LedgerCashCategory? Category);

/// <summary>Projects one cash scope's authorized decision history without modifying it.
/// This policy does not authorize, persist, or backdate a decision.</summary>
public static class LedgerCashReviewHistory
{
    public static IReadOnlyList<ApprovedLedgerCashLineAssignment> ResolveAsOf(
        LedgerCashScopeRevision scope, DateTimeOffset cutoff,
        IReadOnlyCollection<LedgerCashReviewDecision> history)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope.TenantId);
        if (scope.CompanyId <= 0 || scope.RevisionId <= 0 || cutoff == default)
            throw new ArgumentException("A persisted scope and reporting cutoff are required.");

        var seen = new HashSet<long>();
        var current = new Dictionary<int, LedgerCashReviewDecision>();
        foreach (var decision in history.Where(d => d.RecordedAt <= cutoff)
                     .OrderBy(d => d.RecordedAt).ThenBy(d => d.DecisionId))
        {
            if (decision.TenantId != scope.TenantId || decision.CompanyId != scope.CompanyId
                || decision.ScopeRevisionId != scope.RevisionId)
                throw new ArgumentException("The decision does not belong to the selected scope.", nameof(history));
            if (decision.DecisionId <= 0 || !seen.Add(decision.DecisionId)
                || decision.JournalLineId <= 0 || decision.RecordedAt == default
                || (decision.Category is { } category && !Enum.IsDefined(category)))
                throw new ArgumentException("The decision history contains a malformed or duplicate decision.", nameof(history));

            if (current.TryGetValue(decision.JournalLineId, out var previous))
            {
                if (decision.SupersedesDecisionId != previous.DecisionId
                    || decision.RecordedAt <= previous.RecordedAt
                    || (decision.Category is null && previous.Category is null))
                    throw new ArgumentException("The decision does not follow the preceding decision for this line.", nameof(history));
            }
            else if (decision.SupersedesDecisionId is not null || decision.Category is null)
            {
                throw new ArgumentException("Every line must start with an original classification.", nameof(history));
            }

            current[decision.JournalLineId] = decision;
        }

        return Array.AsReadOnly(current.Values
            .Where(d => d.Category.HasValue)
            .OrderBy(d => d.JournalLineId)
            .Select(d => new ApprovedLedgerCashLineAssignment(
                d.TenantId, d.CompanyId, d.ScopeRevisionId, d.JournalLineId, d.Category!.Value))
            .ToArray());
    }
}
