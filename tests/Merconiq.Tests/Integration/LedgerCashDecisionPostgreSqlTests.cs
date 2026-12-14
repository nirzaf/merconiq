using Merconiq.Core.Entities;
using Merconiq.Core.Services;
using Merconiq.Infrastructure.Data;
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

    private async Task<Fixture> Seed()
    {
        string tenant = $"cash-decision-{Guid.NewGuid():N}";
        await using var db = fixture.CreateContext(tenant);
        var company = new Company { Code = "CASH", LegalName = "Cash Fixture", BaseCurrency = "USD" };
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
