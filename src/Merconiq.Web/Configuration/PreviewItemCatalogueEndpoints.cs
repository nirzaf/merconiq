using System.Globalization;
using MediatR;
using Merconiq.Core.Features.Items.Queries;
using Merconiq.Web.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Identity;

namespace Merconiq.Web.Configuration;

internal static class PreviewItemCatalogueEndpoints
{
    internal const string EnabledSetting = "Preview:ItemCatalogue:Enabled";
    private const int MaxPage = 10_000;
    private const int MaxPageSize = 100;

    internal static void MapPreviewItemCatalogue(this WebApplication app)
    {
        if (!(app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
            || !app.Configuration.GetValue<bool>(EnabledSetting))
        {
            return;
        }

        app.MapGet("/preview/api/items", ReadItemsAsync)
            .WithMetadata(new DisableCorsAttribute()).ExcludeFromDescription();
        app.MapPreviewClientAssets();
    }

    private static async Task<IResult> ReadItemsAsync(
        HttpContext context,
        IAuthorizationService authorization,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (await AccessFailureAsync(context, authorization) is int failure)
        {
            return Results.Problem(statusCode: failure);
        }

        if (!TryReadPageValue(context.Request.Query, "page", 1, MaxPage, out var page)
            || !TryReadPageValue(context.Request.Query, "pageSize", 25, MaxPageSize, out var pageSize))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid pagination.",
                detail: $"page must be between 1 and {MaxPage}; pageSize must be between 1 and {MaxPageSize}.");
        }

        var result = await sender.Send(new GetItemsPagedQuery(page, pageSize), cancellationToken);
        var items = result.Items.Select(item => new ItemDisplay(item.Id, item.ItemCode, item.Description)).ToArray();
        return Results.Ok(new ItemPage(items, result.TotalCount, page, pageSize));
    }

    internal static async Task<int?> AccessFailureAsync(HttpContext context, IAuthorizationService authorization)
    {
        context.Response.Headers.CacheControl = "no-store";
        // Use only the actual Identity application ticket. A JWT or ambient principal
        // must never satisfy this preview's authentication boundary.
        var cookie = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (!cookie.Succeeded || cookie.Principal is null)
        {
            return StatusCodes.Status401Unauthorized;
        }

        var view = await authorization.AuthorizeAsync(cookie.Principal, resource: null, CapabilityPolicies.View);
        return view.Succeeded ? null : StatusCodes.Status403Forbidden;
    }

    private static bool TryReadPageValue(IQueryCollection query, string key, int defaultValue, int maxValue, out int value)
    {
        value = defaultValue;
        return !query.TryGetValue(key, out var values)
            || (values.Count == 1
                && int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out value)
                && value >= 1 && value <= maxValue);
    }

    private sealed record ItemDisplay(int Id, string ItemCode, string Description);
    private sealed record ItemPage(ItemDisplay[] Items, int TotalCount, int Page, int PageSize);
}
