using System.Security.Claims;
using System.Text.Json;
using Merconiq.Core.Entities;
using Merconiq.Core.Interfaces;
using Merconiq.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Merconiq.Web.Security;

/// <summary>Internal tenant security operation. Sets only the stored reviewer role, never company access.</summary>
internal sealed class DepreciationReviewerRoleService(
    IServiceScopeFactory scopeFactory, ITenantContext requestTenant, IOptions<IdentityOptions> identityOptions)
{
    internal const string AuditAction = "ChangedDepreciationReviewerRole";

    public async Task<bool> SetAsync(ClaimsPrincipal principal, string targetUserId, bool grant,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetUserId);
        if (targetUserId.Length > 450)
            throw new ArgumentOutOfRangeException(nameof(targetUserId));
        var (tenant, actor, stamp) = CashDecisionService.RequireBoundIdentity(
            principal, requestTenant, identityOptions.Value, "tenant administrator");
        if (string.Equals(actor, targetUserId, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("An administrator cannot change their own depreciation reviewer role.");

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = CashDecisionService.ResolveDatabase(scope.ServiceProvider, tenant, "Depreciation reviewer administration");
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var unit = new UnitOfWork(db);
        bool changed = false;
        const string roleName = DepreciationReviewService.ReviewerRole;

        await unit.ExecuteInTransactionAsync(async () =>
        {
            changed = false;
            db.ChangeTracker.Clear();
            // Identity role definitions are shared. Serialize definition creation, then lock users
            // in the same order so another administrator cannot race the authorization or target update.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({roleName}, 0))", cancellationToken);
            await db.Database.SqlQuery<string>($"""
                SELECT "Id" AS "Value" FROM "AspNetUsers"
                WHERE "TenantId" = {tenant} AND "Id" IN ({actor}, {targetUserId})
                ORDER BY "Id" FOR UPDATE
                """).ToListAsync(cancellationToken);
            var allowed = await db.Database.SqlQuery<string>($"""
                SELECT r."Id" AS "Value"
                FROM "AspNetUsers" u JOIN "AspNetUserRoles" ur ON ur."UserId" = u."Id"
                JOIN "AspNetRoles" r ON r."Id" = ur."RoleId"
                WHERE u."TenantId" = {tenant} AND u."Id" = {actor} AND u."SecurityStamp" = {stamp}
                  AND (NOT u."LockoutEnabled" OR u."LockoutEnd" IS NULL OR u."LockoutEnd" <= CURRENT_TIMESTAMP)
                  AND r."Name" = {AdminBootstrapService.AdministratorRole}
                FOR SHARE OF ur, r
                """).ToListAsync(cancellationToken);
            if (allowed.Count != 1)
                throw new UnauthorizedAccessException("A current stored tenant administrator role is required.");

            var target = await users.FindByIdAsync(targetUserId);
            if (target is null || !string.Equals(target.TenantId, tenant, StringComparison.Ordinal))
                throw new KeyNotFoundException("User not found in the current tenant.");
            if (await users.IsInRoleAsync(target, roleName) == grant)
                return;
            if (grant && !await roles.RoleExistsAsync(roleName))
                EnsureSucceeded(await roles.CreateAsync(new IdentityRole(roleName)));
            EnsureSucceeded(grant ? await users.AddToRoleAsync(target, roleName)
                : await users.RemoveFromRoleAsync(target, roleName));
            EnsureSucceeded(await users.UpdateSecurityStampAsync(target));
            db.AuditLogs.Add(new AuditLog
            {
                TenantId = tenant, EntityName = nameof(ApplicationUser), Action = AuditAction, Username = actor,
                Timestamp = DateTime.UtcNow, KeyValues = JsonSerializer.Serialize(new { targetUserId }),
                NewValues = JsonSerializer.Serialize(new { role = roleName, granted = grant })
            });
            await db.SaveChangesAsAsync(actor, cancellationToken);
            changed = true;
        }, cancellationToken);
        return changed;
    }

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException("Could not update the depreciation reviewer role.");
    }
}
