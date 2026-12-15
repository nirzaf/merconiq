namespace Merconiq.Core.Entities;

/// <summary>Durable origin evidence for a new journal posted by the fixed asset workflow.</summary>
public sealed class FixedAssetDepreciationReceipt
{
    public int JournalEntryId { get; init; }
    public string TenantId { get; init; } = string.Empty;
    public int CompanyId { get; init; }
    public int FixedAssetId { get; init; }
    public int PeriodIndex { get; init; }
}
