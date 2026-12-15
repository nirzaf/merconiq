namespace Merconiq.Core.Entities;

/// <summary>Recorded evidence review, separate from cash classification and from report calculation.</summary>
public sealed class LedgerDepreciationReview
{
    public long Id { get; init; }
    public string TenantId { get; init; } = string.Empty;
    public int CompanyId { get; init; }
    public int LedgerCashScopeId { get; init; }
    public int JournalLineId { get; init; }
    public int JournalEntryId { get; init; }
    public long? SupersedesReviewId { get; init; }
    public Guid RequestId { get; init; }
    public string ActorId { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public bool Approved { get; init; }
    public DateTimeOffset RecordedAt { get; private set; }
}
