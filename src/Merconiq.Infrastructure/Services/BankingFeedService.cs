using Merconiq.Core.Entities;
using Merconiq.Core.Exceptions;
using Merconiq.Core.Interfaces;
using Merconiq.Core.Models;
using Merconiq.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Merconiq.Infrastructure.Services;

public sealed class BankingFeedService(
    InventoryDbContext context,
    ILogger<BankingFeedService> logger) : IBankingFeedService
{
    public async Task<BankStatementFile> ImportStatementAsync(
        ImportBankStatementRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CompanyId <= 0 || request.BankAccountId <= 0)
            throw new FinancePostingValidationException("CompanyId and BankAccountId are required.");
        if (request.Lines.Count == 0)
            throw new FinancePostingValidationException("At least one statement line is required.");

        var file = new BankStatementFile
        {
            CompanyId = request.CompanyId,
            BankAccountId = request.BankAccountId,
            FileName = request.FileName.Trim(),
            Format = request.Format,
            StatementDate = request.StatementDate,
            OpeningBalance = request.OpeningBalance,
            ClosingBalance = request.ClosingBalance,
            Status = BankStatementFileStatus.Imported
        };

        foreach (var line in request.Lines)
        {
            file.Transactions.Add(new BankStatementTransaction
            {
                TransactionDate = line.TransactionDate,
                Reference = line.Reference.Trim(),
                Payee = line.Payee.Trim(),
                Amount = line.Amount,
                IsMatched = false
            });
        }

        context.BankStatementFiles.Add(file);
        await context.SaveChangesAsAsync(actor, cancellationToken);
        logger.LogInformation("Imported bank statement {FileName} with {Count} transactions", file.FileName, file.Transactions.Count);
        return file;
    }

    public async Task<LedgerCashReconciliation> ReconcileLedgerCashAsync(
        int companyId,
        DateOnly fromDate,
        DateOnly toDate,
        IReadOnlyCollection<int> accountIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        if (companyId <= 0 || fromDate > toDate)
            throw new FinancePostingValidationException("A valid company and ordered reconciliation dates are required.");

        var selected = accountIds.Distinct().Order().ToArray();
        if (selected.Length == 0 || selected.Any(id => id <= 0))
            throw new FinancePostingValidationException("Select at least one valid cash account.");

        // One statement: account ownership and both balances are read from the same PostgreSQL snapshot.
        // Historical reports may explicitly include an inactive account; guessing from names or using
        // today's role mappings would silently redefine the historical scope.
        var balances = await context.ChartOfAccounts.AsNoTracking()
            .Where(account => account.CompanyId == companyId && selected.Contains(account.Id)
                && !account.IsGroupAccount && account.AccountClass == AccountClass.Asset)
            .Select(account => new
            {
                Opening = context.JournalLines
                    .Where(line => line.CompanyId == companyId && line.ChartOfAccountId == account.Id
                        && line.JournalEntry.CompanyId == companyId && line.JournalEntry.PostingDate < fromDate)
                    .Sum(line => (decimal?)(line.Debit - line.Credit)) ?? 0m,
                Closing = context.JournalLines
                    .Where(line => line.CompanyId == companyId && line.ChartOfAccountId == account.Id
                        && line.JournalEntry.CompanyId == companyId && line.JournalEntry.PostingDate <= toDate)
                    .Sum(line => (decimal?)(line.Debit - line.Credit)) ?? 0m
            })
            .ToListAsync(cancellationToken);

        if (balances.Count != selected.Length)
            throw new FinancePostingValidationException("All selected cash accounts must be company asset ledger accounts.");

        return new LedgerCashReconciliation(companyId, fromDate, toDate, selected,
            balances.Sum(balance => balance.Opening), balances.Sum(balance => balance.Closing));
    }

    public async Task<CashFlowStatementReport> GenerateCashFlowStatementAsync(
        int companyId,
        DateOnly fromDate,
        DateOnly toDate,
        CancellationToken cancellationToken = default)
    {
        if (companyId <= 0)
            throw new FinancePostingValidationException("A valid CompanyId is required.");

        // Operating activities: Customer receipts vs Supplier/Operating payments
        var payments = await context.PaymentEntries
            .Where(p => p.CompanyId == companyId && p.PostingDate >= fromDate && p.PostingDate <= toDate)
            .ToListAsync(cancellationToken);

        var receiptsTotal = payments.Where(p => p.PaymentType == PaymentEntryType.Receive).Sum(p => p.Amount);
        var paymentsTotal = payments.Where(p => p.PaymentType == PaymentEntryType.Pay).Sum(p => p.Amount);

        var operatingCashFlow = receiptsTotal - paymentsTotal;

        // Investing activities: Fixed asset purchases or disposals
        var assetCapitalizations = await context.FixedAssets
            .Where(a => a.CompanyId == companyId && a.AcquisitionDate >= fromDate && a.AcquisitionDate <= toDate)
            .SumAsync(a => (decimal?)a.CostAmount, cancellationToken) ?? 0m;
        var investingCashFlow = -assetCapitalizations;

        // Financing activities
        var financingCashFlow = 0m;

        var netChange = operatingCashFlow + investingCashFlow + financingCashFlow;

        return new CashFlowStatementReport(
            companyId,
            fromDate,
            toDate,
            NetIncome: operatingCashFlow,
            OperatingCashFlow: operatingCashFlow,
            InvestingCashFlow: investingCashFlow,
            FinancingCashFlow: financingCashFlow,
            NetCashChange: netChange);
    }
}
