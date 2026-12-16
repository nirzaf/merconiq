namespace Merconiq.Core.Entities;

/// <summary>Posting-time evidence of the payable and GRNI clearing accounts on a new purchase invoice journal.</summary>
public sealed class PurchaseInvoicePayableReceipt
{
    public int JournalEntryId { get; init; }
    public string TenantId { get; init; } = string.Empty;
    public int CompanyId { get; init; }
    public int PurchaseInvoiceId { get; init; }
    public int PayableAccountId { get; init; }
    public int GrniAccountId { get; init; }
}
