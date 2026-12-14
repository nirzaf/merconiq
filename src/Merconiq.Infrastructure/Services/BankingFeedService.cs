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
        var selected = ValidateCashScope(companyId, fromDate, toDate, accountIds);

        // One statement: account ownership and both balances are read from the same PostgreSQL snapshot.
        // Historical reports may explicitly include an inactive account; guessing from names or using
        // today's role mappings would silently redefine the historical scope.
        var balances = await SelectedAssetAccounts(companyId, selected)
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

        EnsureCashAccountsFound(balances.Count, selected.Length);

        return new LedgerCashReconciliation(companyId, fromDate, toDate, selected,
            balances.Sum(balance => balance.Opening), balances.Sum(balance => balance.Closing));
    }

    public async Task<LedgerCashEvidence> ReadLedgerCashEvidenceAsync(
        int companyId,
        DateOnly fromDate,
        DateOnly toDate,
        IReadOnlyCollection<int> accountIds,
        CancellationToken cancellationToken = default)
    {
        var selected = ValidateCashScope(companyId, fromDate, toDate, accountIds);
        var accounts = SelectedAssetAccounts(companyId, selected);
        var lines = context.JournalLines.AsNoTracking()
            .Where(line => line.CompanyId == companyId && line.JournalEntry.CompanyId == companyId
                && accounts.Any(account => account.Id == line.ChartOfAccountId));

        var opening = accounts.Select(account => new
        {
            IsOpening = true,
            AccountId = account.Id,
            JournalId = (int?)null,
            LineId = (int?)null,
            LineNumber = (int?)null,
            Date = (DateOnly?)null,
            ReversalOf = (int?)null,
            OriginalLineId = (int?)null,
            Debit = lines.Where(line => line.ChartOfAccountId == account.Id && line.JournalEntry.PostingDate < fromDate)
                .Sum(line => (decimal?)(line.Debit - line.Credit)) ?? 0m,
            Credit = 0m,
            JournalDebit = 0m,
            JournalCredit = 0m
        });
        var movements = lines
            .Where(line => line.JournalEntry.PostingDate >= fromDate && line.JournalEntry.PostingDate <= toDate)
            .Select(line => new
            {
                IsOpening = false,
                AccountId = line.ChartOfAccountId,
                JournalId = (int?)line.JournalEntryId,
                LineId = (int?)line.Id,
                LineNumber = (int?)line.LineNumber,
                Date = (DateOnly?)line.JournalEntry.PostingDate,
                ReversalOf = line.JournalEntry.ReversalOfJournalEntryId,
                // The posting kernel preserves line order and reverses debit and credit.
                // Match the immutable original journal and exact mirror, not amount alone.
                // Its date may be outside the report window.
                OriginalLineId = line.JournalEntry.ReversalOfJournalEntryId == null ? null
                    : context.JournalLines.Where(original => original.TenantId == line.TenantId
                        && original.CompanyId == companyId && original.JournalEntry.CompanyId == companyId
                        && original.JournalEntryId == line.JournalEntry.ReversalOfJournalEntryId
                        && original.LineNumber == line.LineNumber
                        && original.ChartOfAccountId == line.ChartOfAccountId
                        && original.Debit == line.Credit && original.Credit == line.Debit)
                        .Select(original => (int?)original.Id).FirstOrDefault(),
                line.Debit,
                line.Credit,
                JournalDebit = line.JournalEntry.TotalDebit,
                JournalCredit = line.JournalEntry.TotalCredit
            });

        // A single SQL snapshot keeps the opening balances, scoped-account validation
        // and the journal detail consistent even while another transaction posts.
        var evidence = await opening.Concat(movements).ToListAsync(cancellationToken);
        var openingRows = evidence.Where(row => row.IsOpening).ToArray();
        EnsureCashAccountsFound(openingRows.Length, selected.Length);

        var journalMovements = evidence.Where(row => !row.IsOpening)
            .GroupBy(row => new { row.JournalId, row.Date, row.ReversalOf, row.JournalDebit, row.JournalCredit })
            .Select(group => new LedgerCashJournalMovement(group.Key.JournalId!.Value, group.Key.Date!.Value,
                group.Key.ReversalOf, group.Sum(row => row.Debit), group.Sum(row => row.Credit),
                group.Key.JournalDebit, group.Key.JournalCredit)
            {
                CashLines = group.OrderBy(row => row.LineNumber)
                    .Select(row => new LedgerCashLineEvidence(row.LineId!.Value, row.LineNumber!.Value,
                        row.AccountId, row.Debit, row.Credit)
                    {
                        ReversalOfJournalLineId = row.OriginalLineId
                    }).ToArray()
            })
            .OrderBy(row => row.PostingDate).ThenBy(row => row.JournalEntryId).ToArray();
        var openingBalance = openingRows.Sum(row => row.Debit);
        return new LedgerCashEvidence(
            new LedgerCashReconciliation(companyId, fromDate, toDate, selected, openingBalance,
                openingBalance + journalMovements.Sum(row => row.NetMovement)),
            journalMovements) { TenantId = context.CurrentTenantId };
    }

    private static int[] ValidateCashScope(
        int companyId, DateOnly fromDate, DateOnly toDate, IReadOnlyCollection<int> accountIds)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        if (companyId <= 0 || fromDate > toDate)
            throw new FinancePostingValidationException("A valid company and ordered reconciliation dates are required.");

        var selected = accountIds.Distinct().Order().ToArray();
        if (selected.Length == 0 || selected.Any(id => id <= 0))
            throw new FinancePostingValidationException("Select at least one valid cash account.");
        return selected;
    }

    private IQueryable<ChartOfAccount> SelectedAssetAccounts(int companyId, int[] selected) =>
        context.ChartOfAccounts.AsNoTracking()
            .Where(account => account.CompanyId == companyId && selected.Contains(account.Id)
                && !account.IsGroupAccount && account.AccountClass == AccountClass.Asset);

    private static void EnsureCashAccountsFound(int actual, int requested)
    {
        if (actual != requested)
            throw new FinancePostingValidationException("All selected cash accounts must be company asset ledger accounts.");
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
