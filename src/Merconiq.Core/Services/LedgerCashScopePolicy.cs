namespace Merconiq.Core.Services;

/// <summary>A cash account designation from an already approved and scoped source.
/// All effective dates are inclusive; no account is inferred from its name or current role.</summary>
public sealed record LedgerCashScopeRevision(
    int RevisionId, string TenantId, int CompanyId,
    DateOnly EffectiveFrom, DateOnly EffectiveThrough, IReadOnlyList<int> AccountIds);

/// <summary>Resolves a fixed historical cash scope without authorizing the caller or
/// treating additions and removals to the scope as cash flows.</summary>
public static class LedgerCashScopePolicy
{
    public static LedgerCashScopeRevision Resolve(
        string tenantId, int companyId, DateOnly fromDate, DateOnly toDate,
        IReadOnlyCollection<LedgerCashScopeRevision> approvedRevisions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(approvedRevisions);
        if (companyId <= 0 || fromDate > toDate)
            throw new ArgumentException("A positive company ID and ordered reporting dates are required.");

        var scoped = approvedRevisions.Where(r => r.TenantId == tenantId && r.CompanyId == companyId)
            .OrderBy(r => r.EffectiveFrom).ToArray();

        LedgerCashScopeRevision? covering = null;
        LedgerCashScopeRevision? previous = null;
        var ids = new HashSet<int>();
        foreach (var revision in scoped)
        {
            if (revision.RevisionId <= 0 || !ids.Add(revision.RevisionId)
                || revision.EffectiveFrom > revision.EffectiveThrough
                || revision.AccountIds is null || revision.AccountIds.Count == 0
                || revision.AccountIds.Any(id => id <= 0)
                || revision.AccountIds.Distinct().Count() != revision.AccountIds.Count)
                throw new ArgumentException("The approved cash scope revision is malformed.", nameof(approvedRevisions));
            if (previous is not null && previous.EffectiveThrough >= revision.EffectiveFrom)
                throw new ArgumentException("Approved cash scope revisions overlap.", nameof(approvedRevisions));

            if (revision.EffectiveFrom <= fromDate && revision.EffectiveThrough >= toDate)
                covering = revision;

            previous = revision;
        }

        if (covering is null)
            throw new InvalidOperationException(
                "No single approved cash scope covers the reporting period. Split the reporting dates at a scope boundary or obtain a covering policy.");

        return covering with { AccountIds = Array.AsReadOnly(covering.AccountIds.Order().ToArray()) };
    }
}
