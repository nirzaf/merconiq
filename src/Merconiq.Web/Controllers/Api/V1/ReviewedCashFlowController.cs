using System.Globalization;
using Asp.Versioning;
using Merconiq.Core.Entities;
using Merconiq.Core.Models;
using Merconiq.Core.Services;
using Merconiq.Infrastructure.Services;
using Merconiq.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace Merconiq.Web.Controllers.Api.V1;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/companies/{companyId:int}/statements/reviewed-cash-flow")]
[Produces("application/json")]
[Authorize(Policy = "Api")]
[Authorize(Policy = CapabilityPolicies.View)]
[EnableRateLimiting("Api")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReviewedCashFlowController(
    BankingFeedService banking, ICurrentUserAuthorization authorization) : ControllerBase
{
    /// <summary>Classified gross cash movement and unclassified amounts for a sealed scope.</summary>
    [HttpGet]
    public async Task<IActionResult> Get(
        int companyId, [FromQuery, BindRequired] DateOnly fromDate, [FromQuery, BindRequired] DateOnly toDate,
        [FromQuery, BindRequired] string reviewCutoff, CancellationToken cancellationToken = default)
    {
        if (!await authorization.CanAccessCompanyAsync(User, companyId, CompanyCapability.View))
            return Forbid();

        if (fromDate == default || fromDate > toDate ||
            string.IsNullOrWhiteSpace(reviewCutoff) || !HasExplicitOffset(reviewCutoff) ||
            !DateTimeOffset.TryParseExact(reviewCutoff, ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var cutoff) || cutoff == default)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid reporting period or review cutoff.");

        try
        {
            var snapshot = await banking.ReadReviewedLedgerCashAsync(companyId, fromDate, toDate,
                cutoff, cancellationToken);
            var result = snapshot.Classifications;
            var reconciliation = result.Reconciliation;
            return Ok(ApiResponse<ReviewedCashFlowResponse>.CreateSuccess(new(
                companyId, fromDate, toDate, snapshot.ScopeRevisionId, snapshot.ReviewCutoff,
                reconciliation.OpeningBalance, reconciliation.ClosingBalance, reconciliation.NetMovement,
                result.Operating, result.Investing, result.Financing, result.Unclassified,
                result.InternalTransfers, result.IsFullyClassified)));
        }
        catch (ReviewedCashScopeUnavailableException)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict,
                title: "No single published cash scope covers this period.",
                detail: "Choose dates covered by one published cash scope.",
                type: "/problems/reviewed-cash-scope-unavailable");
        }
    }
    private static bool HasExplicitOffset(string cutoff) =>
        cutoff.EndsWith('Z') || (cutoff.Length >= 6 && (cutoff[^6] is '+' or '-') && cutoff[^3] == ':');
}

public sealed record ReviewedCashFlowResponse(
    int CompanyId, DateOnly FromDate, DateOnly ToDate, int ScopeRevisionId, DateTimeOffset ReviewCutoff,
    decimal OpeningBalance, decimal ClosingBalance, decimal NetMovement,
    LedgerCashGross Operating, LedgerCashGross Investing, LedgerCashGross Financing, LedgerCashGross Unclassified,
    LedgerCashGross ExcludedInternalTransfers, bool IsFullyClassified);
