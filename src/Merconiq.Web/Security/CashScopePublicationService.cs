using System.Security.Claims;
using System.Text.Json;
using Merconiq.Core.Entities;
using Merconiq.Core.Interfaces;
using Merconiq.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Merconiq.Web.Security;

/// <summary>Internal server boundary for sealing an explicit historical cash-account scope.
/// No endpoint or grant provisioning is installed. Callers must supply their authenticated
/// server principal; no user, role, or tenant identifier is accepted as request data.</summary>
internal sealed class CashScopePublicationService(
    IServiceScopeFactory scopeFactory,
    ITenantContext requestTenant,
    IOptions<IdentityOptions> identityOptions)
{
    internal const string PublisherRole = "CashScopePublisher";
    internal const string AuditAction = "PublishedCashScope";

    public async Task<int> PublishAsync(
        ClaimsPrincipal principal, int companyId, DateOnly effectiveFrom, DateOnly effectiveThrough,
        IReadOnlyCollection<int> accountIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(accountIds);
        if (companyId <= 0 || effectiveFrom > effectiveThrough)
            throw new ArgumentException("Supply a positive company ID and ordered effective dates.");
        var accounts = accountIds.Order().ToArray();
        if (accounts.Length == 0 || accounts[0] <= 0 || accounts.Distinct().Count() != accounts.Length)
            throw new ArgumentException("Cash scope requires a nonempty set of unique positive account IDs.", nameof(accountIds));

        var identities = principal.Identities.Where(identity => identity.IsAuthenticated).Take(2).ToArray();
        if (identities.Length != 1 || !requestTenant.IsResolved)
            throw new UnauthorizedAccessException("An authenticated, tenant-bound cash scope publisher is required.");
        var identity = identities[0];
        string tenant = requestTenant.TenantId;
        var claims = identityOptions.Value.ClaimsIdentity;
        string? actor = GetSingleValue(identity, claims.UserIdClaimType);
        string? securityStamp = GetSingleValue(identity, claims.SecurityStampClaimType);
        if (string.IsNullOrEmpty(actor) || string.IsNullOrEmpty(securityStamp) ||
            !string.Equals(GetSingleValue(identity, "tenant_id"), tenant, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("An authenticated, tenant-bound cash scope publisher is required.");

        await using var scope = scopeFactory.CreateAsyncScope();
        var scopedTenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        if (!scopedTenant.IsResolved)
            scopedTenant.SetTenant(tenant);
        if (!string.Equals(scopedTenant.TenantId, tenant, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("The publication scope is not bound to the authenticated tenant.");

        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        if (!db.Database.IsNpgsql())
            throw new InvalidOperationException("Cash scope publication requires PostgreSQL.");
        var unit = new UnitOfWork(db);

        int? revisionId = null;
        await unit.ExecuteInTransactionAsync(async () =>
        {
            // Serialize retries for this tenant/company. Read trusted Identity and membership
            // in the same transaction, and hold shared locks until publication commits.
            await unit.AcquireTenantOperationLockAsync(
                FormattableString.Invariant($"cash-scope-publish:{companyId}"), cancellationToken);
            var verified = await db.Database.SqlQuery<string>($"""
                SELECT u."Id" AS "Value"
                FROM "AspNetUsers" u
                JOIN "CompanyMemberships" gm ON gm."TenantId" = u."TenantId" AND gm."UserId" = u."Id"
                JOIN "Companies" c ON c."TenantId" = gm."TenantId" AND c."Id" = gm."CompanyId"
                JOIN "AspNetUserRoles" ur ON ur."UserId" = u."Id"
                JOIN "AspNetRoles" r ON r."Id" = ur."RoleId"
                WHERE u."TenantId" = {tenant} AND u."Id" = {actor} AND u."SecurityStamp" = {securityStamp}
                  AND (NOT u."LockoutEnabled" OR u."LockoutEnd" IS NULL OR u."LockoutEnd" <= CURRENT_TIMESTAMP)
                  AND c."Id" = {companyId} AND c."IsActive" AND gm."IsActive"
                  AND (gm."Capabilities" & {(int)CompanyCapability.Approve}) = {(int)CompanyCapability.Approve}
                  AND r."Name" = {PublisherRole}
                FOR SHARE OF u, gm, c, ur, r
                """).ToListAsync(cancellationToken);
            if (verified.Count != 1)
                throw new UnauthorizedAccessException("A dedicated publisher role and active company approval grant are required.");
            var trustedActor = verified[0];

            var overlaps = await db.LedgerCashScopes.AsNoTracking()
                .Where(revision => revision.CompanyId == companyId && revision.IsPublished &&
                    revision.EffectiveFrom <= effectiveThrough && revision.EffectiveThrough >= effectiveFrom)
                .Take(2).ToArrayAsync(cancellationToken);
            if (overlaps.Length > 0)
            {
                var overlapping = overlaps[0];
                if (overlaps.Length == 1 && overlapping.EffectiveFrom == effectiveFrom && overlapping.EffectiveThrough == effectiveThrough &&
                    await HasSamePublicationAsync(db, overlapping.Id, companyId, trustedActor, accounts, cancellationToken))
                {
                    revisionId = overlapping.Id;
                    return;
                }
                throw new InvalidOperationException("An overlapping cash scope is already published.");
            }

            var eligibleCount = await db.ChartOfAccounts.AsNoTracking().CountAsync(account =>
                account.CompanyId == companyId && accounts.Contains(account.Id) &&
                account.AccountClass == AccountClass.Asset && !account.IsGroupAccount, cancellationToken);
            if (eligibleCount != accounts.Length)
                throw new ArgumentException("All selected accounts must be leaf assets in the authorized company.", nameof(accountIds));

            var revision = new LedgerCashScope
            {
                TenantId = tenant,
                CompanyId = companyId,
                EffectiveFrom = effectiveFrom,
                EffectiveThrough = effectiveThrough
            };
            db.Add(revision);
            await db.SaveChangesAsAsync(trustedActor, cancellationToken);
            db.AddRange(accounts.Select(accountId => new LedgerCashScopeAccount
            {
                LedgerCashScopeId = revision.Id,
                TenantId = tenant,
                CompanyId = companyId,
                ChartOfAccountId = accountId
            }));
            await db.SaveChangesAsAsync(trustedActor, cancellationToken);
            revision.IsPublished = true;
            db.AuditLogs.Add(new AuditLog
            {
                TenantId = tenant,
                EntityName = nameof(LedgerCashScope),
                Action = AuditAction,
                Username = trustedActor,
                Timestamp = DateTime.UtcNow,
                KeyValues = ReceiptKey(revision.Id, companyId),
                NewValues = JsonSerializer.Serialize(new { effectiveFrom, effectiveThrough, accounts })
            });
            await db.SaveChangesAsAsync(trustedActor, cancellationToken);
            revisionId = revision.Id;
        }, cancellationToken, async () => revisionId.HasValue &&
            await HasSamePublicationAsync(db, revisionId.Value, companyId, actor, accounts, cancellationToken));

        return revisionId ?? throw new InvalidOperationException("No published cash scope was returned.");
    }

    private static string? GetSingleValue(ClaimsIdentity identity, string kind)
    {
        var values = identity.FindAll(kind).Take(2).ToArray();
        return values.Length == 1 && !string.IsNullOrWhiteSpace(values[0].Value) ? values[0].Value : null;
    }

    private static string ReceiptKey(int revisionId, int companyId) =>
        JsonSerializer.Serialize(new { revisionId, companyId });

    private static async Task<bool> HasSamePublicationAsync(
        InventoryDbContext db, int revisionId, int companyId, string actor,
        int[] accounts, CancellationToken cancellationToken)
    {
        var key = ReceiptKey(revisionId, companyId);
        if (!await db.LedgerCashScopes.AsNoTracking().AnyAsync(
            scope => scope.Id == revisionId && scope.CompanyId == companyId && scope.IsPublished, cancellationToken) ||
            !await db.AuditLogs.AsNoTracking().AnyAsync(log =>
                log.EntityName == nameof(LedgerCashScope) && log.Action == AuditAction &&
                log.Username == actor && log.KeyValues == key, cancellationToken))
            return false;

        var existing = await db.LedgerCashScopeAccounts.AsNoTracking()
            .Where(account => account.LedgerCashScopeId == revisionId && account.CompanyId == companyId)
            .OrderBy(account => account.ChartOfAccountId)
            .Select(account => account.ChartOfAccountId)
            .ToArrayAsync(cancellationToken);
        return existing.SequenceEqual(accounts);
    }
}
