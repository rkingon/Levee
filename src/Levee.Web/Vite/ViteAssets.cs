using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using Levee.Web.Vite;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.Web;

/// <summary>
/// The web's scripts and styles, in the layout's <c>&lt;head&gt;</c>: Vite's dev server in Development, the build's hashed
/// files from its manifest everywhere else. Stylesheets are linked, never injected by a script, so the first paint is styled;
/// an element's module isn't preloaded, since a page loads it only when it shows the tag. It also carries the page's
/// antiforgery token, which htmx sends on every request that isn't a GET, and the browser's speculation rules, which fetch
/// the page a link goes to before it's followed (<see cref="LeveeWebOptions.Prefetch"/>).
/// </summary>
[Brief("Script a page runs in the browser (a picker, a relative time, a menu)",
    Shape = "ui/src/elements/x-name.ts default-exporting class XName extends LeveeElement: light DOM around server-rendered markup, working in connected(signal) through this.on, this.every and this.later. Renders no HTML, fetches nothing; what a morph must keep: static override readonly owns = 'children'.",
    Index = "`ui/src/elements/x-name.ts`: `export default class XName extends LeveeElement`",
    Doc = "docs/web.md#Scripts as elements")]
public sealed class ViteAssets : IComponent
{
    private RenderHandle _handle;

    [Inject] private IWebHostEnvironment Environment { get; set; } = null!;

    [Inject] private IServiceProvider Services { get; set; } = null!;

    [Inject] private AntiforgeryStateProvider Antiforgery { get; set; } = null!;

    [Inject] private IOptions<LeveeWebOptions> Options { get; set; } = null!;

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
        ViewTransitions(head, Options.Value);
        // Its base, the web's own path, bounds the forms a rotated token is written into: never a sibling app's on the same origin.
        head.Append(CultureInfo.InvariantCulture, $"<meta name=\"levee-antiforgery\" content=\"{Encoded(Antiforgery.GetAntiforgeryToken()?.Value ?? "")}\" data-header=\"{LeveeAntiforgery.Header}\" data-base=\"{Encoded(Mounted("/"))}\" />");
        // On the app's own sign-in page or a step beneath it, named for a live region told to sign in again: it's there already.
        if (LeveeSignIn.SignInAgainOf(Services) is { } again && Services.GetService<IHttpContextAccessor>()?.HttpContext?.Request is { } request
            && SessionGuard.AtSignInAgain(request, Options.Value.Paths))
        {
            head.Append(CultureInfo.InvariantCulture, $"<meta name=\"levee-sign-in-again\" content=\"{Encoded(Mounted(again))}\" data-base=\"{Encoded(Mounted("/"))}\" />");
        }
        var paths = Options.Value.Paths;
        if (Environment.IsDevelopment())
        {
            Link(head, "stylesheet", Mounted($"{paths.DevelopmentAssets}/{ViteLayout.Styles}"));
            Prefetching(head, Options.Value);
            Script(head, Mounted($"{paths.DevelopmentAssets}/@vite/client"));
            Script(head, Mounted($"{paths.DevelopmentAssets}/{ViteLayout.Script}"));
            return head.ToString();
        }
        var manifest = Services.GetRequiredService<ViteManifest>();
        var script = manifest.Entry(ViteLayout.Script);
        string Built(string file) => Mounted($"{paths.Assets}/{file}");
        Link(head, "stylesheet", Built(manifest.Entry(ViteLayout.Styles).File));
        foreach (var href in script.Styles)
        {
            Link(head, "stylesheet", Built(href));
        }
        Prefetching(head, Options.Value);
        foreach (var href in script.Preloads)
        {
            Link(head, "modulepreload", Built(href));
        }
        Script(head, Built(script.File));
        return head.ToString();
    }

    /// <summary>
    /// A navigation between pages cross-fades: the page a navigation arrives at has to have opted in by its first render, or
    /// Chromium skips the transition the page it left started, so the opt-in is inline and first, never in a stylesheet that
    /// may not have loaded. Not for a reader who asked for less motion. A web that turned them off says so to the runtime,
    /// which then starts none for a swap.
    /// </summary>
    private static void ViewTransitions(StringBuilder head, LeveeWebOptions options) =>
        head.Append(options.ViewTransitions
            ? "<style>@media (prefers-reduced-motion:no-preference){@view-transition{navigation:auto}}</style>"
            : "<meta name=\"levee-view-transitions\" content=\"off\" />");

    /// <summary>The links a page prefetches, as speculation rules.</summary>
    private static void Prefetching(StringBuilder head, LeveeWebOptions options)
    {
        if (options.Prefetch != Prefetch.None)
        {
            head.Append(CultureInfo.InvariantCulture, $"<script type=\"speculationrules\">{SpeculationRules(options.Prefetch)}</script>");
        }
    }

    /// <summary>
    /// Same-origin links, but those marked <c>data-no-prefetch</c> (or inside one: a sign-out, a link that writes), and those
    /// htmx handles: one it sends another verb with, and one it boosts, whose fetch a prefetched navigation can't serve.
    /// </summary>
    private const string NotPrefetched =
        "[data-no-prefetch], [data-no-prefetch] *, [hx-post], [hx-put], [hx-patch], [hx-delete], a[hx-boost=true], [hx-boost=true] a";

    private static string SpeculationRules(Prefetch prefetch) =>
        $$$"""{"prefetch":[{"source":"document","where":{"and":[{"href_matches":"/*"},{"not":{"selector_matches":"{{{NotPrefetched}}}"}}]},"eagerness":"{{{Eagerness(prefetch)}}}"}]}""";

    private static string Eagerness(Prefetch prefetch) => prefetch switch
    {
        Prefetch.Conservative => "conservative",
        Prefetch.Eager => "eager",
        _ => "moderate",
    };

    private static void Link(StringBuilder head, string rel, string href) =>
        head.Append(CultureInfo.InvariantCulture, $"<link rel=\"{rel}\" href=\"{Encoded(href)}\" />");

    private static void Script(StringBuilder head, string src) =>
        head.Append(CultureInfo.InvariantCulture, $"<script type=\"module\" src=\"{Encoded(src)}\"></script>");

    private string Mounted(string path) => Hx.Mounted(null, Services, path);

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
