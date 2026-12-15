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

/// <summary>Internal write boundary; does not provision approvers or expose a route.</summary>
internal sealed class DepreciationReviewService(
    IServiceScopeFactory scopeFactory, ITenantContext requestTenant, IOptions<IdentityOptions> identityOptions)
{
    internal const string ReviewerRole = "DepreciationReviewApprover";
    internal const string AuditAction = "RecordedDepreciationReview";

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
            var grants = await CashDecisionService.ReadCurrentGrantsAsync(
                db, tenant, actor, stamp, companyId, 0, 2, ReviewerRole, cancellationToken);
            if (grants.Count != 1)
                throw new UnauthorizedAccessException("A dedicated depreciation reviewer role and active company approval grant are required.");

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

            var history = db.LedgerDepreciationReviews.AsNoTracking().Where(review =>
                review.CompanyId == companyId && review.LedgerCashScopeId == scopeId && review.JournalLineId == lineId);
            var current = await history.Where(review => !history.Any(next => next.SupersedesReviewId == review.Id))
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
