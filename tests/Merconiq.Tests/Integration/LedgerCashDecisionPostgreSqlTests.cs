using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Merconiq.Core.Models;
using Merconiq.Web.Controllers.Api.V1;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Merconiq.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Merconiq.Core.Interfaces;
using Merconiq.Web.Security;
using Merconiq.Web.Tenancy;
using Merconiq.Core.Entities;
using Merconiq.Core.Services;
using Merconiq.Infrastructure.Data;
using Merconiq.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Merconiq.Tests.Integration;

[Collection(PostgreSqlIntegrationCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class LedgerCashDecisionPostgreSqlTests(PostgreSqlIntegrationFixture fixture)
{
    private static readonly DateOnly From = new(2026, 1, 1);
    private static readonly DateOnly Through = new(2026, 1, 31);
    private const string FixtureActor = "synthetic-reviewer-id";

    [PostgreSqlFact]
    public async Task PersistedCorrectionsAndWithdrawalKeepOriginalAsOfAndRefuseEdits()
    {
        var f = await Seed();
        var original = await Add(f, f.External, LedgerCashCategory.Operating);
        var correction = await Add(f, f.External, LedgerCashCategory.Financing, original.Id);
        var withdrawal = await Add(f, f.External, null, correction.Id);
        Assert.True(original.RecordedAt < correction.RecordedAt && correction.RecordedAt < withdrawal.RecordedAt);
        await Reject("23514", () => Add(f, f.External, null, withdrawal.Id));
        await Reject("23505", () => Add(f, f.External, LedgerCashCategory.Investing, original.Id));

        await using var db = fixture.CreateContext(f.Tenant);
        var rows = await db.LedgerCashDecisions.AsNoTracking().Where(row => row.CompanyId == f.Company)
            .Select(row => new LedgerCashReviewDecision(row.Id, row.TenantId, row.CompanyId, row.LedgerCashScopeId,
                row.JournalLineId, row.SupersedesDecisionId, row.RecordedAt, row.Category)).ToArrayAsync();
        var scope = new LedgerCashScopeRevision(f.Scope, f.Tenant, f.Company, From, Through, [f.Bank, f.Till]);
        Assert.Equal(LedgerCashCategory.Operating, Assert.Single(LedgerCashReviewHistory.ResolveAsOf(scope, original.RecordedAt, rows)).Category);
        Assert.Equal(LedgerCashCategory.Financing, Assert.Single(LedgerCashReviewHistory.ResolveAsOf(scope, correction.RecordedAt, rows)).Category);
        Assert.Empty(LedgerCashReviewHistory.ResolveAsOf(scope, withdrawal.RecordedAt, rows));

        await Reject("55000", () => db.Database.ExecuteSqlAsync(
            $"""UPDATE "LedgerCashDecisions" SET "Reason"='changed' WHERE "Id"={original.Id}"""));
        await Reject("55000", () => db.Database.ExecuteSqlAsync(
            $"""DELETE FROM "LedgerCashDecisions" WHERE "Id"={withdrawal.Id}"""));
    }

    [PostgreSqlFact]
    public async Task RejectsForeignNonCashOutOfPeriodInternalAndWrongPredecessorLines()
    {
        var f = await Seed();
        var foreign = await Seed();
        var original = await Add(f, f.External, LedgerCashCategory.Operating);
        await Reject("23514", () => Add(f, foreign.External, LedgerCashCategory.Operating));
        await Reject("23514", () => Add(f, f.NonCash, LedgerCashCategory.Operating));
        await Reject("23514", () => Add(f, f.Later, LedgerCashCategory.Operating));
        await Reject("23514", () => Add(f, f.Internal, LedgerCashCategory.Operating));
        await Reject("23503", () => Add(f, f.SecondExternal, LedgerCashCategory.Operating, original.Id));
        await Reject("23514", () => Add(f, f.SecondExternal, null));

        await using var db = fixture.CreateContext(f.Tenant);
        // A future writer cannot submit a historic review time.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "LedgerCashDecisions" ("TenantId","CompanyId","LedgerCashScopeId","JournalLineId","Category","ActorId","Reason","RecordedAt")
            VALUES ({f.Tenant},{f.Company},{f.Scope},{f.SecondExternal},'Investing',{FixtureActor},'fixture',
                TIMESTAMPTZ '2000-01-01 00:00:00+00')
            """);
        var current = await db.LedgerCashDecisions.AsNoTracking().SingleAsync(row => row.JournalLineId == f.SecondExternal);
        Assert.True(current.RecordedAt >= original.RecordedAt);
        await using var outsider = fixture.CreateContext(foreign.Tenant);
        Assert.Empty(await outsider.LedgerCashDecisions.ToListAsync());
    }

    [PostgreSqlFact]
    public async Task OnlyOneConcurrentSuccessorCanCommit()
    {
        var f = await Seed();
        var original = await Add(f, f.External, LedgerCashCategory.Operating);
        async Task<bool> TryAppend(LedgerCashCategory category)
        {
            try { await Add(f, f.External, category, original.Id); return true; }
            catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: "23505" }) { return false; }
        }
        var accepted = await Task.WhenAll(TryAppend(LedgerCashCategory.Financing), TryAppend(LedgerCashCategory.Investing));
        Assert.Single(accepted, result => result);
        await using var db = fixture.CreateContext(f.Tenant);
        Assert.Equal(2, await db.LedgerCashDecisions.CountAsync());
    }

    [PostgreSqlFact]
    public async Task WriterChecksAuthorityBeforeReplayAndBindsExactCommandAfterCorrection()
    {
        var f = await Seed();
        var request = await SeedClassifier(f);
        await using var provider = WriterProvider();
        var writer = Writer(provider, f.Tenant);
        var key = Guid.NewGuid();

        Task<long> Original(string reason = "Review", int? line = null) =>
            writer.RecordAsync(request, f.Company, f.Scope, line ?? f.External, key, null,
                LedgerCashCategory.Operating, reason);

        var results = await Task.WhenAll(Original(), Original(" Review "));
        Assert.Equal(results[0], results[1]);
        var updated = await writer.RecordAsync(request, f.Company, f.Scope, f.External, Guid.NewGuid(),
            results[0], LedgerCashCategory.Financing, "Correction");
        Assert.NotEqual(results[0], updated);
        Assert.Equal(results[0], await Original());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Original("Different evidence"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Original(line: f.SecondExternal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.RecordAsync(
            request, f.Company, f.Scope, f.External, Guid.NewGuid(), results[0], null, "Stale withdrawal"));

        await using var db = fixture.CreateContext(f.Tenant);
        var receipts = await db.AuditLogs.Where(log => log.Action == CashDecisionService.AuditAction).ToListAsync();
        Assert.Equal(2, receipts.Count);
        var membership = await db.CompanyMemberships.SingleAsync();
        Assert.All(receipts, receipt => Assert.Equal(membership.UserId, receipt.Username));
        membership.IsActive = false;
        await db.SaveChangesAsAsync("fixture");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Original());
    }

    [PostgreSqlFact]
    public async Task WriterRejectsWrongAuthorityAndLeavesNoDecisionIfReceiptFails()
    {
        var f = await Seed();
        var foreign = await Seed();
        var principal = await SeedClassifier(f);
        var unauthorized = await SeedClassifier(f, grantRole: false);
        await using var provider = WriterProvider(new FailDecisionAudit());
        var writer = Writer(provider, f.Tenant);

        Task<long> Submit(ClaimsPrincipal actor, int company, int scope, int line) =>
            writer.RecordAsync(actor, company, scope, line, Guid.NewGuid(), null,
                LedgerCashCategory.Operating, "Synthetic review");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit(
            principal, foreign.Company, foreign.Scope, foreign.External));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit(
            unauthorized, f.Company, f.Scope, f.External));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(
            principal, f.Company, f.Scope, f.External));
        Assert.Equal("Synthetic decision receipt failure.", error.Message);
        await using var db = fixture.CreateContext(f.Tenant);
        Assert.Empty(await db.LedgerCashDecisions.ToListAsync());
        Assert.False(await db.AuditLogs.AnyAsync(log => log.Action == CashDecisionService.AuditAction));
    }

    [PostgreSqlFact]
    public async Task RequestKeyMigrationAllowsEmptyDowngradeButPreservesRecordedKeys()
    {
        const string previous = "20261214174739_AddLedgerCashDecisions";
        const string target = "20261214204731_BindCashDecisionRequests";
        var schema = $"cash_request_{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", connection))
            await create.ExecuteNonQueryAsync();

        try
        {
            var options = new DbContextOptionsBuilder<InventoryDbContext>()
                .UseNpgsql(new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { SearchPath = schema }.ConnectionString)
                .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning)).Options;
            InventoryDbContext Create(string tenant) => new(options, new TestTenantContext(tenant));
            await using var migration = Create("migration");
            var migrator = migration.GetService<IMigrator>();
            await migrator.MigrateAsync(target);
            await migrator.MigrateAsync(previous);
            Assert.DoesNotContain(target, await migration.Database.GetAppliedMigrationsAsync());
            await migrator.MigrateAsync(target);

            var input = await Seed(Create);
            var requestId = Guid.NewGuid();
            await using var db = Create(input.Tenant);
            db.LedgerCashDecisions.Add(new LedgerCashDecision
            {
                TenantId = input.Tenant, CompanyId = input.Company, LedgerCashScopeId = input.Scope,
                JournalLineId = input.External, ActorId = FixtureActor, Reason = "Retain retry identity",
                Category = LedgerCashCategory.Operating, RequestId = requestId
            });
            await db.SaveChangesAsync();
            await Reject("55000", () => migrator.MigrateAsync(previous));
            Assert.Contains(target, await migration.Database.GetAppliedMigrationsAsync());
            Assert.Equal(requestId, await db.LedgerCashDecisions.Select(decision => decision.RequestId).SingleAsync());
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA \"{schema}\" CASCADE", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgreSqlFact]
    public async Task ReviewedReaderUsesSealedSnapshotAndLeavesUntrustedHistoryUnclassified()
    {
        var f = await Seed();
        var principal = await SeedClassifier(f);
        await using var provider = WriterProvider();
        var writer = Writer(provider, f.Tenant);
        var original = await writer.RecordAsync(principal, f.Company, f.Scope, f.External, Guid.NewGuid(),
            null, LedgerCashCategory.Operating, "Approved original");
        // A pre-writer row or any chain descended from it cannot supply approval evidence.
        var legacy = await Add(f, f.SecondExternal, LedgerCashCategory.Operating);
        // Reproduce an already-persisted mixed history without using the now-guarded writer.
        await using var data = fixture.CreateContext(f.Tenant);
        var legacySuccessor = new LedgerCashDecision
        {
            TenantId = f.Tenant, CompanyId = f.Company, LedgerCashScopeId = f.Scope,
            JournalLineId = f.SecondExternal, SupersedesDecisionId = legacy.Id,
            RequestId = Guid.NewGuid(), Category = LedgerCashCategory.Financing,
            ActorId = principal.FindFirst(WriterOptions.Value.ClaimsIdentity.UserIdClaimType)!.Value,
            Reason = "Previously recorded successor of untrusted history"
        };
        data.LedgerCashDecisions.Add(legacySuccessor);
        await data.SaveChangesAsAsync("fixture");
        Assert.Equal(legacySuccessor.Id, await writer.RecordAsync(principal, f.Company, f.Scope,
            f.SecondExternal, legacySuccessor.RequestId!.Value, legacy.Id, LedgerCashCategory.Financing,
            legacySuccessor.Reason));
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.RecordAsync(principal, f.Company, f.Scope,
            f.SecondExternal, Guid.NewGuid(), legacySuccessor.Id, null, "New withdrawal on mixed history"));
        var originalTime = await data.LedgerCashDecisions.Where(decision => decision.Id == original)
            .Select(decision => decision.RecordedAt).SingleAsync();
        var future = DateTimeOffset.UtcNow.AddMinutes(5);

        var publishDuringRead = new AfterScopeRead(async () =>
        {
            await writer.RecordAsync(principal, f.Company, f.Scope, f.External, Guid.NewGuid(),
                original, LedgerCashCategory.Investing, "Approved correction");
        });
        await using var snapshotContext = fixture.CreateContext(f.Tenant, null, publishDuringRead);
        var reader = new BankingFeedService(snapshotContext, NullLogger<BankingFeedService>.Instance);
        var current = await reader.ReadReviewedLedgerCashAsync(f.Company, From, Through, future);
        Assert.Equal(f.Scope, current.ScopeRevisionId);
        Assert.Equal(1, publishDuringRead.Invocations);
        Assert.Equal(10m, current.Classifications.Operating.Receipts);
        Assert.Equal(0m, current.Classifications.Investing.Receipts);
        Assert.Equal(10m, current.Classifications.Unclassified.Receipts);
        Assert.Equal(20m, current.Classifications.Reconciliation.ClosingBalance);

        var subsequent = await reader.ReadReviewedLedgerCashAsync(f.Company, From, Through, future);
        Assert.Equal(10m, subsequent.Classifications.Investing.Receipts);
        Assert.Equal(10m, subsequent.Classifications.Unclassified.Receipts);
        Assert.Equal(current.Classifications.Reconciliation.ClosingBalance,
            subsequent.Classifications.Reconciliation.ClosingBalance);

        var historic = await reader.ReadReviewedLedgerCashAsync(f.Company, From, Through,
            originalTime.ToOffset(TimeSpan.FromHours(3)));
        Assert.Equal(originalTime, historic.ReviewCutoff);
        Assert.Equal(10m, historic.Classifications.Operating.Receipts);
        Assert.Equal(10m, historic.Classifications.Unclassified.Receipts);

        await Assert.ThrowsAsync<ReviewedCashScopeUnavailableException>(() =>
            reader.ReadReviewedLedgerCashAsync(f.Company, From, Through.AddDays(1), future));
        await using var otherTenant = fixture.CreateContext($"other-{Guid.NewGuid():N}");
        var foreignReader = new BankingFeedService(otherTenant, NullLogger<BankingFeedService>.Instance);
        await Assert.ThrowsAsync<ReviewedCashScopeUnavailableException>(() =>
            foreignReader.ReadReviewedLedgerCashAsync(f.Company, From, Through, future));
    }

    [PostgreSqlFact]
    public async Task ReviewedComparisonUsesTheSameSnapshotAndCutoffAcrossBothPeriods()
    {
        var f = await Seed();
        var nextFrom = Through.AddDays(1);
        var laterScope = await PublishLaterScope(f, nextFrom, f.Till, f.Bank);
        var principal = await SeedClassifier(f);
        await using var provider = WriterProvider();
        var writer = Writer(provider, f.Tenant);
        var earlierDecision = await writer.RecordAsync(principal, f.Company, f.Scope, f.External, Guid.NewGuid(),
            null, LedgerCashCategory.Operating, "Earlier period approval");
        await using var data = fixture.CreateContext(f.Tenant);
        var earlierCutoff = await data.LedgerCashDecisions.Where(decision => decision.Id == earlierDecision)
            .Select(decision => decision.RecordedAt).SingleAsync();
        var futureCutoff = DateTimeOffset.UtcNow.AddMinutes(5).ToOffset(TimeSpan.FromHours(3));
        var publishDuringRead = new AfterScopeRead(async () =>
        {
            await writer.RecordAsync(principal, f.Company, laterScope, f.Later, Guid.NewGuid(),
                null, LedgerCashCategory.Financing, "Later period approval");
        });
        await using var snapshotContext = fixture.CreateContext(f.Tenant, null, publishDuringRead);
        var reader = new BankingFeedService(snapshotContext, NullLogger<BankingFeedService>.Instance);

        var comparison = await reader.ReadReviewedLedgerCashComparisonAsync(
            f.Company, From, Through, nextFrom, nextFrom, futureCutoff);
        Assert.Equal(1, publishDuringRead.Invocations);
        Assert.Equal(f.Scope, comparison.Earlier.ScopeRevisionId);
        Assert.Equal(laterScope, comparison.Later.ScopeRevisionId);
        Assert.Equal(futureCutoff.ToUniversalTime(), comparison.Earlier.ReviewCutoff);
        Assert.Equal(TimeSpan.Zero, comparison.Later.ReviewCutoff.Offset);
        Assert.Equal(comparison.Earlier.ReviewCutoff, comparison.Later.ReviewCutoff);
        Assert.Equal(10m, comparison.Earlier.Classifications.Operating.Receipts);
        Assert.Equal(10m, comparison.Later.Classifications.Unclassified.Receipts);
        Assert.Equal(0m, comparison.Later.Classifications.Financing.Receipts);
        Assert.Equal(20m, comparison.Earlier.Classifications.Reconciliation.ClosingBalance);
        Assert.Equal(20m, comparison.Later.Classifications.Reconciliation.OpeningBalance);
        Assert.Equal(30m, comparison.Later.Classifications.Reconciliation.ClosingBalance);

        var refreshed = await reader.ReadReviewedLedgerCashComparisonAsync(
            f.Company, From, Through, nextFrom, nextFrom, futureCutoff);
        Assert.Equal(10m, refreshed.Later.Classifications.Financing.Receipts);
        Assert.Equal(0m, refreshed.Later.Classifications.Unclassified.Receipts);
        var historical = await reader.ReadReviewedLedgerCashComparisonAsync(
            f.Company, From, Through, nextFrom, nextFrom, earlierCutoff);
        Assert.Equal(10m, historical.Earlier.Classifications.Operating.Receipts);
        Assert.Equal(10m, historical.Later.Classifications.Unclassified.Receipts);
        Assert.Equal(30m, historical.Later.Classifications.Reconciliation.ClosingBalance);
    }

    [PostgreSqlFact]
    public async Task ReviewedComparisonRejectsMismatchedOrUnavailableScopesAndOverlappingPeriods()
    {
        var f = await Seed();
        var nextFrom = Through.AddDays(1);
        await PublishLaterScope(f, nextFrom, f.Bank);
        await using var db = fixture.CreateContext(f.Tenant);
        var reader = new BankingFeedService(db, NullLogger<BankingFeedService>.Instance);
        var cutoff = DateTimeOffset.UtcNow;

        await Assert.ThrowsAsync<ReviewedCashScopeMismatchException>(() =>
            reader.ReadReviewedLedgerCashComparisonAsync(f.Company, From, Through, nextFrom, nextFrom, cutoff));
        await Assert.ThrowsAsync<ReviewedCashScopeUnavailableException>(() =>
            reader.ReadReviewedLedgerCashComparisonAsync(f.Company, From, Through, nextFrom, nextFrom.AddDays(1), cutoff));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            reader.ReadReviewedLedgerCashComparisonAsync(f.Company, From, Through, Through, nextFrom, cutoff));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            reader.ReadReviewedLedgerCashComparisonAsync(f.Company, nextFrom, nextFrom, From, Through, cutoff));
        await using var foreign = fixture.CreateContext($"other-{Guid.NewGuid():N}");
        var foreignReader = new BankingFeedService(foreign, NullLogger<BankingFeedService>.Instance);
        await Assert.ThrowsAsync<ReviewedCashScopeUnavailableException>(() =>
            foreignReader.ReadReviewedLedgerCashComparisonAsync(f.Company, From, Through, nextFrom, nextFrom, cutoff));
    }

    [PostgreSqlFact]
    public async Task ReviewedCashAccrualBasisDoesNotTreatBorrowingOrUncollectedSalesAsOperatingCash()
    {
        var f = await Seed();
        var principal = await SeedClassifier(f);
        await using var provider = WriterProvider();
        await Writer(provider, f.Tenant).RecordAsync(principal, f.Company, f.Scope, f.External, Guid.NewGuid(),
            null, LedgerCashCategory.Financing, "Reviewed borrowing");

        await using var data = fixture.CreateContext(f.Tenant);
        ChartOfAccount Account(string code, AccountClass kind) =>
            new() { CompanyId = f.Company, AccountCode = code, Name = code, AccountType = "Ledger", AccountClass = kind };
        var receivable = Account("1350", AccountClass.Asset);
        var income = Account("4050", AccountClass.Income);
        var expense = Account("5050", AccountClass.Expense);
        var payable = Account("2250", AccountClass.Liability);
        data.AddRange(receivable, income, expense, payable);
        await data.SaveChangesAsync();
        var sale = Post(data, "sale-on-account", From, receivable, income, 40m);
        var accruedExpense = Post(data, "expense-on-account", Through, expense, payable, 5m);
        var laterSale = Post(data, "later-sale-on-account", Through.AddDays(1), receivable, income, 90m);
        await data.SaveChangesAsync();

        var concurrentAccrual = new AfterScopeRead(async () =>
        {
            await using var other = fixture.CreateContext(f.Tenant);
            Post(other, "concurrent-accrual", From, receivable, income, 20m);
            await other.SaveChangesAsync();
        });
        await using var snapshot = fixture.CreateContext(f.Tenant, null, concurrentAccrual);
        var reader = new BankingFeedService(snapshot, NullLogger<BankingFeedService>.Instance);
        var basis = await reader.ReadReviewedCashAccrualBasisAsync(
            f.Company, From, Through, DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.Equal(1, concurrentAccrual.Invocations);
        Assert.Equal(40m, basis.ProfitAndLoss.TotalIncome);
        Assert.Equal(5m, basis.ProfitAndLoss.TotalExpenses);
        Assert.Equal(35m, basis.ProfitAndLoss.NetProfit);
        Assert.Equal(0m, basis.Reviewed.Classifications.Operating.Net);
        Assert.Equal(10m, basis.Reviewed.Classifications.Financing.Receipts);
        Assert.Equal(10m, basis.Reviewed.Classifications.Unclassified.Receipts);
        Assert.Equal(20m, basis.Reviewed.Classifications.Reconciliation.ClosingBalance);

        var refreshed = await reader.ReadReviewedCashAccrualBasisAsync(
            f.Company, From, Through, DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.Equal(55m, refreshed.ProfitAndLoss.NetProfit);
        Assert.Equal(20m, refreshed.Reviewed.Classifications.Reconciliation.ClosingBalance);

        var saleIncome = sale.Lines.Single(line => line.ChartOfAccountId == income.Id).Id;
        var expenseLine = accruedExpense.Lines.Single(line => line.ChartOfAccountId == expense.Id).Id;
        var laterIncome = laterSale.Lines.Single(line => line.ChartOfAccountId == income.Id).Id;
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(5);
        var bridge = await reader.ReadReviewedCashBridgeEvidenceAsync(f.Company, From, Through, cutoff,
            [expenseLine, saleIncome]);
        Assert.Equal(55m, bridge.Basis.ProfitAndLoss.NetProfit);
        Assert.Equal(20m, bridge.Basis.Reviewed.Classifications.Reconciliation.ClosingBalance);
        Assert.Equal(2, bridge.CandidateLines.Count);
        Assert.Equal(40m, bridge.CandidateLines.Single(row => row.JournalLineId == saleIncome).ProfitContribution);
        Assert.Equal(-5m, bridge.CandidateLines.Single(row => row.JournalLineId == expenseLine).ProfitContribution);

        var saleEvidence = bridge.CandidateLines.Single(row => row.JournalLineId == saleIncome);
        var expenseEvidence = bridge.CandidateLines.Single(row => row.JournalLineId == expenseLine);
        var saleSelection = new CashBridgeReviewSelection(f.Company, f.Scope, cutoff, saleEvidence);
        var expenseSelection = new CashBridgeReviewSelection(f.Company, f.Scope, cutoff, expenseEvidence);
        var partial = CashBridgePreview.Calculate(bridge, [expenseSelection]);
        Assert.Equal(5m, Assert.Single(partial.Adjustments).Amount);
        Assert.Equal(saleIncome, Assert.Single(partial.UnselectedCandidateLineIds));
        Assert.Equal(60m, partial.AdjustedAccrualSubtotal);
        Assert.Equal(-60m, partial.DifferenceToClassifiedOperatingCash);
        Assert.Equal(10m, partial.UnclassifiedCashReceipts);
        Assert.Equal(0m, partial.UnclassifiedCashPayments);

        var both = CashBridgePreview.Calculate(bridge, [expenseSelection, saleSelection]);
        Assert.Equal(-40m, both.Adjustments.Single(row => row.JournalLineId == saleIncome).Amount);
        Assert.Equal(20m, both.AdjustedAccrualSubtotal);
        Assert.Empty(both.UnselectedCandidateLineIds);
        Assert.Throws<ArgumentException>(() => CashBridgePreview.Calculate(bridge, [expenseSelection, expenseSelection]));
        Assert.Throws<ArgumentException>(() => CashBridgePreview.Calculate(bridge,
            [expenseSelection with { ReviewCutoff = cutoff.AddSeconds(-1) }]));
        Assert.Throws<ArgumentException>(() => CashBridgePreview.Calculate(bridge,
            [expenseSelection with { Evidence = expenseEvidence with { Debit = 6m } }]));
        Assert.Throws<ArgumentException>(() => CashBridgePreview.Calculate(bridge,
            [expenseSelection with { CompanyId = f.Company + 1 }]));
        Assert.Throws<ArgumentException>(() => CashBridgePreview.Calculate(bridge,
            [expenseSelection with { ScopeRevisionId = f.Scope + 1 }]));

        var cash = await data.ChartOfAccounts.SingleAsync(account => account.Id == f.Bank);
        var cashExpense = Post(data, "expense-paid-immediately", Through, expense, cash, 7m);
        await data.SaveChangesAsync();
        var cashExpenseId = cashExpense.Lines.Single(line => line.ChartOfAccountId == expense.Id).Id;
        foreach (var refused in new[] { Array.Empty<int>(), [expenseLine, expenseLine], [expenseLine, laterIncome],
            [saleIncome, f.NonCash], [cashExpenseId], [int.MaxValue] })
            await Assert.ThrowsAsync<ArgumentException>(() =>
                reader.ReadReviewedCashBridgeEvidenceAsync(f.Company, From, Through, cutoff, refused));

        var otherFirm = await Seed(tenantOverride: f.Tenant, companyCode: "OTHER");
        await Assert.ThrowsAsync<ArgumentException>(() =>
            reader.ReadReviewedCashBridgeEvidenceAsync(otherFirm.Company, From, Through, cutoff, [expenseLine]));
        await using var outsider = fixture.CreateContext($"outside-{Guid.NewGuid():N}");
        var outsideReader = new BankingFeedService(outsider, NullLogger<BankingFeedService>.Instance);
        await Assert.ThrowsAsync<ReviewedCashScopeUnavailableException>(() =>
            outsideReader.ReadReviewedCashBridgeEvidenceAsync(f.Company, From, Through, cutoff, [expenseLine]));

        JournalEntry Post(InventoryDbContext target, string source, DateOnly date, ChartOfAccount debit, ChartOfAccount credit, decimal amount)
        {
            var journal = new JournalEntry
            {
                CompanyId = f.Company, JournalNumber = source, PostingDate = date, CurrencyCode = "USD",
                SourceDocumentType = "SyntheticFixture", SourceDocumentId = source, SourceAction = "Post",
                RequestHash = source, TotalDebit = amount, TotalCredit = amount, PostedAtUtc = DateTime.UtcNow,
                PostedBy = FixtureActor
            };
            journal.Lines.Add(Line(debit, 1, amount, 0m));
            journal.Lines.Add(Line(credit, 2, 0m, amount));
            target.Add(journal);
            return journal;
        }
        JournalLine Line(ChartOfAccount account, int number, decimal debit, decimal credit) => new()
        {
            CompanyId = f.Company, ChartOfAccountId = account.Id, AccountCodeSnapshot = account.AccountCode,
            AccountNameSnapshot = account.Name, LineNumber = number, Debit = debit, Credit = credit
        };
    }

    private async Task<int> PublishLaterScope(Fixture f, DateOnly date, params int[] accounts)
    {
        await using var db = fixture.CreateContext(f.Tenant);
        await using var tx = await db.Database.BeginTransactionAsync();
        var scope = new LedgerCashScope
        {
            TenantId = f.Tenant, CompanyId = f.Company, EffectiveFrom = date, EffectiveThrough = date
        };
        db.Add(scope);
        await db.SaveChangesAsync();
        db.AddRange(accounts.Select(id => new LedgerCashScopeAccount
        {
            TenantId = f.Tenant, CompanyId = f.Company, LedgerCashScopeId = scope.Id, ChartOfAccountId = id
        }));
        await db.SaveChangesAsync();
        scope.IsPublished = true;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return scope.Id;
    }

    [PostgreSqlFact]
    public async Task WriterDoesNotAppendNewDecisionsToLegacyHistory()
    {
        var f = await Seed();
        var principal = await SeedClassifier(f);
        await Add(f, f.External, LedgerCashCategory.Operating);
        await using var db = fixture.CreateContext(f.Tenant);
        var original = await db.LedgerCashDecisions.AsNoTracking().SingleAsync();
        await using var provider = WriterProvider();
        var reviewer = Writer(provider, f.Tenant);

        foreach (LedgerCashCategory? category in new LedgerCashCategory?[] { LedgerCashCategory.Financing, null })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                reviewer.RecordAsync(principal, f.Company, f.Scope, f.External, Guid.NewGuid(),
                    original.Id, category, "Synthetic review"));
            Assert.Equal("Legacy cash decision history is read-only.", error.Message);
        }

        Assert.Equal(original.Id, (await db.LedgerCashDecisions.AsNoTracking().SingleAsync()).Id);
        Assert.False(await db.AuditLogs.AnyAsync(log => log.Action == CashDecisionService.AuditAction));
    }

    [PostgreSqlFact]
    public async Task ClassifierCompanyChoicesRequireCurrentStoredGrantsAndUseBoundedCursor()
    {
        var f = await Seed();
        var foreign = await Seed();
        var principal = await SeedClassifier(f);
        var claimOnly = await SeedClassifier(f, grantRole: false);
        var names = WriterOptions.Value.ClaimsIdentity;
        string actor = principal.FindFirst(names.UserIdClaimType)!.Value;
        await using var db = fixture.CreateContext(f.Tenant);
        var next = Company("NEXT");
        var viewOnly = Company("VIEW");
        var noGrant = Company("NO-GRANT");
        var inactive = Company("INACTIVE", false);
        db.AddRange(next, viewOnly, noGrant, inactive);
        await db.SaveChangesAsAsync("fixture");
        var nextGrant = Grant(next, CompanyCapability.Approve);
        db.AddRange(nextGrant, Grant(viewOnly, CompanyCapability.View), Grant(inactive, CompanyCapability.Approve));
        await db.SaveChangesAsAsync("fixture");

        await using var provider = WriterProvider();
        var reviewer = Writer(provider, f.Tenant);
        var first = await reviewer.ListReviewCompaniesAsync(principal, pageSize: 1);
        Assert.Equal(new CashDecisionService.CompanyChoice(f.Company, "CASH", "Cash Fixture"), Assert.Single(first.Items));
        Assert.Equal(f.Company, first.NextAfterCompanyId);
        var second = await reviewer.ListReviewCompaniesAsync(principal, first.NextAfterCompanyId!.Value, 1);
        Assert.Equal(new CashDecisionService.CompanyChoice(next.Id, next.Code, next.LegalName), Assert.Single(second.Items));
        Assert.Null(second.NextAfterCompanyId);
        Assert.Empty((await reviewer.ListReviewCompaniesAsync(claimOnly)).Items);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Writer(provider, foreign.Tenant).ListReviewCompaniesAsync(principal));
        await Assert.ThrowsAsync<ArgumentException>(() => reviewer.ListReviewCompaniesAsync(principal, pageSize: 51));

        nextGrant.IsActive = false;
        await db.SaveChangesAsAsync("fixture");
        Assert.Empty((await reviewer.ListReviewCompaniesAsync(principal, f.Company)).Items);
        var user = await db.Users.SingleAsync(row => row.Id == actor);
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.UtcNow.AddHours(1);
        await db.SaveChangesAsAsync("fixture");
        Assert.Empty((await reviewer.ListReviewCompaniesAsync(principal)).Items);
        user.LockoutEnd = null;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        await db.SaveChangesAsAsync("fixture");
        Assert.Empty((await reviewer.ListReviewCompaniesAsync(principal)).Items);

        Company Company(string code, bool active = true) =>
            new() { Code = code, LegalName = code, BaseCurrency = "USD", IsActive = active };
        CompanyMembership Grant(Company company, CompanyCapability capabilities) =>
            new() { CompanyId = company.Id, UserId = actor, Capabilities = capabilities, IsActive = true };
    }

    [PostgreSqlFact]
    public async Task ClassifierCanListOnlyPublishedCompanyScopesUsingBoundedCursor()
    {
        var f = await Seed();
        var other = await Seed();
        var principal = await SeedClassifier(f);
        var roleClaimOnly = await SeedClassifier(f, grantRole: false);
        await using var db = fixture.CreateContext(f.Tenant);
        var draft = new LedgerCashScope
        {
            TenantId = f.Tenant, CompanyId = f.Company,
            EffectiveFrom = Through.AddDays(1), EffectiveThrough = Through.AddDays(2)
        };
        await using var draftTransaction = await db.Database.BeginTransactionAsync();
        db.LedgerCashScopes.Add(draft);
        await db.SaveChangesAsAsync("fixture");

        await using var provider = WriterProvider();
        var reviewer = Writer(provider, f.Tenant);
        var initial = await reviewer.ListPublishedScopesAsync(principal, f.Company, pageSize: 1);
        Assert.Equal(new CashDecisionService.ScopeChoice(f.Scope, From, Through), Assert.Single(initial.Items));
        Assert.Null(initial.NextAfterScopeId);
        Assert.Empty((await reviewer.ListPublishedScopesAsync(principal, f.Company, f.Scope)).Items);

        db.LedgerCashScopeAccounts.Add(new LedgerCashScopeAccount
        {
            TenantId = f.Tenant, CompanyId = f.Company, LedgerCashScopeId = draft.Id, ChartOfAccountId = f.Bank
        });
        await db.SaveChangesAsAsync("fixture");
        draft.IsPublished = true;
        await db.SaveChangesAsAsync("fixture");
        await draftTransaction.CommitAsync();
        var first = await reviewer.ListPublishedScopesAsync(principal, f.Company, pageSize: 1);
        Assert.Equal(f.Scope, Assert.Single(first.Items).Id);
        Assert.Equal(f.Scope, first.NextAfterScopeId);
        var next = await reviewer.ListPublishedScopesAsync(principal, f.Company, first.NextAfterScopeId!.Value, 1);
        Assert.Equal(draft.Id, Assert.Single(next.Items).Id);
        Assert.Null(next.NextAfterScopeId);

        await Assert.ThrowsAsync<ArgumentException>(() => reviewer.ListPublishedScopesAsync(principal, f.Company, pageSize: 51));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reviewer.ListPublishedScopesAsync(roleClaimOnly, f.Company));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reviewer.ListPublishedScopesAsync(principal, other.Company));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Writer(provider, other.Tenant).ListPublishedScopesAsync(principal, other.Company));
    }

    [PostgreSqlFact]
    public async Task ClassifierPreviewRequiresStoredRoleAndExactCompanyGrant()
    {
        var f = await Seed();
        var foreign = await Seed();
        var principal = await SeedClassifier(f);
        var roleClaimOnly = await SeedClassifier(f, grantRole: false);
        await Add(f, f.External, LedgerCashCategory.Operating);
        await using var provider = WriterProvider();
        var reviewer = Writer(provider, f.Tenant);

        var legacy = await reviewer.PreviewAsync(principal, f.Company, f.Scope, f.External);
        Assert.NotNull(legacy);
        Assert.Equal(CashLineReviewState.LegacyHistory, legacy.State);
        Assert.Null(legacy.CurrentDecisionId);
        Assert.Null(await reviewer.PreviewAsync(principal, f.Company, f.Scope, f.NonCash));
        Assert.Null(await reviewer.PreviewAsync(principal, f.Company, foreign.Scope, foreign.External));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            reviewer.PreviewAsync(roleClaimOnly, f.Company, f.Scope, f.External));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            reviewer.PreviewAsync(principal, foreign.Company, foreign.Scope, foreign.External));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Writer(provider, foreign.Tenant).PreviewAsync(principal, foreign.Company, foreign.Scope, foreign.External));

        await using var db = fixture.CreateContext(f.Tenant);
        var actor = principal.FindFirst(WriterOptions.Value.ClaimsIdentity.UserIdClaimType)!.Value;
        var membership = await db.CompanyMemberships.SingleAsync(m => m.UserId == actor);
        membership.Capabilities = CompanyCapability.View;
        await db.SaveChangesAsAsync("fixture");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            reviewer.PreviewAsync(principal, f.Company, f.Scope, f.External));
        Assert.False(await db.AuditLogs.AnyAsync(log => log.Action == CashDecisionService.AuditAction));
    }

    [PostgreSqlFact]
    public async Task ClassifierPreviewDoesNotReturnEvidenceAfterGrantRevokedDuringRead()
    {
        var f = await Seed();
        var principal = await SeedClassifier(f);
        var actor = principal.FindFirst(WriterOptions.Value.ClaimsIdentity.UserIdClaimType)!.Value;
        var hook = new AfterScopeRead(async () =>
        {
            await using var db = fixture.CreateContext(f.Tenant);
            var membership = await db.CompanyMemberships.SingleAsync(m => m.UserId == actor);
            membership.IsActive = false;
            await db.SaveChangesAsAsync("fixture");
        });
        await using var provider = WriterProvider(hook);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Writer(provider, f.Tenant).PreviewAsync(principal, f.Company, f.Scope, f.External));
        Assert.Equal(1, hook.Invocations);
    }

    [PostgreSqlFact]
    public async Task ClassifierCanPagePostedCashLinesWithoutExpandingTheSealedScope()
    {
        var f = await Seed();
        var other = await Seed();
        var principal = await SeedClassifier(f);
        var claimOnly = await SeedClassifier(f, grantRole: false);
        await using var provider = WriterProvider();
        var reviewer = Writer(provider, f.Tenant);
        var first = Assert.IsType<CashLineChoicePage>(
            await reviewer.ListReviewLinesAsync(principal, f.Company, f.Scope, pageSize: 2));
        Assert.Equal(new[] { f.External, f.SecondExternal }.Order(), first.Items.Select(line => line.Id));
        Assert.Equal(first.Items[^1].Id, first.NextAfterLineId);
        var second = Assert.IsType<CashLineChoicePage>(
            await reviewer.ListReviewLinesAsync(principal, f.Company, f.Scope, first.NextAfterLineId!.Value, 2));
        Assert.Equal(2, second.Items.Count);
        Assert.Null(second.NextAfterLineId);
        Assert.Contains(second.Items, line => line.Id == f.Internal && line.Debit == 10m && line.Credit == 0m);
        Assert.Contains(second.Items, line => line.AccountId == f.Till && line.Debit == 0m && line.Credit == 10m);
        Assert.DoesNotContain(first.Items.Concat(second.Items), line => line.Id == f.NonCash || line.Id == f.Later);
        Assert.Equal(CashLineReviewState.InternalTransfer,
            (await reviewer.PreviewAsync(principal, f.Company, f.Scope, f.Internal))!.State);
        Assert.Null(await reviewer.ListReviewLinesAsync(principal, f.Company, other.Scope));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            reviewer.ListReviewLinesAsync(principal, other.Company, other.Scope));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            reviewer.ListReviewLinesAsync(claimOnly, f.Company, f.Scope));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            reviewer.ListReviewLinesAsync(principal, f.Company, f.Scope, pageSize: 51));
    }

    [PostgreSqlFact]
    public async Task ClassifierLineListDoesNotReturnRowsAfterGrantRevokedDuringRead()
    {
        var f = await Seed();
        var principal = await SeedClassifier(f);
        var actor = principal.FindFirst(WriterOptions.Value.ClaimsIdentity.UserIdClaimType)!.Value;
        var hook = new AfterScopeRead(async () =>
        {
            await using var db = fixture.CreateContext(f.Tenant);
            var membership = await db.CompanyMemberships.SingleAsync(m => m.UserId == actor);
            membership.IsActive = false;
            await db.SaveChangesAsAsync("fixture");
        });
        await using var provider = WriterProvider(hook);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Writer(provider, f.Tenant).ListReviewLinesAsync(principal, f.Company, f.Scope));
        Assert.Equal(1, hook.Invocations);
    }

    [PostgreSqlFact]
    public async Task ExactCashLineLookupDistinguishesTransferIneligibleAndLegacyEvidence()
    {
        var f = await Seed();
        var other = await Seed();
        await Add(f, f.External, LedgerCashCategory.Operating);
        await using var db = fixture.CreateContext(f.Tenant);
        var service = new BankingFeedService(db, NullLogger<BankingFeedService>.Instance);

        var legacy = await service.ReadCashLineReviewEvidenceAsync(f.Company, f.Scope, f.External);
        Assert.NotNull(legacy);
        Assert.Equal(CashLineReviewState.LegacyHistory, legacy.State);
        Assert.Null(legacy.CurrentDecisionId);
        Assert.Null(legacy.Category);
        var unreviewed = await service.ReadCashLineReviewEvidenceAsync(f.Company, f.Scope, f.SecondExternal);
        Assert.NotNull(unreviewed);
        Assert.Equal(CashLineReviewState.Unreviewed, unreviewed.State);
        Assert.Equal(10m, unreviewed.Debit);
        Assert.Equal(0m, unreviewed.Credit);
        Assert.Equal(From, unreviewed.PostingDate);
        var transfer = await service.ReadCashLineReviewEvidenceAsync(f.Company, f.Scope, f.Internal);
        Assert.NotNull(transfer);
        Assert.Equal(CashLineReviewState.InternalTransfer, transfer.State);
        Assert.Null(transfer.Category);

        Assert.Null(await service.ReadCashLineReviewEvidenceAsync(f.Company, f.Scope, f.NonCash));
        Assert.Null(await service.ReadCashLineReviewEvidenceAsync(f.Company, f.Scope, f.Later));
        Assert.Null(await service.ReadCashLineReviewEvidenceAsync(other.Company, f.Scope, f.External));
        Assert.Null(await service.ReadCashLineReviewEvidenceAsync(f.Company, other.Scope, f.External));
        Assert.Null(await service.ReadCashLineReviewEvidenceAsync(f.Company, f.Scope, other.External));
        Assert.Null(await service.ReadCashLineReviewEvidenceAsync(other.Company, other.Scope, other.External));
    }

    [PostgreSqlFact]
    public async Task ExactCashLineLookupDoesNotExcludeOffsettingCashLegsInACompoundJournal()
    {
        var f = await Seed();
        await using var db = fixture.CreateContext(f.Tenant);
        int liability = await db.ChartOfAccounts.Where(a => a.CompanyId == f.Company &&
            a.AccountClass == AccountClass.Liability).Select(a => a.Id).SingleAsync();
        var compound = new JournalEntry
        {
            CompanyId = f.Company, JournalNumber = "COMPOUND", PostingDate = From, CurrencyCode = "USD",
            SourceDocumentType = "SyntheticFixture", SourceDocumentId = "COMPOUND", SourceAction = "Post",
            RequestHash = "COMPOUND", TotalDebit = 80m, TotalCredit = 80m, PostedAtUtc = DateTime.UtcNow,
            PostedBy = FixtureActor
        };
        var receipt = Line(f.Bank, 1, 40m, 0m);
        var payment = Line(f.Till, 2, 0m, 40m);
        compound.Lines.Add(receipt);
        compound.Lines.Add(payment);
        compound.Lines.Add(Line(liability, 3, 40m, 0m));
        compound.Lines.Add(Line(liability, 4, 0m, 40m));
        db.Add(compound);
        await db.SaveChangesAsync();
        var reader = new BankingFeedService(db, NullLogger<BankingFeedService>.Instance);
        var scopedReceipt = await reader.ReadCashLineReviewEvidenceAsync(f.Company, f.Scope, receipt.Id);
        var scopedPayment = await reader.ReadCashLineReviewEvidenceAsync(f.Company, f.Scope, payment.Id);
        Assert.NotNull(scopedReceipt);
        Assert.NotNull(scopedPayment);
        Assert.Equal(CashLineReviewState.Unreviewed, scopedReceipt.State);
        Assert.Equal(CashLineReviewState.Unreviewed, scopedPayment.State);
        Assert.Equal(40m, scopedReceipt.Debit);
        Assert.Equal(40m, scopedPayment.Credit);

        JournalLine Line(int accountId, int number, decimal debit, decimal credit) => new()
        {
            CompanyId = f.Company, ChartOfAccountId = accountId, LineNumber = number, Debit = debit,
            Credit = credit, AccountCodeSnapshot = "Synthetic", AccountNameSnapshot = "Synthetic"
        };
    }

    [PostgreSqlFact]
    public async Task ExactCashLineLookupUsesOneSnapshotAndRetainsWithdrawnPredecessor()
    {
        var f = await Seed();
        var principal = await SeedClassifier(f);
        await using var provider = WriterProvider();
        var writer = Writer(provider, f.Tenant);
        var original = await writer.RecordAsync(principal, f.Company, f.Scope, f.External,
            Guid.NewGuid(), null, LedgerCashCategory.Operating, "Synthetic initial review");
        long withdrawal = 0;
        var interceptor = new AfterScopeRead(async () =>
        {
            withdrawal = await writer.RecordAsync(principal, f.Company, f.Scope, f.External,
                Guid.NewGuid(), original, null, "Synthetic review withdrawal");
        });
        await using var db = fixture.CreateContext(f.Tenant, null, interceptor);
        var reader = new BankingFeedService(db, NullLogger<BankingFeedService>.Instance);
        var before = await reader.ReadCashLineReviewEvidenceAsync(f.Company, f.Scope, f.External);
        Assert.Equal(1, interceptor.Invocations);
        Assert.True(withdrawal > original);
        Assert.NotNull(before);
        Assert.Equal(CashLineReviewState.Classified, before.State);
        Assert.Equal(LedgerCashCategory.Operating, before.Category);
        Assert.Equal(original, before.CurrentDecisionId);

        var after = await reader.ReadCashLineReviewEvidenceAsync(f.Company, f.Scope, f.External);
        Assert.NotNull(after);
        Assert.Equal(CashLineReviewState.Withdrawn, after.State);
        Assert.Null(after.Category);
        Assert.Equal(withdrawal, after.CurrentDecisionId);
    }

    [PostgreSqlFact]
    public async Task ReviewedCashApiChecksExactCompanyViewBeforeReadingAndDisclosesGrossUnclassified()
    {
        var f = await Seed();
        var principal = await SeedClassifier(f);
        var other = await Seed();
        await using var provider = WriterProvider();
        await Writer(provider, f.Tenant).RecordAsync(principal, f.Company, f.Scope, f.External, Guid.NewGuid(),
            null, LedgerCashCategory.Financing, "Approved borrowing");
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(5).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        await using var db = fixture.CreateContext(f.Tenant);
        var access = new Mock<ICurrentUserAuthorization>(MockBehavior.Strict);
        access.Setup(x => x.CanAccessCompanyAsync(principal, f.Company, CompanyCapability.View)).ReturnsAsync(true);
        access.Setup(x => x.CanAccessCompanyAsync(principal, other.Company, CompanyCapability.View)).ReturnsAsync(false);
        var controller = new ReviewedCashFlowController(
            new BankingFeedService(db, NullLogger<BankingFeedService>.Instance), access.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = principal } }
        };
        Assert.IsType<ForbidResult>(await controller.Get(other.Company, From, Through, cutoff));

        var ok = Assert.IsType<OkObjectResult>(await controller.Get(f.Company, From, Through, cutoff));
        var payload = Assert.IsType<ApiResponse<ReviewedCashFlowResponse>>(ok.Value).Data!;
        Assert.Equal(10m, payload.Financing.Receipts);
        Assert.Equal(10m, payload.Unclassified.Receipts);
        Assert.Equal(20m, payload.NetMovement);
        Assert.False(payload.IsFullyClassified);
        Assert.Equal(f.Scope, payload.ScopeRevisionId);
        var problem = Assert.IsAssignableFrom<ObjectResult>(await controller.Get(f.Company, From, Through.AddDays(1), cutoff));
        Assert.Equal(409, problem.StatusCode);
        Assert.Equal("/problems/reviewed-cash-scope-unavailable", Assert.IsType<ProblemDetails>(problem.Value).Type);
        var missingOffset = Assert.IsAssignableFrom<ObjectResult>(
            await controller.Get(f.Company, From, Through, "2026-01-31T12:00:00"));
        Assert.Equal(400, missingOffset.StatusCode);
        access.Verify(x => x.CanAccessCompanyAsync(principal, other.Company, CompanyCapability.View), Times.Once);
        access.Verify(x => x.CanAccessCompanyAsync(principal, f.Company, CompanyCapability.View), Times.Exactly(3));
    }

    [PostgreSqlFact]
    public async Task ReviewedCashHttpRouteRequiresBearerAndRejectsOtherTenantCompany()
    {
        var f = await Seed(tenantOverride: "test-tenant");
        var foreign = await Seed();
        using var app = new PostgreSqlOrganizationApiFactory(fixture);
        using var anonymous = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var authorized = app.CreateAuthenticatedClient();
        const string query = "?fromDate=2026-01-01&toDate=2026-01-31&reviewCutoff=2026-12-31T23%3A59%3A59Z";
        string Route(int companyId) => $"/api/v1/companies/{companyId}/statements/reviewed-cash-flow{query}";

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Route(f.Company))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await authorized.GetAsync(Route(foreign.Company))).StatusCode);
        using var response = await authorized.GetAsync(Route(f.Company));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var result = await response.Content.ReadFromJsonAsync<ApiResponse<ReviewedCashFlowResponse>>();
        Assert.NotNull(result?.Data);
        Assert.Equal(f.Scope, result.Data.ScopeRevisionId);
        Assert.Equal(20m, result.Data.Unclassified.Receipts);
        Assert.False(result.Data.IsFullyClassified);
    }

    private sealed class AfterScopeRead(Func<Task> publish) : DbCommandInterceptor
    {
        internal int Invocations { get; private set; }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (Invocations == 0 && command.CommandText.Contains("FROM \"LedgerCashScopes\"", StringComparison.Ordinal))
            {
                Invocations++;
                await publish();
            }
            return result;
        }
    }

    private static readonly IOptions<IdentityOptions> WriterOptions = Options.Create(new IdentityOptions());

    private ServiceProvider WriterProvider(params IInterceptor[] interceptors) => new ServiceCollection()
        .AddLogging()
        .AddScoped<ITenantContext, TenantContext>()
        .AddScoped(provider => fixture.CreateContext(
            provider.GetRequiredService<ITenantContext>().TenantId, null, interceptors))
        .BuildServiceProvider();

    private static CashDecisionService Writer(ServiceProvider provider, string tenant)
    {
        var tenantContext = new TenantContext();
        tenantContext.SetTenant(tenant);
        return new CashDecisionService(provider.GetRequiredService<IServiceScopeFactory>(), tenantContext, WriterOptions);
    }

    private async Task<ClaimsPrincipal> SeedClassifier(Fixture f, bool grantRole = true)
    {
        await using var db = fixture.CreateContext(f.Tenant);
        string actor = Guid.NewGuid().ToString("N");
        string stamp = Guid.NewGuid().ToString("N");
        db.Users.Add(new ApplicationUser { TenantId = f.Tenant, Id = actor, UserName = actor, SecurityStamp = stamp });
        await db.SaveChangesAsAsync("fixture");
        db.CompanyMemberships.Add(new CompanyMembership
        {
            CompanyId = f.Company, UserId = actor, Capabilities = CompanyCapability.Approve, IsActive = true
        });
        if (grantRole)
        {
            var role = await db.Roles.SingleOrDefaultAsync(role => role.Name == CashDecisionService.ClassifierRole);
            if (role is null)
            {
                role = new IdentityRole(CashDecisionService.ClassifierRole);
                db.Roles.Add(role);
            }
            db.UserRoles.Add(new IdentityUserRole<string> { UserId = actor, RoleId = role.Id });
        }
        await db.SaveChangesAsAsync("fixture");
        var names = WriterOptions.Value.ClaimsIdentity;
        return new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(names.UserIdClaimType, actor),
            new Claim(names.SecurityStampClaimType, stamp),
            new Claim(names.RoleClaimType, CashDecisionService.ClassifierRole),
            new Claim("tenant_id", f.Tenant)
        ], IdentityConstants.ApplicationScheme));
    }

    private sealed class FailDecisionAudit : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<AuditLog>().Any(entry =>
                entry.State == EntityState.Added && entry.Entity.Action == CashDecisionService.AuditAction))
                throw new InvalidOperationException("Synthetic decision receipt failure.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private async Task<LedgerCashDecision> Add(Fixture f, int line, LedgerCashCategory? category, long? prior = null)
    {
        await using var db = fixture.CreateContext(f.Tenant);
        var decision = new LedgerCashDecision
        {
            TenantId = f.Tenant, CompanyId = f.Company, LedgerCashScopeId = f.Scope,
            JournalLineId = line, SupersedesDecisionId = prior, Category = category, ActorId = FixtureActor, Reason = "Synthetic review"
        };
        db.Add(decision);
        await db.SaveChangesAsync();
        return decision;
    }

    private static async Task Reject(string state, Func<Task> write)
    {
        var error = await Record.ExceptionAsync(write);
        var pg = Assert.IsType<PostgresException>(error is DbUpdateException ? error.InnerException : error);
        Assert.Equal(state, pg.SqlState);
    }

    private async Task<Fixture> Seed(Func<string, InventoryDbContext>? create = null, string? tenantOverride = null, string companyCode = "CASH")
    {
        string tenant = tenantOverride ?? $"cash-decision-{Guid.NewGuid():N}";
        await using var db = create is null ? fixture.CreateContext(tenant) : create(tenant);
        var company = new Company { Code = companyCode, LegalName = "Cash Fixture", BaseCurrency = "USD" };
        db.Add(company);
        await db.SaveChangesAsync();
        var bank = Account("1000", AccountClass.Asset);
        var till = Account("1010", AccountClass.Asset);
        var funding = Account("2000", AccountClass.Liability);
        db.AddRange(bank, till, funding);
        await db.SaveChangesAsync();
        ChartOfAccount Account(string code, AccountClass kind) =>
            new() { CompanyId = company.Id, AccountCode = code, Name = code, AccountType = "Ledger", AccountClass = kind };

        int scopeId;
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var scope = new LedgerCashScope { TenantId = tenant, CompanyId = company.Id, EffectiveFrom = From, EffectiveThrough = Through };
            db.Add(scope);
            await db.SaveChangesAsync();
            db.AddRange(new[] { bank.Id, till.Id }.Select(accountId => new LedgerCashScopeAccount
            {
                TenantId = tenant, CompanyId = company.Id, LedgerCashScopeId = scope.Id, ChartOfAccountId = accountId
            }));
            await db.SaveChangesAsync();
            scope.IsPublished = true;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            scopeId = scope.Id;
        }

        var external = Journal("01", From, bank, funding);
        var second = Journal("02", From, till, funding);
        var later = Journal("03", Through.AddDays(1), bank, funding);
        var internalTransfer = Journal("04", From, bank, till);
        await db.SaveChangesAsync();
        return new Fixture(tenant, company.Id, scopeId, bank.Id, till.Id,
            external.Lines.Single(line => line.LineNumber == 1).Id, external.Lines.Single(line => line.LineNumber == 2).Id, second.Lines.Single(line => line.LineNumber == 1).Id, later.Lines.Single(line => line.LineNumber == 1).Id, internalTransfer.Lines.Single(line => line.LineNumber == 1).Id);

        JournalEntry Journal(string number, DateOnly date, ChartOfAccount debit, ChartOfAccount credit)
        {
            var journal = new JournalEntry
            {
                CompanyId = company.Id, JournalNumber = number, PostingDate = date, CurrencyCode = "USD",
                SourceDocumentType = "SyntheticFixture", SourceDocumentId = number, SourceAction = "Post",
                RequestHash = number, TotalDebit = 10m, TotalCredit = 10m, PostedAtUtc = DateTime.UtcNow, PostedBy = FixtureActor
            };
            journal.Lines.Add(Line(debit, 1, 10m, 0m));
            journal.Lines.Add(Line(credit, 2, 0m, 10m));
            db.Add(journal);
            return journal;
        }
        JournalLine Line(ChartOfAccount account, int number, decimal debit, decimal credit) => new()
        {
            CompanyId = company.Id, ChartOfAccountId = account.Id, AccountCodeSnapshot = account.AccountCode,
            AccountNameSnapshot = account.Name, LineNumber = number, Debit = debit, Credit = credit
        };
    }

    private sealed record Fixture(string Tenant, int Company, int Scope, int Bank, int Till,
        int External, int NonCash, int SecondExternal, int Later, int Internal);
}
