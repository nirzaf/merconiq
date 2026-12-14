using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Merconiq.Client;

public sealed record CatalogueItem(int Id, string ItemCode, string Description);
public sealed record CatalogueResult(CatalogueItem[] Items, int TotalCount, int Page, int PageSize);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(CatalogueResult))]
public sealed partial class CatalogueJson : JsonSerializerContext { }

public sealed class CatalogueApi(HttpClient http)
{
    public async Task<CatalogueResult> GetPageAsync(int page, CancellationToken ct)
    {
        using var response = await http.GetAsync("preview/api/items?page=" + page + "&pageSize=25", ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("Sign in again to view items.");
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException("You do not have permission to view items.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Items could not be loaded. Try again.");
        try
        {
            var json = await response.Content.ReadAsStringAsync(ct);
            return JsonSerializer.Deserialize(json, CatalogueJson.Default.CatalogueResult)
                ?? throw new InvalidOperationException("The catalogue returned no page.");
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The catalogue returned an unreadable page.");
        }
    }
}
