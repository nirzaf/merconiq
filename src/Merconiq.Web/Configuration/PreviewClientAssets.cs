using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;

namespace Merconiq.Web.Configuration;

internal static partial class PreviewClientAssets
{
    internal static void MapPreviewClientAssets(this WebApplication app)
    {
        // Compiled evaluation assets are supplied separately and never copied to wwwroot.
        if (!app.Environment.IsDevelopment()
            || app.Configuration["Preview:ItemCatalogue:PublishedAssetsDirectory"] is not { Length: > 0 } directory
            || !Path.IsPathFullyQualified(directory))
        {
            return;
        }

        var root = new DirectoryInfo(directory);
        var browser = new DirectoryInfo(Path.Combine(root.FullName, "browser"));
        if (app.Environment.WebRootPath is { } publicRoot && IsWithin(publicRoot, root.FullName))
        {
            throw new InvalidOperationException("Preview artifacts must not be under the public web root.");
        }

        if (!PlainDirectory(root) || !PlainDirectory(browser)
            || !RegularFile(root, "index.html") || !RegularFile(root, "app.css") || !RegularFile(root, "app.mjs")
            || !RegularFile(browser, "deployment.json") || !RegularFile(browser, "Merconiq.Client.wasm"))
        {
            throw new InvalidOperationException("The internal preview requires a complete local NetWasm publish directory.");
        }

        app.MapGet("/preview/items", (HttpContext context, IAuthorizationService authorization) =>
            ServeAsync(context, authorization, root, "index.html", "text/html; charset=utf-8", shell: true))
            .WithMetadata(new DisableCorsAttribute()).ExcludeFromDescription();
        app.MapGet("/preview/assets/app.css", (HttpContext context, IAuthorizationService authorization) =>
            ServeAsync(context, authorization, root, "app.css", "text/css; charset=utf-8"))
            .WithMetadata(new DisableCorsAttribute()).ExcludeFromDescription();
        app.MapGet("/preview/assets/app.mjs", (HttpContext context, IAuthorizationService authorization) =>
            ServeAsync(context, authorization, root, "app.mjs", "text/javascript; charset=utf-8"))
            .WithMetadata(new DisableCorsAttribute()).ExcludeFromDescription();
        app.MapGet("/preview/assets/browser/{file}", async (
            HttpContext context, IAuthorizationService authorization, string file) =>
        {
            var contentType = file switch
            {
                "deployment.json" or "interop.json" or "runtime-layout.json" => "application/json",
                "Merconiq.Client.wasm" => "application/wasm",
                "Merconiq.Client.wasm.type-symbols" => "application/octet-stream",
                _ when BrowserModule().IsMatch(file) => "text/javascript; charset=utf-8",
                _ => null
            };

            return contentType is null
                ? Results.NotFound()
                : await ServeAsync(context, authorization, browser, file, contentType);
        }).WithMetadata(new DisableCorsAttribute()).ExcludeFromDescription();
    }

    private static async Task<IResult> ServeAsync(
        HttpContext context, IAuthorizationService authorization, DirectoryInfo directory, string file,
        string contentType, bool shell = false)
    {
        if (await PreviewItemCatalogueEndpoints.AccessFailureAsync(context, authorization) is int failure)
        {
            return Results.Problem(statusCode: failure);
        }

        if (!PlainDirectory(directory) || !RegularFile(directory, file))
        {
            return Results.NotFound();
        }

        if (shell)
        {
            // The NetWasm loader imports its locally fetched adapter as a blob module.
            // Permit that only here; do not enable JavaScript eval or external origins.
            context.Response.Headers.ContentSecurityPolicy =
                "default-src 'none'; base-uri 'none'; object-src 'none'; frame-ancestors 'none'; " +
                "img-src 'self' data:; style-src 'self'; script-src 'self' blob: 'wasm-unsafe-eval'; connect-src 'self';";
        }

        return Results.File(Path.Combine(directory.FullName, file), contentType);
    }

    private static bool IsWithin(string parent, string path)
    {
        var relative = Path.GetRelativePath(parent, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    private static bool PlainDirectory(DirectoryInfo directory) =>
        directory.Exists && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static bool RegularFile(DirectoryInfo directory, string name)
    {
        var file = new FileInfo(Path.Combine(directory.FullName, name));
        return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    [GeneratedRegex(@"\A(?:Merconiq\.Client(?:\.raw-adapter)?|netwasm\.page|netwasm\.runtime(?:\.[a-z]+)?\.[A-Za-z0-9_-]+)\.mjs\z", RegexOptions.CultureInvariant)]
    private static partial Regex BrowserModule();
}
