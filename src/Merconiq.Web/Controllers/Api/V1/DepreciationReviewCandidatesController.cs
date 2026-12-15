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
[Route("api/v{version:apiVersion}/companies/{companyId:int}/depreciation-review/scopes/{scopeId:int}/candidates")]
[Produces("application/json")]
[Authorize(Policy = "Api")]
[EnableRateLimiting("Api")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DepreciationReviewCandidatesController(IDepreciationReviewReader reader) : ControllerBase
{
    /// <summary>Lists eligible depreciation evidence only; does not approve or record a review.</summary>
    [HttpGet]
    public async Task<IActionResult> Get(int companyId, int scopeId,
        [FromQuery, BindRequired] DateOnly fromDate, [FromQuery, BindRequired] DateOnly throughDate,
        [FromQuery] int afterLineId = 0, [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (companyId <= 0 || scopeId <= 0 || fromDate == default || fromDate > throughDate ||
            afterLineId < 0 || pageSize is < 1 or > 50)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid scope, dates, or page.");

        try
        {
            var page = await reader.ListCandidatesAsync(User, companyId, scopeId, fromDate, throughDate,
                afterLineId, pageSize, cancellationToken);
            return page is null
                ? Problem(statusCode: StatusCodes.Status404NotFound,
                    title: "No published scope covers the requested company and dates.",
                    type: "/problems/depreciation-review-scope-unavailable")
                : Ok(ApiResponse<DepreciationCandidatePage>.CreateSuccess(page));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }
}
