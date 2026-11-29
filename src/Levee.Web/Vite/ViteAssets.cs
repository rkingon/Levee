using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using Levee.Web.Vite;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.Web;

/// <summary>
/// The web's scripts and styles, in the layout's <c>&lt;head&gt;</c>: Vite's dev server in Development, the build's hashed
/// files from its manifest everywhere else. Stylesheets are linked, never injected by a script, so the first paint is styled;
/// an element's module isn't preloaded, since a page loads it only when it shows the tag. It also carries the page's
/// antiforgery token, which htmx sends on every request that isn't a GET.
/// </summary>
[Brief("Script a page runs in the browser (a picker, a relative time, a menu)",
    Shape = "A light-DOM element around markup the server rendered: ui/src/elements/x-name.ts default-exporting class XName extends LeveeElement, its work in connected(signal) through this.on, this.every and this.later, so it ends with the connection. The loader defines it the first time a page shows <x-name>. It renders no HTML and fetches nothing (htmx does); what the client changes and a morph must keep, it names in data-client-owned.",
    Index = "`ui/src/elements/x-name.ts`: `export default class XName extends LeveeElement`",
    Doc = "docs/web.md#Scripts as elements")]
public sealed class ViteAssets : IComponent
{
    private RenderHandle _handle;

    [Inject] private IWebHostEnvironment Environment { get; set; } = null!;

    [Inject] private IServiceProvider Services { get; set; } = null!;

    [Inject] private AntiforgeryStateProvider Antiforgery { get; set; } = null!;

    public void Attach(RenderHandle renderHandle) => _handle = renderHandle;

    public Task SetParametersAsync(ParameterView parameters)
    {
        parameters.SetParameterProperties(this);
        _handle.Render(Render);
        return Task.CompletedTask;
    }

    private void Render(RenderTreeBuilder html) => html.AddMarkupContent(0, Markup());

    private string Markup()
    {
        var head = new StringBuilder();
        head.Append(CultureInfo.InvariantCulture, $"<meta name=\"levee-antiforgery\" content=\"{Encoded(Antiforgery.GetAntiforgeryToken()?.Value ?? "")}\" data-header=\"{LeveeAntiforgery.Header}\" />");
        if (Environment.IsDevelopment())
        {
            Link(head, "stylesheet", ViteLayout.DevBase + ViteLayout.Styles);
            Script(head, ViteLayout.DevBase + "@vite/client");
            Script(head, ViteLayout.DevBase + ViteLayout.Script);
            return head.ToString();
        }
        var manifest = Services.GetRequiredService<ViteManifest>();
        var script = manifest.Entry(ViteLayout.Script);
        Link(head, "stylesheet", manifest.Entry(ViteLayout.Styles).File);
        foreach (var href in script.Styles)
        {
            Link(head, "stylesheet", href);
        }
        foreach (var href in script.Preloads)
        {
            Link(head, "modulepreload", href);
        }
        Script(head, script.File);
        return head.ToString();
    }

    private static void Link(StringBuilder head, string rel, string href) =>
        head.Append(CultureInfo.InvariantCulture, $"<link rel=\"{rel}\" href=\"{Encoded(href)}\" />");

    private static void Script(StringBuilder head, string src) =>
        head.Append(CultureInfo.InvariantCulture, $"<script type=\"module\" src=\"{Encoded(src)}\"></script>");

    private static string Encoded(string value) => HtmlEncoder.Default.Encode(value);
}

/// <summary>
/// The brand's roles as CSS variables, in the layout's <c>&lt;head&gt;</c> before <see cref="ViteAssets"/>, so the first paint
/// already has every role.
/// </summary>
public sealed class ThemeVariables : IComponent
{
    private RenderHandle _handle;

    [Parameter, EditorRequired] public LeveeTheme Theme { get; set; } = null!;

    public void Attach(RenderHandle renderHandle) => _handle = renderHandle;

    public Task SetParametersAsync(ParameterView parameters)
    {
        parameters.SetParameterProperties(this);
        ArgumentNullException.ThrowIfNull(Theme);
        _handle.Render(html =>
        {
            html.OpenElement(0, "style");
            html.AddMarkupContent(1, Theme.Css);
            html.CloseElement();
        });
        return Task.CompletedTask;
    }
}
