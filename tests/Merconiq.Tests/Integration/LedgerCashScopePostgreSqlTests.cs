using Merconiq.Core.Entities;
using Merconiq.Infrastructure.Data;
using Merconiq.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Merconiq.Tests.Integration;

[Collection(PostgreSqlIntegrationCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class LedgerCashScopePostgreSqlTests(PostgreSqlIntegrationFixture fixture)
{
    private static readonly DateOnly From = new(2026, 1, 1);
    private static readonly DateOnly Through = new(2026, 1, 31);

    [PostgreSqlFact]
    public async Task PublishedScopeIsImmutableAndCannotOverlapButMayBeAdjacent()
    {
        string tenant = NewTenant();
        await using var db = fixture.CreateContext(tenant);
        var (company, account) = await Seed(db);
        var first = await Publish(tenant, company, account, From, Through);
        var adjacent = await Publish(tenant, company, account, Through.AddDays(1), Through.AddDays(8));
        Assert.NotEqual(first, adjacent);
        await Reject("23514", () => Publish(tenant, company, account, Through, Through.AddDays(1)));
        await Reject("55000", () => db.Database.ExecuteSqlAsync(
            $"""UPDATE "LedgerCashScopes" SET "EffectiveThrough" = {Through.AddDays(2)} WHERE "Id"={first}"""));
        await Reject("55000", () => db.Database.ExecuteSqlAsync(
            $"""DELETE FROM "LedgerCashScopeAccounts" WHERE "LedgerCashScopeId"={first}"""));
        await Reject("55000", () => db.Database.ExecuteSqlAsync(
            $"""
                INSERT INTO "LedgerCashScopeAccounts" ("LedgerCashScopeId","CompanyId","TenantId","ChartOfAccountId")
                VALUES ({first},{company},{tenant},{account})
                """));
        await Reject("55000", () => db.Database.ExecuteSqlAsync(
            $"""DELETE FROM "LedgerCashScopes" WHERE "Id"={first}"""));
        Assert.Equal(2, await db.LedgerCashScopes.AsNoTracking().CountAsync(s => s.IsPublished));
    }

    [PostgreSqlFact]
    public async Task RejectsUnpublishedRowsForeignAccountsAndNonAssetLeaves()
    {
        string tenant = NewTenant();
        string otherTenant = NewTenant();
        await using var db = fixture.CreateContext(tenant);
        await using var other = fixture.CreateContext(otherTenant);
        var (company, account) = await Seed(db);
        var (_, siblingAccount) = await Seed(db);
        var (_, foreignAccount) = await Seed(other);
        var (liabilityCompany, liability) = await Seed(db, AccountClass.Liability);

        await Reject("23503", () => Publish(tenant, company, siblingAccount, From, Through));
        await Reject("23503", () => Publish(tenant, company, foreignAccount, From, Through));
        await Reject("23514", () => Publish(tenant, liabilityCompany, liability, From, Through));
        await Reject("23514", () => Publish(tenant, company, account, Through, From));

        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.LedgerCashScopes.Add(NewScope(tenant, company, From, Through));
            await db.SaveChangesAsync();
            await Reject("23514", () => tx.CommitAsync());
        }

        await Publish(tenant, company, account, From, Through);
        Assert.Empty(await other.LedgerCashScopes.ToListAsync());
    }

    [PostgreSqlFact]
    public async Task ConcurrentOverlappingPublicationCommitsAtMostOneRevision()
    {
        string tenant = NewTenant();
        await using var db = fixture.CreateContext(tenant);
        var (company, account) = await Seed(db);

        async Task<bool> Attempt()
        {
            try { await Publish(tenant, company, account, From, Through); return true; }
            catch (PostgresException e) when (e.SqlState == "23514") { return false; }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23514" }) { return false; }
        }
        var results = await Task.WhenAll(Attempt(), Attempt());
        Assert.Single(results, accepted => accepted);
        Assert.Single(await db.LedgerCashScopes.AsNoTracking().ToListAsync());
    }

    [PostgreSqlFact]
    public async Task MigrationKeepsExistingAccountsAndRefusesToDiscardPublishedHistory()
    {
        const string predecessor = "20261011174134_AddFullErpNextParityExtensions";
        const string migration = "20261214164719_AddLedgerCashScopes";
        string schema = $"cash_scope_{Guid.NewGuid():N}";
        await using var server = new NpgsqlConnection(fixture.ConnectionString);
        await server.OpenAsync();
        await using (var create = new NpgsqlCommand($"""CREATE SCHEMA "{schema}" """, server))
            await create.ExecuteNonQueryAsync();

        try
        {
            var connection = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { SearchPath = schema }.ConnectionString;
            var options = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(connection).Options;
            string tenant = NewTenant();
            await using var db = new InventoryDbContext(options, new TestTenantContext(tenant));
            await db.Database.MigrateAsync(predecessor);
            var (company, account) = await Seed(db);

            await db.Database.MigrateAsync();
            Assert.Empty(await db.LedgerCashScopes.ToListAsync());
            await db.Database.MigrateAsync(predecessor); // Empty migration can be safely rolled back.
            await db.Database.MigrateAsync();
            Assert.True(await db.ChartOfAccounts.AnyAsync(a => a.Id == account && a.CompanyId == company));
            var scope = await PublishInContext(db, tenant, company, account, From, Through);

            await Reject("55000", () => db.Database.MigrateAsync(predecessor));
            Assert.Contains(migration, await db.Database.GetAppliedMigrationsAsync());
            Assert.True(await db.LedgerCashScopes.AnyAsync(r => r.Id == scope && r.IsPublished));
            Assert.True(await db.LedgerCashScopeAccounts.AnyAsync(a => a.LedgerCashScopeId == scope));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"""DROP SCHEMA "{schema}" CASCADE""", server);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static string NewTenant() => $"cash-scope-{Guid.NewGuid():N}";
    private static LedgerCashScope NewScope(string tenant, int company, DateOnly from, DateOnly through) =>
        new() { TenantId = tenant, CompanyId = company, EffectiveFrom = from, EffectiveThrough = through };

    private async Task<int> Publish(string tenant, int company, int account, DateOnly from, DateOnly through)
    {
        await using var db = fixture.CreateContext(tenant);
        return await PublishInContext(db, tenant, company, account, from, through);
    }

    private static async Task<int> PublishInContext(InventoryDbContext db, string tenant, int company, int account, DateOnly from, DateOnly through)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var scope = NewScope(tenant, company, from, through);
        db.Add(scope);
        await db.SaveChangesAsync();
        db.Add(new LedgerCashScopeAccount
        {
            LedgerCashScopeId = scope.Id, TenantId = tenant, CompanyId = company, ChartOfAccountId = account
        });
        await db.SaveChangesAsync();
        scope.IsPublished = true;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return scope.Id;
    }

    private static async Task Reject(string sqlState, Func<Task> attemptedWrite)
    {
        var failure = await Record.ExceptionAsync(attemptedWrite);
        Assert.NotNull(failure);
        var pg = Assert.IsType<PostgresException>(failure is DbUpdateException ? failure.InnerException : failure);
        Assert.Equal(sqlState, pg.SqlState);
    }

    private static async Task<(int Company, int Account)> Seed(InventoryDbContext db, AccountClass kind = AccountClass.Asset)
    {
        var company = new Company { Code = $"S-{Guid.NewGuid():N}"[..10], LegalName = "Scope Test Co", BaseCurrency = "USD" };
        db.Companies.Add(company);
        await db.SaveChangesAsAsync("scope-fixture");
        var account = new ChartOfAccount
        {
            CompanyId = company.Id, AccountCode = "1000", Name = "Test Ledger", AccountType = "Ledger", AccountClass = kind
        };
        db.ChartOfAccounts.Add(account);
        await db.SaveChangesAsAsync("scope-fixture");
        return (company.Id, account.Id);
    }
}
