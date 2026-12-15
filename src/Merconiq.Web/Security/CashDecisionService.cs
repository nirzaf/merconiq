using System.Security.Claims;
using System.Text.Json;
using Merconiq.Core.Entities;
using Merconiq.Core.Interfaces;
using Merconiq.Core.Models;
using Merconiq.Core.Services;
using Merconiq.Infrastructure.Data;
using Merconiq.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Merconiq.Web.Security;

/// <summary>Internal boundary for historical cash-line review. No public endpoint or role provisioning.</summary>
internal sealed class CashDecisionService(
    IServiceScopeFactory scopeFactory,
    ITenantContext requestTenant,
    IOptions<IdentityOptions> identityOptions)
{
    internal const string ClassifierRole = "CashLineClassifier";
    internal const string AuditAction = "RecordedCashDecision";

    public async Task<long> RecordAsync(
        ClaimsPrincipal principal, int companyId, int scopeId, int journalLineId,
        Guid requestId, long? expectedDecisionId, LedgerCashCategory? category, string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(reason);
        reason = reason.Trim();
        if (companyId <= 0 || scopeId <= 0 || journalLineId <= 0 || requestId == Guid.Empty ||
            expectedDecisionId is <= 0 || reason.Length is < 1 or > 500 ||
            (category is { } value && !Enum.IsDefined(value)) ||
            (expectedDecisionId is null && category is null))
            throw new ArgumentException("Supply valid decision identifiers, category and reason.");

        var (tenant, actor, securityStamp) = RequireBoundIdentity(principal);
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = ResolveDatabase(scope.ServiceProvider, tenant);
        var unit = new UnitOfWork(db);

        long? resultId = null;
        await unit.ExecuteInTransactionAsync(async () =>
        {
            // Serialize retries by actor, company and key. Read trusted Identity and membership
            // in the same transaction, and hold shared locks until the decision commits.
            await unit.AcquireTenantOperationLockAsync(
                FormattableString.Invariant($"cash-decision-request:{companyId}:{actor}:{requestId:N}"), cancellationToken);
            var trustedActor = await RequireCurrentGrantAsync(db, tenant, actor, securityStamp,
                companyId, cancellationToken);

            var replay = await FindRequestAsync(db, companyId, trustedActor, requestId, cancellationToken);
            if (replay is not null)
            {
                if (!IsExactRequest(replay))
                    throw new InvalidOperationException("The request ID is already bound to a different cash decision.");
                resultId = replay.Id;
                return;
            }

            await unit.AcquireTenantOperationLockAsync(
                FormattableString.Invariant($"cash-decision-line:{companyId}:{scopeId}:{journalLineId}"),
                cancellationToken);
            var sequence = db.LedgerCashDecisions.AsNoTracking().Where(decision =>
                decision.CompanyId == companyId && decision.LedgerCashScopeId == scopeId &&
                decision.JournalLineId == journalLineId);
            // Legacy histories are intentionally excluded from reviewed reports. Do not append a
            // new decision that would appear saved but remain excluded. Check under the line lock,
            // after exact replay so existing successful request IDs remain idempotent.
            if (await sequence.AnyAsync(
                    decision => decision.RequestId == null || decision.RequestId == Guid.Empty, cancellationToken))
                throw new InvalidOperationException("Legacy cash decision history is read-only.");

            long? leaf = await sequence.Where(decision =>
                    !sequence.Any(successor => successor.SupersedesDecisionId == decision.Id))
                .Select(decision => (long?)decision.Id).SingleOrDefaultAsync(cancellationToken);
            if (expectedDecisionId != leaf)
                throw new InvalidOperationException("The reviewed cash decision changed. Refresh before retrying.");

            var decision = new LedgerCashDecision
            {
                TenantId = tenant, CompanyId = companyId, LedgerCashScopeId = scopeId,
                JournalLineId = journalLineId, RequestId = requestId,
                SupersedesDecisionId = expectedDecisionId, Category = category,
                ActorId = trustedActor, Reason = reason
            };
            // PostgreSQL enforces published scope, eligible line, immutable history and sequence integrity.
            db.LedgerCashDecisions.Add(decision);
            await db.SaveChangesAsAsync(trustedActor, cancellationToken);
            db.AuditLogs.Add(new AuditLog
            {
                TenantId = tenant, EntityName = nameof(LedgerCashDecision), Action = AuditAction,
                Username = trustedActor, Timestamp = decision.RecordedAt.UtcDateTime,
                KeyValues = JsonSerializer.Serialize(new { decision.Id, companyId, scopeId, journalLineId }),
                NewValues = JsonSerializer.Serialize(new
                {
                    requestId, expectedDecisionId, category = category?.ToString(), reason
                })
            });
            await db.SaveChangesAsAsync(trustedActor, cancellationToken);
            resultId = decision.Id;
        }, cancellationToken, async () => resultId is { } id &&
            await FindRequestAsync(db, companyId, actor, requestId, cancellationToken) is { } recorded &&
            recorded.Id == id && IsExactRequest(recorded));

        return resultId ?? throw new InvalidOperationException("No cash decision was returned.");

        bool IsExactRequest(LedgerCashDecision existing) =>
            existing.LedgerCashScopeId == scopeId && existing.JournalLineId == journalLineId &&
            existing.SupersedesDecisionId == expectedDecisionId && existing.Category == category &&
            string.Equals(existing.Reason, reason, StringComparison.Ordinal);
    }

    public async Task<CashLineReviewEvidence?> PreviewAsync(
        ClaimsPrincipal principal, int companyId, int scopeId, int journalLineId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (companyId <= 0 || scopeId <= 0 || journalLineId <= 0)
            throw new ArgumentException("A company, published scope, and posted journal line are required.");

        var (tenant, actor, securityStamp) = RequireBoundIdentity(principal);
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = ResolveDatabase(scope.ServiceProvider, tenant);
        // The shared authorization query releases its row locks after each statement here.
        // Do not hold a transaction across the evidence reader's separate repeatable read.
        await RequireCurrentGrantAsync(db, tenant, actor, securityStamp, companyId, cancellationToken);
        var banking = new BankingFeedService(db,
            scope.ServiceProvider.GetRequiredService<ILogger<BankingFeedService>>());
        var evidence = await banking.ReadCashLineReviewEvidenceAsync(companyId, scopeId, journalLineId, cancellationToken);
        await RequireCurrentGrantAsync(db, tenant, actor, securityStamp, companyId, cancellationToken);
        return evidence;
    }

    public async Task<CashLineChoicePage?> ListReviewLinesAsync(
        ClaimsPrincipal principal, int companyId, int scopeId, int afterLineId = 0, int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (companyId <= 0 || scopeId <= 0 || afterLineId < 0 || pageSize is < 1 or > 50)
            throw new ArgumentException("Supply a company, published scope, nonnegative cursor, and page size from 1 to 50.");

        var (tenant, actor, securityStamp) = RequireBoundIdentity(principal);
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = ResolveDatabase(scope.ServiceProvider, tenant);
        await RequireCurrentGrantAsync(db, tenant, actor, securityStamp, companyId, cancellationToken);
        var banking = new BankingFeedService(db,
            scope.ServiceProvider.GetRequiredService<ILogger<BankingFeedService>>());
        var choices = await banking.ListCashLineChoicesAsync(companyId, scopeId, afterLineId, pageSize, cancellationToken);
        await RequireCurrentGrantAsync(db, tenant, actor, securityStamp, companyId, cancellationToken);
        return choices;
    }

    internal sealed record CompanyChoice(int Id, string Code, string LegalName);
    internal sealed record CompanyChoicePage(IReadOnlyList<CompanyChoice> Items, int? NextAfterCompanyId);

    public async Task<CompanyChoicePage> ListReviewCompaniesAsync(
        ClaimsPrincipal principal, int afterCompanyId = 0, int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (afterCompanyId < 0 || pageSize is < 1 or > 50)
            throw new ArgumentException("Supply a nonnegative cursor and a page size from 1 to 50.");

        var (tenant, actor, securityStamp) = RequireBoundIdentity(principal);
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = ResolveDatabase(scope.ServiceProvider, tenant);
        // Fetch only companies with a current explicit approval grant; no tenant-wide fallback.
        var rows = await ReadCurrentGrantsAsync(db, tenant, actor, securityStamp,
            0, afterCompanyId, pageSize + 1, ClassifierRole, cancellationToken);
        if (rows.Select(row => row.Id).Distinct().Count() != rows.Count)
            throw new UnauthorizedAccessException("Ambiguous company approval grants.");
        return rows.Count <= pageSize
            ? new CompanyChoicePage(rows, null)
            : new CompanyChoicePage(rows.GetRange(0, pageSize), rows[pageSize - 1].Id);
    }

    internal sealed record ScopeChoice(int Id, DateOnly From, DateOnly Through);
    internal sealed record ScopeChoicePage(IReadOnlyList<ScopeChoice> Items, int? NextAfterScopeId);

    public async Task<ScopeChoicePage> ListPublishedScopesAsync(
        ClaimsPrincipal principal, int companyId, int afterScopeId = 0, int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (companyId <= 0 || afterScopeId < 0 || pageSize is < 1 or > 50)
            throw new ArgumentException("Supply a company, a nonnegative cursor and a page size from 1 to 50.");

        var (tenant, actor, securityStamp) = RequireBoundIdentity(principal);
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = ResolveDatabase(scope.ServiceProvider, tenant);
        await RequireCurrentGrantAsync(db, tenant, actor, securityStamp, companyId, cancellationToken);
        var rows = await db.LedgerCashScopes.AsNoTracking()
            .Where(record => record.CompanyId == companyId && record.IsPublished && record.Id > afterScopeId)
            .OrderBy(record => record.Id).Take(pageSize + 1)
            .Select(record => new ScopeChoice(record.Id, record.EffectiveFrom, record.EffectiveThrough))
            .ToArrayAsync(cancellationToken);
        await RequireCurrentGrantAsync(db, tenant, actor, securityStamp, companyId, cancellationToken);
        return rows.Length <= pageSize
            ? new ScopeChoicePage(rows, null)
            : new ScopeChoicePage(rows[..pageSize], rows[pageSize - 1].Id);
    }

    private (string Tenant, string Actor, string SecurityStamp) RequireBoundIdentity(ClaimsPrincipal principal) =>
        RequireBoundIdentity(principal, requestTenant, identityOptions.Value, "cash classifier");

    internal static (string Tenant, string Actor, string SecurityStamp) RequireBoundIdentity(
        ClaimsPrincipal principal, ITenantContext requestTenant, IdentityOptions identityOptions, string reviewer)
    {
        var identities = principal.Identities.Where(identity => identity.IsAuthenticated).Take(2).ToArray();
        if (identities.Length != 1 || !requestTenant.IsResolved)
            throw new UnauthorizedAccessException($"An authenticated, tenant-bound {reviewer} is required.");
        var identity = identities[0];
        string tenant = requestTenant.TenantId;
        var claims = identityOptions.ClaimsIdentity;
        string? actor = GetSingleValue(identity, claims.UserIdClaimType);
        string? securityStamp = GetSingleValue(identity, claims.SecurityStampClaimType);
        if (string.IsNullOrEmpty(actor) || string.IsNullOrEmpty(securityStamp) ||
            !string.Equals(GetSingleValue(identity, "tenant_id"), tenant, StringComparison.Ordinal))
            throw new UnauthorizedAccessException($"An authenticated, tenant-bound {reviewer} is required.");

        return (tenant, actor, securityStamp);
    }

    internal static InventoryDbContext ResolveDatabase(IServiceProvider services, string tenant, string operation = "Cash classification")
    {
        var scopedTenant = services.GetRequiredService<ITenantContext>();
        if (!scopedTenant.IsResolved)
            scopedTenant.SetTenant(tenant);
        if (!string.Equals(scopedTenant.TenantId, tenant, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("The review scope is not bound to the authenticated tenant.");

        var db = services.GetRequiredService<InventoryDbContext>();
        if (!db.Database.IsNpgsql())
            throw new InvalidOperationException($"{operation} requires PostgreSQL.");
        return db;
    }

    private static async Task<string> RequireCurrentGrantAsync(
        InventoryDbContext db, string tenant, string actor, string securityStamp, int companyId,
        CancellationToken cancellationToken)
    {
        // Keep row locks until the encompassing write transaction commits.
        var verified = await ReadCurrentGrantsAsync(db, tenant, actor, securityStamp,
            companyId, 0, 2, ClassifierRole, cancellationToken);
        if (verified.Count != 1)
            throw new UnauthorizedAccessException("A dedicated classifier role and active company approval grant are required.");
        return actor;
    }

    internal static Task<List<CompanyChoice>> ReadCurrentGrantsAsync(
        InventoryDbContext db, string tenant, string actor, string securityStamp, int companyId,
        int afterCompanyId, int limit, string role, CancellationToken cancellationToken,
        CompanyCapability requiredCapabilities = CompanyCapability.Approve) =>
        db.Database.SqlQuery<CompanyChoice>($"""
            SELECT c."Id", c."Code", c."LegalName"
            FROM "AspNetUsers" u
            JOIN "CompanyMemberships" gm ON gm."TenantId" = u."TenantId" AND gm."UserId" = u."Id"
            JOIN "Companies" c ON c."TenantId" = gm."TenantId" AND c."Id" = gm."CompanyId"
            JOIN "AspNetUserRoles" ur ON ur."UserId" = u."Id"
            JOIN "AspNetRoles" r ON r."Id" = ur."RoleId"
            WHERE u."TenantId" = {tenant} AND u."Id" = {actor} AND u."SecurityStamp" = {securityStamp}
              AND (NOT u."LockoutEnabled" OR u."LockoutEnd" IS NULL OR u."LockoutEnd" <= CURRENT_TIMESTAMP)
              AND ({companyId} = 0 OR c."Id" = {companyId}) AND c."Id" > {afterCompanyId}
              AND c."IsActive" AND gm."IsActive"
              AND (gm."Capabilities" & {(int)requiredCapabilities}) = {(int)requiredCapabilities}
              AND r."Name" = {role}
            ORDER BY c."Id"
            LIMIT {limit}
            FOR SHARE OF u, gm, c, ur, r
            """).ToListAsync(cancellationToken);

    private static Task<LedgerCashDecision?> FindRequestAsync(
        InventoryDbContext db, int companyId, string actor, Guid requestId, CancellationToken cancellationToken) =>
        db.LedgerCashDecisions.AsNoTracking().SingleOrDefaultAsync(decision =>
            decision.CompanyId == companyId && decision.ActorId == actor && decision.RequestId == requestId,
            cancellationToken);

    private static string? GetSingleValue(ClaimsIdentity identity, string kind)
    {
        var values = identity.FindAll(kind).Take(2).ToArray();
        return values.Length == 1 && !string.IsNullOrWhiteSpace(values[0].Value) ? values[0].Value : null;
    }
}
