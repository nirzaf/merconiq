namespace Merconiq.Core.Entities;

/// <summary>Posting-time evidence of the inventory and GRNI accounts used for valued goods intake.</summary>
public sealed class GoodsReceiptInventoryOrigin
{
    public int JournalEntryId { get; init; }
    public string TenantId { get; init; } = string.Empty;
    public int CompanyId { get; init; }
    public int GoodsReceiptId { get; init; }
    public int InventoryAccountId { get; init; }
    public int GrniAccountId { get; init; }
}
