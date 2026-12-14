using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Merconiq.Core.Entities;
using Merconiq.Infrastructure.Data;
using Merconiq.Web.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Merconiq.Tests.Integration;

public sealed class PreviewItemCatalogueApiTests : IDisposable
{
    private const string Route = "/preview/api/items";
    private readonly CookieAuthenticationWebApplicationFactory _factory = new() { EnablePreviewItemCatalogue = true };

    [Fact]
    public async Task Default_off_does_not_register_the_endpoint()
    {
        using var factory = new CookieAuthenticationWebApplicationFactory();
        using var client = factory.CreateUnauthenticatedClient();
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Anonymous_and_valid_jwt_only_requests_get_401_without_redirect()
    {
        using var anonymous = _factory.CreateUnauthenticatedClient();
        using var jwt = _factory.CreateAuthenticatedClient();
        jwt.DefaultRequestHeaders.Remove("X-Test-Auth");
        jwt.DefaultRequestHeaders.Remove("X-Test-Role");
        using var api = await jwt.GetAsync("/api/v1/items");
        Assert.Equal(HttpStatusCode.OK, api.StatusCode);

        foreach (var client in new[] { anonymous, jwt })
        {
            using var response = await client.GetAsync(Route);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Null(response.Headers.Location);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }
    }

    [Fact]
    public async Task Valid_cookie_without_a_live_view_grant_gets_403_without_redirect()
    {
        var user = await CreateViewerAsync(false);
        using var client = await _factory.CreateCookieClientAsync(user);
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Catalogue_returns_only_display_fields_and_is_tenant_scoped_with_no_store()
    {
        var user = await CreateViewerAsync(true);
        var tenantItem = await SeedItemAsync("test-tenant", "VISIBLE-1");
        await SeedItemAsync("test-tenant", "VISIBLE-2");
        await SeedItemAsync("tenant-b", "FOREIGN-ITEM");
        using var client = await _factory.CreateCookieClientAsync(user);
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "items", "page", "pageSize", "totalCount" },
            payload.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(1, payload.GetProperty("page").GetInt32());
        Assert.Equal(25, payload.GetProperty("pageSize").GetInt32());
        Assert.Equal(2, payload.GetProperty("totalCount").GetInt32());
        var items = payload.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { "VISIBLE-1", "VISIBLE-2" }, items.Select(item => item.GetProperty("itemCode").GetString()));
        Assert.Equal(new[] { "description", "id", "itemCode" },
            items[0].EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal("Catalogue test item", items[0].GetProperty("description").GetString());
        Assert.Equal(tenantItem.Id, items[0].GetProperty("id").GetInt32());

        using var second = await client.GetAsync(Route + "?page=2&pageSize=1");
        var secondPayload = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, secondPayload.GetProperty("totalCount").GetInt32());
        Assert.Equal("VISIBLE-2", secondPayload.GetProperty("items")[0].GetProperty("itemCode").GetString());
    }

    [Fact]
    public async Task Cookie_claim_cannot_select_a_different_tenant()
    {
        var user = await CreateViewerAsync(true);
        using var client = await _factory.CreateCookieClientAsync(user, "tenant-b");
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?page=10001")]
    [InlineData("?page=2147483647")]
    [InlineData("?pageSize=101")]
    [InlineData("?page=x")]
    [InlineData("?page=1&page=2")]
    public async Task Rejects_invalid_or_ambiguous_pagination(string query)
    {
        var user = await CreateViewerAsync(true);
        using var client = await _factory.CreateCookieClientAsync(user);
        using var response = await client.GetAsync(Route + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Post_to_preview_cannot_mutate_items()
    {
        var user = await CreateViewerAsync(true);
        using var client = await _factory.CreateCookieClientAsync(user);
        using var response = await client.PostAsJsonAsync(Route, new { itemCode = "CANNOT-POST" });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        Assert.False(await db.Items.AnyAsync(item => item.ItemCode == "CANNOT-POST"));
    }

    private async Task<ApplicationUser> CreateViewerAsync(bool grant)
    {
        using var scope = _factory.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var user = new ApplicationUser
        {
            UserName = $"preview-{Guid.NewGuid():N}@example.test",
            TenantId = "test-tenant",
        };
        Assert.True((await manager.CreateAsync(user)).Succeeded);
        Assert.True((await roles.CreateAsync(new IdentityRole("Viewer"))).Succeeded);
        Assert.True((await manager.AddToRoleAsync(user, "Viewer")).Succeeded);
        if (grant)
        {
            var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            var company = new Company { Code = "PREVIEW", LegalName = "Catalogue preview fixture" };
            db.Companies.Add(company);
            await db.SaveChangesAsync();
            db.CompanyMemberships.Add(new CompanyMembership
            {
                CompanyId = company.Id, UserId = user.Id, IsActive = true, Capabilities = CompanyCapability.View,
            });
            await db.SaveChangesAsync();
        }
        return user;
    }

    private async Task<Item> SeedItemAsync(string tenantId, string itemCode)
    {
        using var scope = _factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<InventoryDbContext>>();
        var tenant = new TenantContext();
        tenant.SetTenant(tenantId);
        await using var db = new InventoryDbContext(options, tenant);
        var item = new Item { ItemCode = itemCode, Description = "Catalogue test item", Rate = 123m };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        return item;
    }

    public void Dispose() => _factory.Dispose();
}
