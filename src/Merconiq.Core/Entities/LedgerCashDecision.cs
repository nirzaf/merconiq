using Merconiq.Core.Services;

namespace Merconiq.Core.Entities;

/// <summary>One append-only classification, correction, or withdrawal bound to a published cash scope.</summary>
public sealed class LedgerCashDecision
{
    public long Id { get; set; }
    public required string TenantId { get; init; }
    public int CompanyId { get; init; }
    public int LedgerCashScopeId { get; init; }
    public int JournalLineId { get; init; }
    public long? SupersedesDecisionId { get; init; }
    /// <summary>Set by PostgreSQL at insertion; not a caller-supplied cutoff.</summary>
    public DateTimeOffset RecordedAt { get; private set; }
    public LedgerCashCategory? Category { get; init; }
    public required string ActorId { get; init; }
    public Guid? RequestId { get; init; }
    public required string Reason { get; init; }
}
