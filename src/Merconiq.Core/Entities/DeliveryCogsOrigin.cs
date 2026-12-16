namespace Merconiq.Core.Entities;

/// <summary>Posting-time evidence of the COGS debit and inventory credit for a valued delivery.</summary>
public sealed class DeliveryCogsOrigin
{
    public int JournalEntryId { get; init; }
    public string TenantId { get; init; } = string.Empty;
    public int CompanyId { get; init; }
    public int DeliveryNoteId { get; init; }
    public int CostOfGoodsSoldAccountId { get; init; }
    public int InventoryAccountId { get; init; }
}
