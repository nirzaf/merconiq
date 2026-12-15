using System.Globalization;
using Asp.Versioning;
using Merconiq.Core.Models;
using Merconiq.Infrastructure.Services;
using Merconiq.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace Merconiq.Web.Controllers.Api.V1;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/companies/{companyId:int}/depreciation-review/scopes/{scopeId:int}/preview")]
[Produces("application/json")]
[Authorize(Policy = "Api")]
[EnableRateLimiting("Api")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DepreciationReviewPreviewController(IDepreciationReviewReader reader) : ControllerBase
{
    /// <summary>Shows a partial bridge using effective decisions at an explicit cutoff. Performs no writes.</summary>
    [HttpGet]
    public async Task<IActionResult> Get(int companyId, int scopeId,
        [FromQuery, BindRequired] DateOnly fromDate, [FromQuery, BindRequired] DateOnly throughDate,
        [FromQuery, BindRequired] string cutoff, [FromQuery] int[] lineIds,
        CancellationToken cancellationToken)
    {
        string[] utcFormats = ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"];
        if (companyId <= 0 || scopeId <= 0 || fromDate == default || fromDate > throughDate ||
            !DateTimeOffset.TryParseExact(cutoff, utcFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var asOf) || asOf == default ||
            lineIds.Length is < 1 or > 50 || lineIds.Any(id => id <= 0) ||
            lineIds.Distinct().Count() != lineIds.Length)
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "Supply ordered dates, a UTC cutoff ending in Z, and 1 to 50 distinct positive line IDs.");

        try
        {
            var preview = await reader.PreviewScopedAsync(User, companyId, scopeId, fromDate,
                throughDate, asOf, lineIds, cancellationToken);
            return Ok(ApiResponse<RecordedDepreciationBridgePreview>.CreateSuccess(preview));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException)
        {
            return EvidenceUnavailable();
        }
        catch (ReviewedCashScopeUnavailableException)
        {
            return EvidenceUnavailable();
        }
    }

    private ObjectResult EvidenceUnavailable() => Problem(statusCode: StatusCodes.Status409Conflict,
        title: "The published scope or selected depreciation evidence is no longer available.",
        type: "/problems/depreciation-review-evidence-unavailable");
}
