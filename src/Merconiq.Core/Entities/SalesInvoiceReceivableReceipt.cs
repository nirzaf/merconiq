namespace Merconiq.Core.Entities;

/// <summary>Posting-time evidence of the receivable account used on a new sales invoice journal.</summary>
public sealed class SalesInvoiceReceivableReceipt
{
    public int JournalEntryId { get; init; }
    public string TenantId { get; init; } = string.Empty;
    public int CompanyId { get; init; }
    public int SalesInvoiceId { get; init; }
    public int ReceivableAccountId { get; init; }
}
