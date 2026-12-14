using System;
using System.Net.Http;
using System.Runtime.InteropServices.JavaScript;
using NetWasm.UI;
using NetWasm.UI.Browser;

namespace Merconiq.Client;

public static partial class Program
{
    /// <summary>Called from wwwroot/app.mjs once the module is loaded.</summary>
    [JSExport("start")]
    public static void Start(string origin) => BrowserApp.Start(new App(), new Services()
        .Add(new HttpClient { BaseAddress = new Uri(origin + "/") })
        .AddLazy<CatalogueApi>(), "#app");
}
