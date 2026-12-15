using System.Security.Claims;
using Merconiq.Infrastructure.Services;

namespace Merconiq.Web.Security;

/// <summary>Read-only boundary for authorized depreciation evidence discovery.</summary>
public interface IDepreciationReviewReader
{
    Task<int?> FindPublishedScopeAsync(ClaimsPrincipal principal, int companyId,
        DateOnly fromDate, DateOnly throughDate, CancellationToken cancellationToken = default);

    Task<RecordedDepreciationBridgePreview> PreviewScopedAsync(ClaimsPrincipal principal, int companyId,
        int scopeId, DateOnly fromDate, DateOnly throughDate, DateTimeOffset cutoff,
        IReadOnlyCollection<int> selectedLineIds, CancellationToken cancellationToken = default);

    Task<DepreciationCandidatePage?> ListCandidatesAsync(ClaimsPrincipal principal, int companyId,
        int scopeId, DateOnly fromDate, DateOnly throughDate, int afterLineId = 0,
        int pageSize = 25, CancellationToken cancellationToken = default);
}
