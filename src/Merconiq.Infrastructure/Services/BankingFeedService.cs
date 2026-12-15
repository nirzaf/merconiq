using Merconiq.Core.Entities;
using Merconiq.Core.Exceptions;
using Merconiq.Core.Interfaces;
using Merconiq.Core.Models;
using Merconiq.Core.Services;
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

    /// <summary>Builds a classified snapshot using sealed accounts and recorded reviews.
    /// This repository-level read does not authorize a caller or expose a report endpoint.
    /// The cutoff is for review decisions, not a historical view of journal posting activity.</summary>
    public async Task<ReviewedLedgerCashSnapshot> ReadReviewedLedgerCashAsync(
        int companyId, DateOnly fromDate, DateOnly toDate, DateTimeOffset reviewCutoff,
        CancellationToken cancellationToken = default)
    {
        ValidateReviewedCashRead(companyId, fromDate, toDate, reviewCutoff);
        ReviewedLedgerCashSnapshot? result = null;
        await new UnitOfWork(context).ExecuteInReadSnapshotAsync(async () =>
        {
            result = await ReadReviewedCashWithinSnapshotAsync(companyId, fromDate, toDate,
                reviewCutoff.ToUniversalTime(), cancellationToken);
        }, cancellationToken);
        return result ?? throw new InvalidOperationException("No classified cash snapshot was returned.");
    }

    /// <summary>Reads two nonoverlapping reviewed periods with identical cash-account membership,
    /// under one PostgreSQL snapshot and one recorded-review cutoff. Does not authorize a caller.</summary>
    public async Task<ReviewedLedgerCashComparison> ReadReviewedLedgerCashComparisonAsync(
        int companyId, DateOnly earlierFrom, DateOnly earlierThrough, DateOnly laterFrom, DateOnly laterThrough,
        DateTimeOffset reviewCutoff, CancellationToken cancellationToken = default)
    {
        ValidateReviewedCashRead(companyId, earlierFrom, earlierThrough, reviewCutoff);
        if (laterFrom > laterThrough || earlierThrough >= laterFrom)
            throw new ArgumentException("Comparison periods must be ordered and nonoverlapping.");

        var cutoff = reviewCutoff.ToUniversalTime();
        ReviewedLedgerCashComparison? result = null;
        await new UnitOfWork(context).ExecuteInReadSnapshotAsync(async () =>
        {
            var earlier = await ReadReviewedCashWithinSnapshotAsync(companyId, earlierFrom, earlierThrough,
                cutoff, cancellationToken);
            var later = await ReadReviewedCashWithinSnapshotAsync(companyId, laterFrom, laterThrough,
                cutoff, cancellationToken);
            if (!earlier.Classifications.Reconciliation.AccountIds.SequenceEqual(
                later.Classifications.Reconciliation.AccountIds))
                throw new ReviewedCashScopeMismatchException();

            result = new ReviewedLedgerCashComparison(earlier, later);
        }, cancellationToken);
        return result ?? throw new InvalidOperationException("No reviewed cash comparison was returned.");
    }

    /// <summary>Reads the accrual P&amp;L starting point and reviewed direct cash evidence together.
    /// This does not assign indirect adjustments or authorize a report caller.</summary>
    public async Task<ReviewedCashAccrualBasis> ReadReviewedCashAccrualBasisAsync(
        int companyId, DateOnly fromDate, DateOnly toDate, DateTimeOffset reviewCutoff,
        CancellationToken cancellationToken = default)
    {
        ValidateReviewedCashRead(companyId, fromDate, toDate, reviewCutoff);
        var cutoff = reviewCutoff.ToUniversalTime();
        ReviewedCashAccrualBasis? result = null;
        await new UnitOfWork(context).ExecuteInReadSnapshotAsync(async () =>
        {
            var reviewed = await ReadReviewedCashWithinSnapshotAsync(companyId, fromDate, toDate, cutoff, cancellationToken);
            var profitAndLoss = await new FinanceStatementService(context)
                .GetProfitAndLossAsync(companyId, fromDate, toDate, cancellationToken);
            result = new ReviewedCashAccrualBasis(reviewed, profitAndLoss);
        }, cancellationToken);
        return result ?? throw new InvalidOperationException("No cash-flow accrual basis was returned.");
    }

    /// <summary>Read a period's reviewed depreciation totals and direct cash under one snapshot.
    /// No other indirect adjustment or reviewer identity is inferred or disclosed.</summary>
    public async Task<ReviewedDepreciationPeriod> ReadReviewedDepreciationPeriodAsync(
        int companyId, DateOnly fromDate, DateOnly toDate, DateTimeOffset reviewCutoff,
        CancellationToken cancellationToken = default)
    {
        ValidateReviewedCashRead(companyId, fromDate, toDate, reviewCutoff);
        var cutoff = reviewCutoff.ToUniversalTime();
        ReviewedDepreciationPeriod? result = null;
        await new UnitOfWork(context).ExecuteInReadSnapshotAsync(async () =>
        {
            var reviewed = await ReadReviewedCashWithinSnapshotAsync(companyId, fromDate, toDate,
                cutoff, cancellationToken);
            var scope = await FindPublishedCashScopeAsync(companyId, reviewed.ScopeRevisionId, cancellationToken)
                ?? throw new ReviewedCashScopeUnavailableException();
            var tenant = scope.TenantId;
            var candidates = DepreciationEvidenceInScope(scope, fromDate, toDate, 0, null);
            var history = context.LedgerDepreciationReviews.AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.TenantId == tenant &&
                    row.LedgerCashScopeId == scope.Id && row.RecordedAt <= cutoff);
            var decisions = history.Where(row => !history.Any(next => next.SupersedesReviewId == row.Id));
            var journal = context.JournalEntries.AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.TenantId == tenant);
            // New fixed-asset postings cannot be reversed by the posting service. If an older
            // reversal exists, leave it unresolved rather than adding back the original blindly.
            var summary = await (
                from line in candidates
                join decision in decisions on new { Line = line.LineId, Entry = line.JournalEntryId }
                    equals new { Line = decision.JournalLineId, Entry = decision.JournalEntryId } into matches
                from decision in matches.DefaultIfEmpty()
                let reversed = journal.Any(row => row.ReversalOfJournalEntryId == line.JournalEntryId &&
                    row.PostingDate <= toDate)
                group line by reversed ? 3 : decision == null ? 0 : decision.Approved ? 1 : 2 into disposition
                select new { State = disposition.Key, Count = disposition.LongCount(), Amount = disposition.Sum(row => row.PostedDebit) })
                .ToDictionaryAsync(row => row.State, cancellationToken);
            var reversalCount = await journal.Where(row => row.PostingDate >= fromDate && row.PostingDate <= toDate)
                .LongCountAsync(row => context.Set<FixedAssetDepreciationReceipt>().Any(receipt =>
                    receipt.CompanyId == companyId && receipt.TenantId == tenant &&
                    row.ReversalOfJournalEntryId == receipt.JournalEntryId), cancellationToken);
            var profit = await new FinanceStatementService(context)
                .GetProfitAndLossAsync(companyId, fromDate, toDate, cancellationToken);

            result = new ReviewedDepreciationPeriod(reviewed, profit.NetProfit,
                summary.GetValueOrDefault(1)?.Amount ?? 0m,
                summary.GetValueOrDefault(1)?.Count ?? 0, summary.GetValueOrDefault(2)?.Count ?? 0,
                summary.GetValueOrDefault(0)?.Count ?? 0, summary.GetValueOrDefault(3)?.Count ?? 0,
                reversalCount);
        }, cancellationToken);
        return result ?? throw new InvalidOperationException("No reviewed depreciation period was returned.");
    }

    /// <summary>Returns selected candidate P&amp;L lines from wholly noncash journals in the
    /// same snapshot as the reviewed cash and accrual basis. This is evidence for review,
    /// not an adjustment decision or an authorization check.</summary>
    public async Task<ReviewedCashBridgeEvidence> ReadReviewedCashBridgeEvidenceAsync(
        int companyId, DateOnly fromDate, DateOnly toDate, DateTimeOffset reviewCutoff,
        IReadOnlyCollection<int> candidateLineIds, CancellationToken cancellationToken = default) =>
        (await ReadCashBridgeCoreAsync(companyId, fromDate, toDate, reviewCutoff, candidateLineIds,
            applyRecordedReviews: false, cancellationToken)).Evidence;

    /// <summary>Provides an internal partial preview using only eligible, recorded depreciation approvals
    /// visible at the requested cutoff. This is not authorization, finalization or a complete cash-flow statement.</summary>
    public async Task<RecordedDepreciationBridgePreview> ReadRecordedDepreciationBridgePreviewAsync(
        int companyId, DateOnly fromDate, DateOnly toDate, DateTimeOffset reviewCutoff,
        IReadOnlyCollection<int> candidateLineIds, CancellationToken cancellationToken = default) =>
        (await ReadCashBridgeCoreAsync(companyId, fromDate, toDate, reviewCutoff, candidateLineIds,
            applyRecordedReviews: true, cancellationToken)).Preview!;

    /// <summary>Previews an exact published scope and depreciation-only selection without writes.</summary>
    public async Task<RecordedDepreciationBridgePreview> ReadScopedDepreciationBridgePreviewAsync(
        int companyId, int scopeId, DateOnly fromDate, DateOnly toDate, DateTimeOffset reviewCutoff,
        IReadOnlyCollection<int> candidateLineIds, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scopeId);
        return (await ReadCashBridgeCoreAsync(companyId, fromDate, toDate, reviewCutoff, candidateLineIds,
            applyRecordedReviews: true, cancellationToken, scopeId)).Preview!;
    }

    private async Task<(ReviewedCashBridgeEvidence Evidence, RecordedDepreciationBridgePreview? Preview)>
        ReadCashBridgeCoreAsync(int companyId, DateOnly fromDate, DateOnly toDate, DateTimeOffset reviewCutoff,
            IReadOnlyCollection<int> candidateLineIds, bool applyRecordedReviews, CancellationToken cancellationToken,
            int? expectedScopeId = null)
    {
        ValidateReviewedCashRead(companyId, fromDate, toDate, reviewCutoff);
        ArgumentNullException.ThrowIfNull(candidateLineIds);
        if (candidateLineIds.Count is < 1 or > 100)
            throw new ArgumentException("Select 1 to 100 exact posted line IDs.", nameof(candidateLineIds));
        var requested = candidateLineIds.ToArray();
        if (requested.Any(id => id <= 0) || requested.Distinct().Count() != requested.Length)
            throw new ArgumentException("Select distinct positive posted line IDs.", nameof(candidateLineIds));

        var cutoff = reviewCutoff.ToUniversalTime();
        ReviewedCashBridgeEvidence? result = null;
        RecordedDepreciationBridgePreview? preview = null;
        await new UnitOfWork(context).ExecuteInReadSnapshotAsync(async () =>
        {
            var reviewed = await ReadReviewedCashWithinSnapshotAsync(companyId, fromDate, toDate,
                cutoff, cancellationToken);
            if (expectedScopeId is { } scopeId && reviewed.ScopeRevisionId != scopeId)
                throw new ReviewedCashScopeUnavailableException();
            var cashAccounts = reviewed.Classifications.Reconciliation.AccountIds.ToArray();
            var candidates = await (
                from line in context.JournalLines.AsNoTracking()
                join account in context.ChartOfAccounts.AsNoTracking()
                    on new { line.CompanyId, Id = line.ChartOfAccountId }
                    equals new { account.CompanyId, account.Id }
                join origin in context.Set<FixedAssetDepreciationReceipt>().AsNoTracking()
                    on new { line.JournalEntryId, line.CompanyId, line.TenantId }
                    equals new { origin.JournalEntryId, origin.CompanyId, origin.TenantId } into origins
                from origin in origins.DefaultIfEmpty()
                where line.CompanyId == companyId && requested.Contains(line.Id)
                    && line.JournalEntry.CompanyId == companyId
                    && line.JournalEntry.PostingDate >= fromDate && line.JournalEntry.PostingDate <= toDate
                    && (account.AccountClass == AccountClass.Expense || account.AccountClass == AccountClass.Income)
                    && !context.JournalLines.Any(peer => peer.CompanyId == companyId
                        && peer.JournalEntryId == line.JournalEntryId && cashAccounts.Contains(peer.ChartOfAccountId))
                orderby line.Id
                select new CashBridgeCandidateLine(line.Id, line.JournalEntryId, line.JournalEntry.PostingDate,
                    line.JournalEntry.ReversalOfJournalEntryId, line.ChartOfAccountId,
                    account.AccountClass!.Value, line.Debit, line.Credit)
                {
                    DepreciationOrigin = origin != null && line.LineNumber == 1 &&
                        line.JournalEntry.ReversalOfJournalEntryId == null &&
                        account.AccountClass == AccountClass.Expense && line.Debit > 0m && line.Credit == 0m
                        ? new CashBridgeDepreciationOrigin(origin.FixedAssetId, origin.PeriodIndex)
                        : null
                })
                .ToArrayAsync(cancellationToken);
            if (candidates.Length != requested.Length ||
                (expectedScopeId.HasValue && candidates.Any(line => line.DepreciationOrigin is null)))
                throw new ArgumentException("A selected line is not eligible in this company, period and cash scope.",
                    nameof(candidateLineIds));

            var profitAndLoss = await new FinanceStatementService(context)
                .GetProfitAndLossAsync(companyId, fromDate, toDate, cancellationToken);
            result = new ReviewedCashBridgeEvidence(new ReviewedCashAccrualBasis(reviewed, profitAndLoss), candidates);
            if (!applyRecordedReviews)
                return;

            var tenant = context.CurrentTenantId;
            var history = context.LedgerDepreciationReviews.AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.TenantId == tenant &&
                    row.LedgerCashScopeId == reviewed.ScopeRevisionId && row.RecordedAt <= cutoff &&
                    requested.Contains(row.JournalLineId));
            var decisions = await history.Where(row => !history.Any(next => next.SupersedesReviewId == row.Id))
                .OrderBy(row => row.JournalLineId)
                .Select(row => new { row.Id, row.JournalLineId, row.JournalEntryId, row.Approved })
                .ToArrayAsync(cancellationToken);
            var byLine = candidates.ToDictionary(line => line.JournalLineId);
            var selections = new List<CashBridgeReviewSelection>();
            var statuses = new List<DepreciationBridgeReview>();
            var seen = new HashSet<int>();
            foreach (var decision in decisions)
            {
                var line = byLine[decision.JournalLineId];
                if (!seen.Add(line.JournalLineId) || line.JournalEntryId != decision.JournalEntryId ||
                    line.DepreciationOrigin is null)
                    throw new InvalidOperationException("Recorded depreciation review no longer matches eligible evidence.");
                if (decision.Approved)
                    selections.Add(new CashBridgeReviewSelection(companyId, reviewed.ScopeRevisionId, cutoff, line));
                statuses.Add(new DepreciationBridgeReview(line.JournalLineId, decision.Id, decision.Approved));
            }
            preview = new RecordedDepreciationBridgePreview(CashBridgePreview.Calculate(result, selections), statuses);
        }, cancellationToken);
        return (result ?? throw new InvalidOperationException("No cash bridge evidence was returned."), preview);
    }

    /// <summary>Finds reviewable depreciation lines under one published cash scope, without
    /// calculating the statement or granting approval. Each page is a separate read snapshot.</summary>
    public async Task<DepreciationCandidatePage?> ListDepreciationCandidatesAsync(int companyId, int scopeRevisionId,
        DateOnly fromDate, DateOnly toDate, int afterLineId, int pageSize, CancellationToken cancellationToken = default)
    {
        if (companyId <= 0 || scopeRevisionId <= 0 || fromDate > toDate || afterLineId < 0 || pageSize is < 1 or > 50)
            throw new ArgumentException("Supply a company, published scope, ordered dates, nonnegative cursor, and page size from 1 to 50.");
        if (!context.Database.IsNpgsql())
            throw new InvalidOperationException("Cash review evidence requires PostgreSQL.");

        DepreciationCandidatePage? result = null;
        await new UnitOfWork(context).ExecuteInReadSnapshotAsync(async () =>
        {
            var scope = await FindPublishedCashScopeAsync(companyId, scopeRevisionId, cancellationToken);
            if (scope is null || fromDate < scope.EffectiveFrom || toDate > scope.EffectiveThrough)
                return;
            var rows = await DepreciationCandidatesInScope(scope, fromDate, toDate, afterLineId, null)
                .Take(pageSize + 1).ToArrayAsync(cancellationToken);
            result = rows.Length <= pageSize
                ? new DepreciationCandidatePage(rows, null)
                : new DepreciationCandidatePage(rows[..pageSize], rows[pageSize - 1].LineId);
        }, cancellationToken);
        return result;
    }

    /// <summary>Revalidates one exact depreciation line using the same eligibility as discovery.
    /// The result is evidence only, not an authorization or a durable decision.</summary>
    public async Task<DepreciationCandidateChoice?> FindDepreciationCandidateAsync(int companyId, int scopeRevisionId,
        DateOnly fromDate, DateOnly toDate, int lineId, CancellationToken cancellationToken = default)
    {
        if (companyId <= 0 || scopeRevisionId <= 0 || fromDate > toDate || lineId <= 0)
            throw new ArgumentException("Supply a company, published scope, ordered dates and exact positive line ID.");
        if (!context.Database.IsNpgsql())
            throw new InvalidOperationException("Cash review evidence requires PostgreSQL.");

        DepreciationCandidateChoice? result = null;
        await new UnitOfWork(context).ExecuteInReadSnapshotAsync(async () =>
        {
            var scope = await FindPublishedCashScopeAsync(companyId, scopeRevisionId, cancellationToken);
            if (scope is null || fromDate < scope.EffectiveFrom || toDate > scope.EffectiveThrough)
                return;
            result = await DepreciationCandidatesInScope(scope, fromDate, toDate, 0, lineId)
                .SingleOrDefaultAsync(cancellationToken);
        }, cancellationToken);
        return result;
    }

    /// <summary>Revalidates exact evidence before recording a review in the caller's write transaction.</summary>
    public Task<DepreciationCandidateChoice?> RecheckDepreciationCandidateForWriteAsync(
        int companyId, int scopeRevisionId, int lineId, CancellationToken cancellationToken = default) =>
        RecheckDepreciationCandidateInTransactionAsync(companyId, scopeRevisionId, lineId, cancellationToken);

    /// <summary>Checks exact depreciation evidence under the caller's PostgreSQL transaction.
    /// Eligibility is checked again by the database when recording the decision.</summary>
    public async Task<DepreciationCandidateChoice?> RecheckDepreciationCandidateInTransactionAsync(
        int companyId, int scopeRevisionId, int lineId, CancellationToken cancellationToken = default)
    {
        if (companyId <= 0 || scopeRevisionId <= 0 || lineId <= 0)
            throw new ArgumentException("Supply a company, published scope, and exact positive line ID.");
        if (!context.Database.IsNpgsql() || context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Evidence recheck requires an active PostgreSQL transaction.");

        var scope = await FindPublishedCashScopeAsync(companyId, scopeRevisionId, cancellationToken);
        return scope is null ? null : await DepreciationCandidatesInScope(
            scope, scope.EffectiveFrom, scope.EffectiveThrough, 0, lineId).SingleOrDefaultAsync(cancellationToken);
    }

    private IQueryable<DepreciationCandidateChoice> DepreciationCandidatesInScope(
        LedgerCashScope scope, DateOnly fromDate, DateOnly toDate, int afterLineId, int? exactLineId) =>
        DepreciationEvidenceInScope(scope, fromDate, toDate, afterLineId, exactLineId)
            .Select(row => new DepreciationCandidateChoice(row.LineId, row.JournalEntryId, row.PostingDate,
                row.ExpenseAccountId, row.PostedDebit, row.FixedAssetId, row.PeriodIndex));

    private sealed class DepreciationEvidenceRow
    {
        public int LineId { get; init; }
        public int JournalEntryId { get; init; }
        public DateOnly PostingDate { get; init; }
        public int ExpenseAccountId { get; init; }
        public decimal PostedDebit { get; init; }
        public int FixedAssetId { get; init; }
        public int PeriodIndex { get; init; }
    }

    private IQueryable<DepreciationEvidenceRow> DepreciationEvidenceInScope(
        LedgerCashScope scope, DateOnly fromDate, DateOnly toDate, int afterLineId, int? exactLineId)
    {
        var scopedCash = CashLinesInScope(scope);
        return from receipt in context.Set<FixedAssetDepreciationReceipt>().AsNoTracking()
               join line in context.JournalLines.AsNoTracking() on
                   new { receipt.JournalEntryId, receipt.CompanyId, receipt.TenantId }
                   equals new { line.JournalEntryId, line.CompanyId, line.TenantId }
               join account in context.ChartOfAccounts.AsNoTracking() on
                   new { line.CompanyId, line.TenantId, Id = line.ChartOfAccountId }
                   equals new { account.CompanyId, account.TenantId, Id = account.Id }
               where receipt.CompanyId == scope.CompanyId && receipt.TenantId == scope.TenantId &&
                   (exactLineId.HasValue ? line.Id == exactLineId.Value : line.Id > afterLineId) &&
                   line.LineNumber == 1 && line.Debit > 0m && line.Credit == 0m &&
                   account.AccountClass == AccountClass.Expense &&
                   line.JournalEntry.PostingDate >= fromDate && line.JournalEntry.PostingDate <= toDate &&
                   line.JournalEntry.ReversalOfJournalEntryId == null &&
                   !scopedCash.Any(cash => cash.JournalEntryId == receipt.JournalEntryId)
               orderby line.Id
               select new DepreciationEvidenceRow
               {
                   LineId = line.Id,
                   JournalEntryId = receipt.JournalEntryId,
                   PostingDate = line.JournalEntry.PostingDate,
                   ExpenseAccountId = line.ChartOfAccountId,
                   PostedDebit = line.Debit,
                   FixedAssetId = receipt.FixedAssetId,
                   PeriodIndex = receipt.PeriodIndex
               };
    }

    private void ValidateReviewedCashRead(int companyId, DateOnly fromDate, DateOnly toDate, DateTimeOffset reviewCutoff)
    {
        if (companyId <= 0 || fromDate > toDate || reviewCutoff == default)
            throw new ArgumentException("A valid company, ordered reporting dates and review cutoff are required.");
        if (!context.Database.IsNpgsql())
            throw new InvalidOperationException("Reviewed cash classification requires PostgreSQL.");
    }

    private async Task<ReviewedLedgerCashSnapshot> ReadReviewedCashWithinSnapshotAsync(
        int companyId, DateOnly fromDate, DateOnly toDate, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        string tenant = context.CurrentTenantId;
        var scopes = await context.LedgerCashScopes.AsNoTracking()
            .Where(scope => scope.IsPublished && scope.CompanyId == companyId &&
                scope.EffectiveFrom <= fromDate && scope.EffectiveThrough >= toDate)
            .Take(2).ToArrayAsync(cancellationToken);
        if (scopes.Length != 1)
            throw new ReviewedCashScopeUnavailableException();

        var scope = scopes[0];
        var accounts = await context.LedgerCashScopeAccounts.AsNoTracking()
            .Where(account => account.CompanyId == companyId && account.LedgerCashScopeId == scope.Id)
            .OrderBy(account => account.ChartOfAccountId)
            .Select(account => account.ChartOfAccountId).ToArrayAsync(cancellationToken);
        var approved = new LedgerCashScopeRevision(scope.Id, tenant, companyId, scope.EffectiveFrom,
            scope.EffectiveThrough, accounts);
        var evidence = await ReadLedgerCashEvidenceAsync(companyId, fromDate, toDate, accounts, cancellationToken);
        var lineIds = evidence.JournalMovements.SelectMany(journal => journal.CashLines)
            .Select(line => line.JournalLineId).ToArray();

        var facts = await context.LedgerCashDecisions.AsNoTracking()
            .Where(decision => decision.CompanyId == companyId && decision.LedgerCashScopeId == scope.Id &&
                decision.RecordedAt <= cutoff && lineIds.Contains(decision.JournalLineId))
            .Select(decision => new
            {
                decision.RequestId,
                Review = new LedgerCashReviewDecision(decision.Id, decision.TenantId, decision.CompanyId,
                    decision.LedgerCashScopeId, decision.JournalLineId, decision.SupersedesDecisionId,
                    decision.RecordedAt, decision.Category)
            }).ToArrayAsync(cancellationToken);

        // Older unkeyed records have no trusted-writer provenance. Do not splice their successors
        // into a new chain, or let such a chain turn an unresolved line into a classified one.
        var legacyLines = facts.Where(fact => fact.RequestId is null || fact.RequestId == Guid.Empty)
            .Select(fact => fact.Review.JournalLineId).ToHashSet();
        var history = facts.Where(fact => !legacyLines.Contains(fact.Review.JournalLineId))
            .Select(fact => fact.Review).ToArray();
        var classifications = LedgerCashClassification.CalculateReviewedAsOf(evidence, approved, cutoff, history);
        return new ReviewedLedgerCashSnapshot(scope.Id, cutoff, classifications);
    }

    /// <summary>
    /// Reads one posted cash line and its current review state from a published company scope.
    /// This data-layer method does not authorize the caller, expose review notes, or write a decision.
    /// </summary>
    public async Task<CashLineChoicePage?> ListCashLineChoicesAsync(
        int companyId, int scopeRevisionId, int afterLineId, int pageSize,
        CancellationToken cancellationToken = default)
    {
        if (companyId <= 0 || scopeRevisionId <= 0 || afterLineId < 0 || pageSize is < 1 or > 50)
            throw new ArgumentException("Supply a company, published scope, nonnegative cursor, and page size from 1 to 50.");
        if (!context.Database.IsNpgsql())
            throw new InvalidOperationException("Cash review evidence requires PostgreSQL.");

        CashLineChoicePage? result = null;
        await new UnitOfWork(context).ExecuteInReadSnapshotAsync(async () =>
        {
            var scope = await FindPublishedCashScopeAsync(companyId, scopeRevisionId, cancellationToken);
            if (scope is null)
                return;

            var rows = await CashLinesInScope(scope).Where(line => line.Id > afterLineId)
                .OrderBy(line => line.Id).Take(pageSize + 1)
                .Select(line => new CashLineChoice(line.Id, line.JournalEntryId, line.JournalEntry.PostingDate,
                    line.ChartOfAccountId, line.Debit, line.Credit))
                .ToArrayAsync(cancellationToken);
            result = rows.Length <= pageSize
                ? new CashLineChoicePage(rows, null)
                : new CashLineChoicePage(rows[..pageSize], rows[pageSize - 1].Id);
        }, cancellationToken);
        return result;
    }

    public async Task<CashLineReviewEvidence?> ReadCashLineReviewEvidenceAsync(
        int companyId, int scopeRevisionId, int journalLineId, CancellationToken cancellationToken = default)
    {
        if (companyId <= 0 || scopeRevisionId <= 0 || journalLineId <= 0)
            throw new ArgumentException("A company, published scope, and posted journal line are required.");
        if (!context.Database.IsNpgsql())
            throw new InvalidOperationException("Cash review evidence requires PostgreSQL.");

        CashLineReviewEvidence? result = null;
        await new UnitOfWork(context).ExecuteInReadSnapshotAsync(async () =>
        {
            var scope = await FindPublishedCashScopeAsync(companyId, scopeRevisionId, cancellationToken);
            if (scope is null)
                return;

            var cashLines = CashLinesInScope(scope);
            var evidence = await cashLines.Where(line => line.Id == journalLineId)
                .Select(line => new
                {
                    line.JournalEntryId,
                    line.JournalEntry.PostingDate,
                    line.JournalEntry.ReversalOfJournalEntryId,
                    line.ChartOfAccountId,
                    line.Debit,
                    line.Credit,
                    JournalDebit = line.JournalEntry.TotalDebit,
                    JournalCredit = line.JournalEntry.TotalCredit,
                    CashDebit = cashLines.Where(other => other.JournalEntryId == line.JournalEntryId).Sum(other => other.Debit),
                    CashCredit = cashLines.Where(other => other.JournalEntryId == line.JournalEntryId).Sum(other => other.Credit)
                }).SingleOrDefaultAsync(cancellationToken);
            if (evidence is null)
                return;

            var movement = new LedgerCashJournalMovement(evidence.JournalEntryId, evidence.PostingDate,
                evidence.ReversalOfJournalEntryId, evidence.CashDebit, evidence.CashCredit,
                evidence.JournalDebit, evidence.JournalCredit);
            result = new CashLineReviewEvidence(companyId, scopeRevisionId, journalLineId, movement.JournalEntryId,
                movement.PostingDate, movement.ReversalOfJournalEntryId, evidence.ChartOfAccountId,
                evidence.Debit, evidence.Credit, CashLineReviewState.Unreviewed, null, null);
            if (movement.IsEntirelyWithinCashScope)
            {
                result = result with { State = CashLineReviewState.InternalTransfer };
                return;
            }

            var history = await context.LedgerCashDecisions.AsNoTracking().Where(decision =>
                    decision.CompanyId == companyId && decision.LedgerCashScopeId == scopeRevisionId &&
                    decision.JournalLineId == journalLineId)
                .OrderBy(decision => decision.RecordedAt).ThenBy(decision => decision.Id)
                .Select(decision => new
                {
                    decision.RequestId,
                    Review = new LedgerCashReviewDecision(decision.Id, decision.TenantId, decision.CompanyId,
                        decision.LedgerCashScopeId, decision.JournalLineId, decision.SupersedesDecisionId,
                        decision.RecordedAt, decision.Category)
                }).ToArrayAsync(cancellationToken);
            if (history.Any(fact => fact.RequestId is null || fact.RequestId == Guid.Empty))
            {
                result = result with { State = CashLineReviewState.LegacyHistory };
                return;
            }
            if (history.Length == 0)
                return;

            // Reuse the summary's chain validator. A withdrawal stays a durable predecessor, even
            // though it contributes no classification to the published report.
            var revision = new LedgerCashScopeRevision(scopeRevisionId, context.CurrentTenantId, companyId,
                scope.EffectiveFrom, scope.EffectiveThrough, [evidence.ChartOfAccountId]);
            var assignment = LedgerCashReviewHistory.ResolveAsOf(revision, DateTimeOffset.MaxValue,
                history.Select(fact => fact.Review).ToArray()).SingleOrDefault();
            result = result with
            {
                State = assignment is null ? CashLineReviewState.Withdrawn : CashLineReviewState.Classified,
                Category = assignment?.Category,
                CurrentDecisionId = history[^1].Review.DecisionId
            };
        }, cancellationToken);
        return result;
    }

    private Task<LedgerCashScope?> FindPublishedCashScopeAsync(
        int companyId, int scopeRevisionId, CancellationToken cancellationToken) =>
        context.LedgerCashScopes.AsNoTracking().SingleOrDefaultAsync(scope =>
            scope.Id == scopeRevisionId && scope.CompanyId == companyId && scope.IsPublished, cancellationToken);

    private IQueryable<JournalLine> CashLinesInScope(LedgerCashScope scope)
    {
        var accounts = context.LedgerCashScopeAccounts.AsNoTracking()
            .Where(account => account.CompanyId == scope.CompanyId && account.LedgerCashScopeId == scope.Id)
            .Select(account => account.ChartOfAccountId);
        return context.JournalLines.AsNoTracking().Where(line =>
            line.CompanyId == scope.CompanyId && line.JournalEntry.CompanyId == scope.CompanyId &&
            line.JournalEntry.PostingDate >= scope.EffectiveFrom && line.JournalEntry.PostingDate <= scope.EffectiveThrough &&
            accounts.Contains(line.ChartOfAccountId));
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

/// <summary>One reviewed cash classification tied to a sealed scope and recorded-time cutoff.</summary>
public sealed record ReviewedLedgerCashSnapshot(
    int ScopeRevisionId, DateTimeOffset ReviewCutoff, LedgerCashClassificationResult Classifications);

/// <summary>Two reviewed reporting periods read under the same ledger snapshot.</summary>
public sealed record ReviewedLedgerCashComparison(ReviewedLedgerCashSnapshot Earlier, ReviewedLedgerCashSnapshot Later);

/// <summary>Read-only partial bridge. A zero gap does not establish reconciliation.</summary>
public sealed record ReviewedDepreciationPeriod(ReviewedLedgerCashSnapshot Reviewed, decimal NetProfit,
    decimal ApprovedAddBack, long ApprovedLines, long DeclinedLines, long UnreviewedLines,
    long ReversedOriginalLines, long ReversalJournals)
{
    public decimal AdjustedAccrualSubtotal => NetProfit + ApprovedAddBack;
    public decimal DifferenceToClassifiedOperatingCash => Reviewed.Classifications.Operating.Net - AdjustedAccrualSubtotal;
}

/// <summary>Input evidence for an indirect reconciliation, not a completed indirect statement.</summary>
public sealed record ReviewedCashAccrualBasis(ReviewedLedgerCashSnapshot Reviewed, ProfitAndLossStatement ProfitAndLoss);

/// <summary>Unapproved income-statement line from a journal without scoped cash movement.</summary>
public sealed record CashBridgeCandidateLine(int JournalLineId, int JournalEntryId, DateOnly PostingDate,
    int? ReversalOfJournalEntryId, int AccountId, AccountClass CurrentAccountClass, decimal Debit, decimal Credit)
{
    public decimal ProfitContribution => Credit - Debit;
    public CashBridgeDepreciationOrigin? DepreciationOrigin { get; init; }
}

/// <summary>Recorded origin of the expense leg, not an approval or an adjustment.</summary>
public sealed record CashBridgeDepreciationOrigin(int FixedAssetId, int PeriodIndex);

public sealed record DepreciationCandidateChoice(int LineId, int JournalEntryId, DateOnly PostingDate,
    int ExpenseAccountId, decimal PostedDebit, int FixedAssetId, int PeriodIndex);

public sealed record DepreciationCandidatePage(IReadOnlyList<DepreciationCandidateChoice> Items, int? NextAfterLineId);


public sealed record ReviewedCashBridgeEvidence(
    ReviewedCashAccrualBasis Basis, IReadOnlyList<CashBridgeCandidateLine> CandidateLines);

/// <summary>The sealed scopes do not designate the same chart accounts.</summary>
public sealed class ReviewedCashScopeMismatchException()
    : InvalidOperationException("Comparison periods must designate the same cash accounts.");

/// <summary>No unambiguous sealed account scope covers the requested window.</summary>
public sealed class ReviewedCashScopeUnavailableException()
    : InvalidOperationException("Exactly one published cash scope must cover the reporting period.");


public enum CashLineReviewState
{
    Unreviewed,
    Classified,
    Withdrawn,
    InternalTransfer,
    LegacyHistory
}

/// <summary>One exact posted cash line, without private review notes or reviewer identity.</summary>
public sealed record CashLineReviewEvidence(
    int CompanyId, int ScopeRevisionId, int JournalLineId, int JournalEntryId, DateOnly PostingDate,
    int? ReversalOfJournalEntryId, int AccountId, decimal Debit, decimal Credit,
    CashLineReviewState State, LedgerCashCategory? Category, long? CurrentDecisionId);


/// <summary>One posted line in a sealed cash scope. Listing does not establish eligibility to write a decision.</summary>
public sealed record CashLineChoice(int Id, int JournalEntryId, DateOnly PostingDate,
    int AccountId, decimal Debit, decimal Credit);

public sealed record CashLineChoicePage(IReadOnlyList<CashLineChoice> Items, int? NextAfterLineId);
