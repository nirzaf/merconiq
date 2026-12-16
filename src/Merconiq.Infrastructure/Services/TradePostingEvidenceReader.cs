using Merconiq.Core.Entities;
using Merconiq.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Merconiq.Infrastructure.Services;

public enum TradePostingEvidenceKind
{
    NoRetainedOrigin,
    ReversalPending,
    ConflictingOrigins,
    GoodsReceipt,
    SupplierInvoice,
    Delivery,
    CustomerInvoice,
    SupplierPayment,
    CustomerReceipt
}

public sealed record TradePostingEvidence(int JournalEntryId, DateOnly PostingDate,
    int? ReversalOfJournalEntryId, TradePostingEvidenceKind Kind, int? DocumentId,
    IReadOnlyList<int> RetainedAccountIds);

public sealed record TradePostingEvidencePage(IReadOnlyList<TradePostingEvidence> Entries, int? NextAfterJournalId);

/// <summary>
/// Bounded, tenant-bound posting provenance for an already authorized internal caller.
/// No current account roles are consulted; neither an origin nor a page establishes approval,
/// completeness, or an amount to apply to a cash-flow report.
/// </summary>
public sealed class TradePostingEvidenceReader(InventoryDbContext context)
{
    public async Task<TradePostingEvidencePage> ReadPageAsync(int companyId, DateOnly from, DateOnly through,
        int afterJournalId, int pageSize, CancellationToken cancellationToken = default)
    {
        if (companyId <= 0 || from > through || afterJournalId < 0 || pageSize is < 1 or > 50)
            throw new ArgumentException("Supply an exact company, ordered dates, nonnegative cursor and a page size from 1 to 50.");
        if (!context.Database.IsNpgsql())
            throw new InvalidOperationException("Trade posting evidence requires PostgreSQL.");

        var tenant = context.CurrentTenantId;
        var journals = context.JournalEntries.AsNoTracking()
            .Where(row => row.TenantId == tenant && row.CompanyId == companyId &&
                row.PostingDate >= from && row.PostingDate <= through && row.Id > afterJournalId)
            .OrderBy(row => row.Id).Take(pageSize + 1);
        var rows = await (
            from journal in journals
            join receipt in context.Set<GoodsReceiptInventoryOrigin>().AsNoTracking()
                on new { JournalEntryId = journal.Id, journal.CompanyId, journal.TenantId }
                equals new { receipt.JournalEntryId, receipt.CompanyId, receipt.TenantId } into receipts
            from receipt in receipts.DefaultIfEmpty()
            join bill in context.Set<PurchaseInvoicePayableReceipt>().AsNoTracking()
                on new { JournalEntryId = journal.Id, journal.CompanyId, journal.TenantId }
                equals new { bill.JournalEntryId, bill.CompanyId, bill.TenantId } into bills
            from bill in bills.DefaultIfEmpty()
            join delivery in context.Set<DeliveryCogsOrigin>().AsNoTracking()
                on new { JournalEntryId = journal.Id, journal.CompanyId, journal.TenantId }
                equals new { delivery.JournalEntryId, delivery.CompanyId, delivery.TenantId } into deliveries
            from delivery in deliveries.DefaultIfEmpty()
            join invoice in context.Set<SalesInvoiceReceivableReceipt>().AsNoTracking()
                on new { JournalEntryId = journal.Id, journal.CompanyId, journal.TenantId }
                equals new { invoice.JournalEntryId, invoice.CompanyId, invoice.TenantId } into invoices
            from invoice in invoices.DefaultIfEmpty()
            join settlement in context.Set<PaymentSettlementOrigin>().AsNoTracking()
                on new { JournalEntryId = journal.Id, journal.CompanyId, journal.TenantId }
                equals new { settlement.JournalEntryId, settlement.CompanyId, settlement.TenantId } into settlements
            from settlement in settlements.DefaultIfEmpty()
            orderby journal.Id
            select new { journal.Id, journal.PostingDate, journal.ReversalOfJournalEntryId,
                Receipt = receipt, Bill = bill, Delivery = delivery, Invoice = invoice, Settlement = settlement })
            .ToArrayAsync(cancellationToken);

        var entries = rows.Take(pageSize).Select(row =>
        {
            TradePostingEvidence Evidence(TradePostingEvidenceKind kind, int? document = null, params int[] accounts)
                => new(row.Id, row.PostingDate, row.ReversalOfJournalEntryId, kind, document, accounts);

            if (row.ReversalOfJournalEntryId.HasValue)
                return Evidence(TradePostingEvidenceKind.ReversalPending);
            var originCount = (row.Receipt is null ? 0 : 1) + (row.Bill is null ? 0 : 1)
                + (row.Delivery is null ? 0 : 1) + (row.Invoice is null ? 0 : 1)
                + (row.Settlement is null ? 0 : 1);
            if (originCount > 1)
                return Evidence(TradePostingEvidenceKind.ConflictingOrigins);
            if (row.Receipt is { } receipt)
                return Evidence(TradePostingEvidenceKind.GoodsReceipt, receipt.GoodsReceiptId, receipt.InventoryAccountId, receipt.GrniAccountId);
            if (row.Bill is { } bill)
                return Evidence(TradePostingEvidenceKind.SupplierInvoice, bill.PurchaseInvoiceId, bill.PayableAccountId, bill.GrniAccountId);
            if (row.Delivery is { } delivery)
                return Evidence(TradePostingEvidenceKind.Delivery, delivery.DeliveryNoteId, delivery.CostOfGoodsSoldAccountId, delivery.InventoryAccountId);
            if (row.Invoice is { } invoice)
                return Evidence(TradePostingEvidenceKind.CustomerInvoice, invoice.SalesInvoiceId, invoice.ReceivableAccountId);
            return row.Settlement switch
            {
                { PaymentType: PaymentEntryType.Pay } payment => Evidence(TradePostingEvidenceKind.SupplierPayment,
                    payment.PaymentEntryId, payment.TenderAccountId, payment.SettlementAccountId),
                { PaymentType: PaymentEntryType.Receive } payment => Evidence(TradePostingEvidenceKind.CustomerReceipt,
                    payment.PaymentEntryId, payment.TenderAccountId, payment.SettlementAccountId),
                _ => Evidence(TradePostingEvidenceKind.NoRetainedOrigin)
            };
        }).ToArray();

        return new(entries, rows.Length > pageSize ? entries[^1].JournalEntryId : null);
    }
}
