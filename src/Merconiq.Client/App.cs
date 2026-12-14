using Merconiq.Client.Pages;
using NetWasm.UI;
using NetWasm.UI.Routing;
using static NetWasm.UI.Html;

namespace Merconiq.Client;

public sealed class App : Component
{
    protected override Node Build() => Main(
        Routes(() => H1("Page not found"),
            Route("/preview/items", () => new CataloguePage().Render())));
}
