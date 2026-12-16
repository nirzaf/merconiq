namespace Merconiq.Core.Entities;

/// <summary>Posting-time account evidence for a fully allocated supplier payment or customer receipt.</summary>
public sealed class PaymentSettlementOrigin
{
    public int JournalEntryId { get; init; }
    public string TenantId { get; init; } = string.Empty;
    public int CompanyId { get; init; }
    public int PaymentEntryId { get; init; }
    public PaymentEntryType PaymentType { get; init; }
    public int TenderAccountId { get; init; }
    public int SettlementAccountId { get; init; }
}
