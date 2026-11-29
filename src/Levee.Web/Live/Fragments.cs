using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;

namespace Levee.Web;

/// <summary>
/// A component rendered to HTML outside an endpoint's own response: what a live page streams as it's made. A component
/// rendered here reads no cascading <c>HttpContext</c> and no <c>NavigationManager</c>; a form in it posts with htmx, whose
/// header carries the page's antiforgery token.
/// </summary>
public sealed class Fragments(IServiceProvider services, ILoggerFactory logs)
{
    /// <summary><typeparamref name="TComponent"/> as HTML, <paramref name="parameters"/> an anonymous object or a dictionary of its parameters.</summary>
    public async Task<string> RenderAsync<TComponent>(object? parameters = null) where TComponent : IComponent
    {
        // One renderer per render: an HtmlRenderer keeps each root it rendered until it's disposed, which a long stream would pile up.
        await using var renderer = new HtmlRenderer(services, logs);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(Parameters.From(parameters).ToDictionary()))).ToHtmlString());
    }
}
