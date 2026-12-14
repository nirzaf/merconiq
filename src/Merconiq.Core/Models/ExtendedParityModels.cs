using Merconiq.Core.Entities;

namespace Merconiq.Core.Models;

// Serial Numbers
public sealed record RegisterSerialRequest(
    int CompanyId,
    int ItemId,
    int LocationId,
    IReadOnlyList<string> SerialNumbers,
    int? GoodsReceiptLineId = null,
    int? WarrantyMonths = 12);

public sealed record DeliverSerialRequest(
    int CompanyId,
    int ItemId,
    int LocationId,
    int CustomerId,
    IReadOnlyList<string> SerialNumbers,
    int? DeliveryNoteLineId = null);

public sealed record SerialHistoryResult(
    string SerialNo,
    int ItemId,
    SerialNumberStatus Status,
    int? LocationId,
    DateOnly? WarrantyExpiryDate,
    int? CustomerId);

// FIFO Valuation
public sealed record ConsumedLayerDetail(
    int LayerId,
    int ConsumedQuantity,
    decimal UnitCost,
    decimal LayerTotal);

public sealed record FifoConsumptionResult(
    decimal TotalCost,
    decimal AverageUnitCost,
    IReadOnlyList<ConsumedLayerDetail> Layers);

// Auto-Reorder
public sealed record SetReorderRuleRequest(
    int CompanyId,
    int ItemId,
    int LocationId,
    int ReorderLevel,
    int ReorderQuantity);

public sealed record AutoReorderTriggerSummary(
    int EvaluatedCount,
    int TriggeredCount,
    IReadOnlyList<MaterialRequestResult> CreatedRequisitions);

// Workstations & Job Cards
public sealed record CreateWorkstationRequest(
    int CompanyId,
    string Name,
    decimal HourlyRate,
    decimal CapacityHours = 8m);

public sealed record CreateRoutingOperationRequest(
    int CompanyId,
    string OperationName,
    int WorkstationId,
    int StandardDurationMinutes,
    decimal CostPerHour);

public sealed record CreateJobCardRequest(
    int CompanyId,
    int WorkOrderId,
    int RoutingOperationId,
    string Technician);

public sealed record CompleteJobCardRequest(
    int JobCardId,
    int ActualMinutes);

// Banking & Cash Flow
public sealed record ImportBankStatementLine(
    DateOnly TransactionDate,
    string Reference,
    string Payee,
    decimal Amount);

public sealed record ImportBankStatementRequest(
    int CompanyId,
    int BankAccountId,
    string FileName,
    BankStatementFormat Format,
    DateOnly StatementDate,
    decimal OpeningBalance,
    decimal ClosingBalance,
    IReadOnlyList<ImportBankStatementLine> Lines);

/// <summary>
/// Ledger balances for the explicitly selected accounts, in company base currency.
/// This reconciles movements; it does not classify operating, investing or financing flows.
/// </summary>
public sealed record LedgerCashReconciliation(
    int CompanyId,
    DateOnly FromDate,
    DateOnly ToDate,
    IReadOnlyList<int> AccountIds,
    decimal OpeningBalance,
    decimal ClosingBalance)
{
    public decimal NetMovement => ClosingBalance - OpeningBalance;
}

/// <summary>An immutable cash line that a reviewed allocation can reference directly.</summary>
public sealed record LedgerCashLineEvidence(
    int JournalLineId,
    int LineNumber,
    int ChartOfAccountId,
    decimal Debit,
    decimal Credit)
{
    /// <summary>The matching original line for a posted reversal, even outside the report period.
    /// A null value grants no basis for inheriting a cash-flow classification.</summary>
    public int? ReversalOfJournalLineId { get; init; }
}

/// <summary>Posted cash legs for one journal before any cash-flow classification.</summary>
public sealed record LedgerCashJournalMovement(
    int JournalEntryId,
    DateOnly PostingDate,
    int? ReversalOfJournalEntryId,
    decimal CashDebit,
    decimal CashCredit,
    decimal JournalDebit,
    decimal JournalCredit)
{
    public IReadOnlyList<LedgerCashLineEvidence> CashLines { get; init; } = Array.Empty<LedgerCashLineEvidence>();
    public decimal NetMovement => CashDebit - CashCredit;

    // A zero cash net can still hide offsetting cash and noncash legs on a compound journal.
    // Only compare against the immutable posted header totals, never description or account names.
    public bool IsEntirelyWithinCashScope =>
        CashDebit > 0m && CashDebit == CashCredit && CashDebit == JournalDebit && CashCredit == JournalCredit;
}

/// <summary>One ledger snapshot with balances and the in-period entries that explain them.</summary>
public sealed record LedgerCashEvidence(
    LedgerCashReconciliation Reconciliation,
    IReadOnlyList<LedgerCashJournalMovement> JournalMovements)
{
    /// <summary>The tenant bound by the ledger reader, not taken from review input.</summary>
    public string? TenantId { get; init; }
}

public sealed record CashFlowStatementReport(
    int CompanyId,
    DateOnly FromDate,
    DateOnly ToDate,
    decimal NetIncome,
    decimal OperatingCashFlow,
    decimal InvestingCashFlow,
    decimal FinancingCashFlow,
    decimal NetCashChange);

// Subcontracting, Commissions, Dunning
public sealed record CreateSubcontractingOrderRequest(
    int CompanyId,
    int SupplierId,
    int FinishedItemId,
    int Quantity,
    decimal ServiceRate,
    IReadOnlyList<(int ComponentItemId, decimal RequiredQuantity)> Components);

public sealed record CalculateCommissionRequest(
    int CompanyId,
    string PartnerName,
    int SalesInvoiceId,
    decimal CommissionPercentage);

public sealed record IssueDunningNoticeRequest(
    int CompanyId,
    int SalesInvoiceId,
    DunningLevel Level,
    decimal LateFee,
    decimal Interest);
