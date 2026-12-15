using System.Security.Claims;
using System.Text.Json;
using Merconiq.Core.Entities;
using Merconiq.Core.Interfaces;
using Merconiq.Infrastructure.Data;
using Merconiq.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Merconiq.Web.Security;

/// <summary>Checks live authority before reading evidence or recording an internal review decision.</summary>
internal sealed class DepreciationReviewService(
    IServiceScopeFactory scopeFactory, ITenantContext requestTenant, IOptions<IdentityOptions> identityOptions) : IDepreciationReviewReader
{
    internal const string ReviewerRole = "DepreciationReviewApprover";
    internal const string AuditAction = "RecordedDepreciationReview";

    private const CompanyCapability ReviewCapabilities = CompanyCapability.Approve | CompanyCapability.ReviewDepreciation;

    public async Task<CashDecisionService.CompanyChoicePage> ListReviewCompaniesAsync(ClaimsPrincipal principal,
        int afterCompanyId, int pageSize, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (afterCompanyId < 0 || pageSize is < 1 or > 50)
            throw new ArgumentException("Supply a nonnegative cursor and a page size from 1 to 50.");

        var (tenant, actor, stamp) = CashDecisionService.RequireBoundIdentity(
            principal, requestTenant, identityOptions.Value, "depreciation reviewer");
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = CashDecisionService.ResolveDatabase(scope.ServiceProvider, tenant, "Depreciation review");
        var companies = await CashDecisionService.ReadCurrentGrantsAsync(db, tenant, actor, stamp, 0,
            afterCompanyId, pageSize + 1, ReviewerRole, cancellationToken, ReviewCapabilities);
        if (companies.Select(item => item.Id).Distinct().Count() != companies.Count)
            throw new UnauthorizedAccessException("Ambiguous company approval grants.");
        return companies.Count <= pageSize
            ? new CashDecisionService.CompanyChoicePage(companies, null)
            : new CashDecisionService.CompanyChoicePage(companies.GetRange(0, pageSize), companies[pageSize - 1].Id);
    }

    public Task<int?> FindPublishedScopeAsync(ClaimsPrincipal principal, int companyId,
        DateOnly fromDate, DateOnly throughDate, CancellationToken cancellationToken = default)
    {
        if (fromDate == default || fromDate > throughDate)
            throw new ArgumentException("Supply valid, ordered reporting dates.");

        return ReadDatabaseWithApprovalAsync(principal, companyId, async (db, _) =>
        {
            var scopes = await db.LedgerCashScopes.AsNoTracking()
                .Where(record => record.CompanyId == companyId && record.IsPublished &&
                    record.EffectiveFrom <= fromDate && record.EffectiveThrough >= throughDate)
                .Select(record => record.Id).Take(2).ToArrayAsync(cancellationToken);
            return scopes.Length == 1 ? (int?)scopes[0] : null;
        }, cancellationToken);
    }

    public Task<DepreciationCandidatePage?> ListCandidatesAsync(ClaimsPrincipal principal,
        int companyId, int scopeId, DateOnly fromDate, DateOnly throughDate, int afterLineId = 0,
        int pageSize = 25, CancellationToken cancellationToken = default) =>
        ReadWithApprovalAsync(principal, companyId,
            banking => banking.ListDepreciationCandidatesAsync(companyId, scopeId, fromDate,
                throughDate, afterLineId, pageSize, cancellationToken), cancellationToken);

    public Task<RecordedDepreciationBridgePreview> PreviewAsync(ClaimsPrincipal principal,
        int companyId, DateOnly fromDate, DateOnly throughDate, DateTimeOffset cutoff,
        IReadOnlyCollection<int> selectedLineIds, CancellationToken cancellationToken = default) =>
        ReadWithApprovalAsync(principal, companyId,
            banking => banking.ReadRecordedDepreciationBridgePreviewAsync(companyId, fromDate,
                throughDate, cutoff, selectedLineIds, cancellationToken), cancellationToken);

    public Task<RecordedDepreciationBridgePreview> PreviewScopedAsync(ClaimsPrincipal principal,
        int companyId, int scopeId, DateOnly fromDate, DateOnly throughDate, DateTimeOffset cutoff,
        IReadOnlyCollection<int> selectedLineIds, CancellationToken cancellationToken = default) =>
        ReadWithApprovalAsync(principal, companyId,
            banking => banking.ReadScopedDepreciationBridgePreviewAsync(companyId, scopeId, fromDate,
                throughDate, cutoff, selectedLineIds, cancellationToken), cancellationToken);

    internal Task<ReviewedDepreciationPeriod> ReadPeriodAsync(ClaimsPrincipal principal, int companyId,
        DateOnly fromDate, DateOnly throughDate, DateTimeOffset cutoff, CancellationToken cancellationToken = default) =>
        ReadWithApprovalAsync(principal, companyId,
            banking => banking.ReadReviewedDepreciationPeriodAsync(companyId, fromDate, throughDate, cutoff,
                cancellationToken), cancellationToken);

    // A historical report cutoff is not a safe predecessor for recording a new decision.
    internal Task<DepreciationReviewContext?> GetCurrentReviewAsync(ClaimsPrincipal principal, int companyId,
        int scopeId, int lineId, int expectedJournalId, CancellationToken cancellationToken = default)
    {
        if (scopeId <= 0 || lineId <= 0 || expectedJournalId <= 0)
            throw new ArgumentException("Supply a published scope, exact line and exact journal.");

        return ReadDatabaseWithApprovalAsync<DepreciationReviewContext?>(principal, companyId, async (db, services) =>
        {
            var banking = new BankingFeedService(db, services.GetRequiredService<ILogger<BankingFeedService>>());
            DepreciationReviewContext? result = null;
            await new UnitOfWork(db).ExecuteInReadSnapshotAsync(async () =>
            {
                // Reset on a transient transaction retry rather than returning a stale result.
                result = null;
                var evidence = await banking.RecheckDepreciationCandidateInTransactionAsync(companyId, scopeId, lineId,
                    cancellationToken);
                if (evidence is null || evidence.JournalEntryId != expectedJournalId)
                    return;

                var review = await CurrentReview(db, companyId, scopeId, lineId)
                    .Select(row => new DepreciationLatestReview(row.Id, row.Approved, row.RecordedAt))
                    .SingleOrDefaultAsync(cancellationToken);
                result = new DepreciationReviewContext(companyId, scopeId, evidence, review);
            }, cancellationToken);
            return result;
        }, cancellationToken);
    }

    private static IQueryable<LedgerDepreciationReview> CurrentReview(InventoryDbContext db, int companyId,
        int scopeId, int lineId)
    {
        var history = db.LedgerDepreciationReviews.AsNoTracking().Where(review =>
            review.CompanyId == companyId && review.LedgerCashScopeId == scopeId && review.JournalLineId == lineId);
        return history.Where(review => !history.Any(next => next.SupersedesReviewId == review.Id));
    }

    private Task<T> ReadWithApprovalAsync<T>(ClaimsPrincipal principal, int companyId,
        Func<BankingFeedService, Task<T>> read, CancellationToken cancellationToken) =>
        ReadDatabaseWithApprovalAsync(principal, companyId,
            (db, services) => read(new BankingFeedService(db,
                services.GetRequiredService<ILogger<BankingFeedService>>())), cancellationToken);

    private async Task<T> ReadDatabaseWithApprovalAsync<T>(ClaimsPrincipal principal, int companyId,
        Func<InventoryDbContext, IServiceProvider, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (companyId <= 0)
            throw new ArgumentOutOfRangeException(nameof(companyId));

        var (tenant, actor, stamp) = CashDecisionService.RequireBoundIdentity(
            principal, requestTenant, identityOptions.Value, "depreciation reviewer");
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = CashDecisionService.ResolveDatabase(scope.ServiceProvider, tenant, "Depreciation review");
        await RequireApprovalAsync(db, tenant, actor, stamp, companyId, cancellationToken);
        var result = await read(db, scope.ServiceProvider);
        // The evidence read uses a separate snapshot; check the live grant again before disclosure.
        await RequireApprovalAsync(db, tenant, actor, stamp, companyId, cancellationToken);
        return result;
    }

    private static async Task RequireApprovalAsync(InventoryDbContext db, string tenant, string actor,
        string stamp, int companyId, CancellationToken cancellationToken)
    {
        var grants = await CashDecisionService.ReadCurrentGrantsAsync(
            db, tenant, actor, stamp, companyId, 0, 2, ReviewerRole, cancellationToken,
            ReviewCapabilities);
        if (grants.Count != 1)
            throw new UnauthorizedAccessException("A dedicated reviewer role and explicit company approval and depreciation review grants are required.");
    }

    public async Task<long> RecordAsync(ClaimsPrincipal principal, int companyId, int scopeId, int lineId,
        int expectedJournalId, Guid requestId, long? expectedReviewId, bool approved, string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(reason);
        reason = reason.Trim();
        if (companyId <= 0 || scopeId <= 0 || lineId <= 0 || expectedJournalId <= 0 ||
            requestId == Guid.Empty || expectedReviewId is <= 0 || reason.Length is < 1 or > 500)
            throw new ArgumentException("Supply exact evidence, valid review identifiers and a reason.");

        var (tenant, actor, stamp) = CashDecisionService.RequireBoundIdentity(
            principal, requestTenant, identityOptions.Value, "depreciation reviewer");
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = CashDecisionService.ResolveDatabase(scope.ServiceProvider, tenant, "Depreciation review");
        var unit = new UnitOfWork(db);
        var banking = new BankingFeedService(db, scope.ServiceProvider.GetRequiredService<ILogger<BankingFeedService>>());
        long? result = null;

        await unit.ExecuteInTransactionAsync(async () =>
        {
            await unit.AcquireTenantOperationLockAsync(
                FormattableString.Invariant($"depreciation-review-request:{companyId}:{actor}:{requestId:N}"), cancellationToken);
            await RequireApprovalAsync(db, tenant, actor, stamp, companyId, cancellationToken);

            var replay = await FindRequestAsync();
            if (replay is not null)
            {
                if (!IsExact(replay))
                    throw new InvalidOperationException("The request ID is already bound to a different depreciation review.");
                result = replay.Id;
                return;
            }

            await unit.AcquireTenantOperationLockAsync(
                FormattableString.Invariant($"depreciation-review-line:{companyId}:{scopeId}:{lineId}"), cancellationToken);
            var evidence = await banking.RecheckDepreciationCandidateForWriteAsync(companyId, scopeId, lineId, cancellationToken);
            if (evidence is null || evidence.JournalEntryId != expectedJournalId)
                throw new InvalidOperationException("Depreciation evidence is missing or no longer eligible.");

            var current = await CurrentReview(db, companyId, scopeId, lineId)
                .Select(review => (long?)review.Id).SingleOrDefaultAsync(cancellationToken);
            if (current != expectedReviewId)
                throw new InvalidOperationException("The depreciation review changed. Refresh before retrying.");

            var review = new LedgerDepreciationReview
            {
                TenantId = tenant, CompanyId = companyId, LedgerCashScopeId = scopeId, JournalLineId = lineId,
                JournalEntryId = evidence.JournalEntryId, SupersedesReviewId = expectedReviewId, RequestId = requestId,
                ActorId = actor, Approved = approved, Reason = reason
            };
            db.LedgerDepreciationReviews.Add(review);
            await db.SaveChangesAsAsync(actor, cancellationToken);

            db.AuditLogs.Add(new AuditLog
            {
                TenantId = tenant, EntityName = nameof(LedgerDepreciationReview), Action = AuditAction,
                Username = actor, Timestamp = review.RecordedAt.UtcDateTime,
                KeyValues = JsonSerializer.Serialize(new { review.Id, companyId, scopeId, lineId, evidence.JournalEntryId }),
                NewValues = JsonSerializer.Serialize(new { expectedReviewId, requestId, approved, reason })
            });
            await db.SaveChangesAsAsync(actor, cancellationToken);
            result = review.Id;
        }, cancellationToken, async () => result is { } id &&
            await FindRequestAsync() is { } recorded && recorded.Id == id && IsExact(recorded));

        return result ?? throw new InvalidOperationException("No depreciation review was returned.");

        Task<LedgerDepreciationReview?> FindRequestAsync() => db.LedgerDepreciationReviews.AsNoTracking()
            .SingleOrDefaultAsync(review => review.CompanyId == companyId && review.ActorId == actor &&
                review.RequestId == requestId, cancellationToken);

        bool IsExact(LedgerDepreciationReview existing) =>
            existing.LedgerCashScopeId == scopeId && existing.JournalLineId == lineId &&
            existing.JournalEntryId == expectedJournalId && existing.SupersedesReviewId == expectedReviewId &&
            existing.Approved == approved && string.Equals(existing.Reason, reason, StringComparison.Ordinal);
    }
}

internal sealed record DepreciationReviewContext(int CompanyId, int ScopeId, DepreciationCandidateChoice Evidence,
    DepreciationLatestReview? Current);

internal sealed record DepreciationLatestReview(long ReviewId, bool Approved, DateTimeOffset RecordedAt);
