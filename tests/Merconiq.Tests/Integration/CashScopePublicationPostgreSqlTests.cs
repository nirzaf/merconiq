using System.Security.Claims;
using Merconiq.Core.Entities;
using Merconiq.Core.Interfaces;
using Merconiq.Infrastructure.Data;
using Merconiq.Web.Security;
using Merconiq.Web.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Merconiq.Tests.Integration;

[Collection(PostgreSqlIntegrationCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class CashScopePublicationPostgreSqlTests(PostgreSqlIntegrationFixture fixture)
{
    private static readonly DateOnly From = new(2026, 1, 1);
    private static readonly DateOnly Through = new(2026, 1, 31);
    private static readonly IOptions<IdentityOptions> AuthenticationOptions = Options.Create(new IdentityOptions());

    [PostgreSqlFact]
    public async Task ScopedPublicationRecordsTrustedActorAndExactRetryReturnsSameFact()
    {
        var input = await SeedAsync();
        await using var provider = Services();
        var service = Authorize(provider, input.Tenant);
        var request = Principal(input);
        var accountIds = new[] { input.Account1, input.Account2 };
        var results = await Task.WhenAll(
            service.PublishAsync(request, input.Company, From, Through, accountIds),
            service.PublishAsync(request, input.Company, From, Through, accountIds.Reverse().ToArray()));
        Assert.Equal(results[0], results[1]);

        await using var db = fixture.CreateContext(input.Tenant);
        var saved = await db.LedgerCashScopes.SingleAsync();
        Assert.True(saved.IsPublished);
        Assert.Equal(results[0], saved.Id);
        Assert.Equal(2, await db.LedgerCashScopeAccounts.CountAsync());
        var receipt = await db.AuditLogs.SingleAsync(log => log.Action == CashScopePublicationService.AuditAction);
        Assert.Equal(input.Actor, receipt.Username);
        Assert.Contains($"\"revisionId\":{saved.Id}", receipt.KeyValues);
        Assert.DoesNotContain("request-display-name", receipt.NewValues);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PublishAsync(request, input.Company, From, Through, [input.Account1]));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PublishAsync(request, input.Company, Through, Through.AddDays(3), accountIds));
        Assert.Single(await db.AuditLogs.Where(log => log.Action == CashScopePublicationService.AuditAction).ToListAsync());
    }

    [PostgreSqlFact]
    public async Task DedicatedRoleAndFreshExactCompanyGrantAreBothRequired()
    {
        var input = await SeedAsync(grantRole: false);
        var foreign = await SeedAsync();
        await using var provider = Services();
        var service = Authorize(provider, input.Tenant);
        var request = Principal(input);
        Task<int> Submit(int company, int account) => service.PublishAsync(request, company, From, Through, [account]);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit(input.Company, input.Account1));
        await using var db = fixture.CreateContext(input.Tenant);
        await AddRoleAsync(db, input.Actor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit(foreign.Company, foreign.Account1));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit(input.SiblingCompany, input.SiblingAccount));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PublishAsync(
            Principal(input with { Tenant = foreign.Tenant }), input.Company, From, Through, [input.Account1]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PublishAsync(
            Principal(input with { Stamp = Guid.NewGuid().ToString("N") }), input.Company, From, Through, [input.Account1]));
        await Assert.ThrowsAsync<ArgumentException>(() => Submit(input.Company, input.SiblingAccount));
        await Assert.ThrowsAsync<ArgumentException>(() => Submit(input.Company, foreign.Account1));

        var membership = await db.CompanyMemberships.SingleAsync(membership => membership.UserId == input.Actor);
        membership.IsActive = false;
        await db.SaveChangesAsAsync("test administrator");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit(input.Company, input.Account1));
        Assert.Empty(await db.LedgerCashScopes.ToListAsync());
    }

    [PostgreSqlFact]
    public async Task AuditReceiptFailureRollsBackRevisionAndMembership()
    {
        var input = await SeedAsync();
        await using var provider = Services(new FailPublicationAuditInterceptor());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Authorize(provider, input.Tenant).PublishAsync(
            Principal(input), input.Company, From, Through, [input.Account1]));
        await using var db = fixture.CreateContext(input.Tenant);
        Assert.Empty(await db.LedgerCashScopes.ToListAsync());
        Assert.Empty(await db.LedgerCashScopeAccounts.ToListAsync());
        Assert.Empty(await db.AuditLogs.Where(log => log.Action == CashScopePublicationService.AuditAction).ToListAsync());
    }

    private ServiceProvider Services(params IInterceptor[] interceptors) => new ServiceCollection()
        .AddScoped<ITenantContext, TenantContext>()
        .AddScoped(provider => fixture.CreateContext(
            provider.GetRequiredService<ITenantContext>().TenantId, null, interceptors))
        .BuildServiceProvider();

    private static CashScopePublicationService Authorize(ServiceProvider provider, string tenant)
    {
        var request = new TenantContext();
        request.SetTenant(tenant);
        return new CashScopePublicationService(
            provider.GetRequiredService<IServiceScopeFactory>(), request, AuthenticationOptions);
    }

    private static ClaimsPrincipal Principal(Input input)
    {
        var names = AuthenticationOptions.Value.ClaimsIdentity;
        return new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(names.UserIdClaimType, input.Actor),
            new Claim(names.SecurityStampClaimType, input.Stamp),
            new Claim(names.UserNameClaimType, "request-display-name"),
            new Claim(names.RoleClaimType, CashScopePublicationService.PublisherRole),
            new Claim("tenant_id", input.Tenant)
        ], IdentityConstants.ApplicationScheme));
    }

    private async Task<Input> SeedAsync(bool grantRole = true)
    {
        string tenant = $"scope-pub-{Guid.NewGuid():N}";
        string actor = Guid.NewGuid().ToString("N");
        string stamp = Guid.NewGuid().ToString("N");
        await using var db = fixture.CreateContext(tenant);
        var company = new Company { Code = "MAIN", LegalName = "Main Company", BaseCurrency = "USD" };
        var sibling = new Company { Code = "SIB", LegalName = "Sibling Company", BaseCurrency = "USD" };
        db.AddRange(company, sibling);
        db.Users.Add(new ApplicationUser { TenantId = tenant, Id = actor, UserName = actor, SecurityStamp = stamp });
        await db.SaveChangesAsAsync("fixture");
        var account1 = NewAccount(company, "1000");
        var account2 = NewAccount(company, "1010");
        var siblingAccount = NewAccount(sibling, "1000");
        db.AddRange(account1, account2, siblingAccount);
        db.CompanyMemberships.Add(new CompanyMembership
        {
            CompanyId = company.Id, UserId = actor, Capabilities = CompanyCapability.Approve, IsActive = true
        });
        await db.SaveChangesAsAsync("fixture");
        if (grantRole) await AddRoleAsync(db, actor);

        return new Input(tenant, actor, stamp, company.Id, sibling.Id, account1.Id, account2.Id, siblingAccount.Id);
    }

    private static ChartOfAccount NewAccount(Company company, string code) => new()
    {
        CompanyId = company.Id, AccountCode = code, Name = "Bank " + code, AccountType = "Ledger", AccountClass = AccountClass.Asset
    };

    private static async Task AddRoleAsync(InventoryDbContext db, string actor)
    {
        var role = await db.Roles.SingleOrDefaultAsync(role => role.Name == CashScopePublicationService.PublisherRole);
        if (role is null)
        {
            role = new IdentityRole(CashScopePublicationService.PublisherRole);
            db.Roles.Add(role);
            await db.SaveChangesAsAsync("fixture");
        }
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = actor, RoleId = role.Id });
        await db.SaveChangesAsAsync("fixture");
    }

    private sealed record Input(string Tenant, string Actor, string Stamp, int Company, int SiblingCompany,
        int Account1, int Account2, int SiblingAccount);

    private sealed class FailPublicationAuditInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<AuditLog>().Any(entry =>
                entry.State == EntityState.Added && entry.Entity.Action == CashScopePublicationService.AuditAction))
                throw new InvalidOperationException("Synthetic receipt write failure.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
