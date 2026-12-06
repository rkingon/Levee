using Levee.Client;
using Levee.Web.Vite;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.Web;

[Brief("Pages a browser shows (a marketing site, the app, an admin)",
    Shape = "A Web project (<LeveeRole>Web</LeveeRole>) referencing Levee.Web: AddLeveeWeb(), AddLeveeClient(LeveeCatalog.Catalog, ...) with the browser's credentials forwarded by a DelegatingHandler, then MapLeveeWeb<App>(). Its pages are Razor components rendered on the server; what changes after the first paint is a fragment (a component marked [Fragment(\"/route\")], @inherits Fragment<TData>) loading what it shows through the LeveeClient before it renders, wired by <HxRegion>, <HxForm> and <HxButton>. An image a component shows sits beside its .razor file (Features/Tickets/empty-state.png): the build writes TicketCard.Images.EmptyState, which <Picture Image=\"@TicketCard.Images.EmptyState\" Alt=\"No tickets yet\" /> renders in AVIF and WebP at a few widths with its width and height (the web's ui/package.json lists sharp, which its Vite build encodes with); never an <img src> naming the file (LEVEE042). No handler, DbContext, HttpClient or vendor of its own.",
    Index = "a Web project: `AddLeveeWeb()`, `MapLeveeWeb<App>()`, its endpoints sending through `LeveeClient`",
    Doc = "docs/web.md#You write")]
public static class LeveeWebServiceCollectionExtensions
{
    /// <summary>
    /// A web: Razor components rendered on the server, statically; antiforgery on every request that isn't a GET, sent by
    /// htmx as a header; fragments; and Vite, run by the host in Development and checked at start everywhere else. The
    /// platform is reached through <c>AddLeveeClient</c>, as the page's caller.
    /// </summary>
    public static IServiceCollection AddLeveeWeb(this IServiceCollection services, Action<LeveeWebOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        // A web serves a browser as the Host serves its callers: its request spans are held to the same tags, before any exporter is made.
        RequestSpans.Listen();
        var options = services.AddOptions<LeveeWebOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }
        services.AddRazorComponents();
        services.AddAntiforgery(o => o.HeaderName = LeveeAntiforgery.Header);
        services.AddOptions<AntiforgeryOptions>().Configure<IHostEnvironment>((o, environment) =>
        {
            if (LeveeCookies.AspNetDefault(o.Cookie.Name))
            {
                o.Cookie.Name = LeveeCookies.Name(LeveeCookies.Antiforgery, environment.ApplicationName);
            }
        });
        services.AddHttpContextAccessor();
        services.AddScoped<Fragments>();
        services.AddSingleton<ViteManifest>();
        services.AddSingleton<ViteImages>();
        services.AddSingleton<ViteEndpoint>();
        services.AddHostedService<ManifestAtStart>();
        services.AddHostedService<ViteDevServer>();
        services.AddSingleton<ViteProxy>();
        services.AddSingleton<ViteAssetsFirst>();
        services.AddSingleton<IStartupFilter>(s => s.GetRequiredService<ViteAssetsFirst>());
        return services;
    }
}

public static class LeveeWebApplicationExtensions
{
    /// <summary>
    /// Maps the web's pages, <typeparamref name="TApp"/> its root component; antiforgery, checked on every request that
    /// isn't a GET; and each component marked [Fragment], at its route. What the pages link is served ahead of the app's
    /// whole pipeline, its routing and sign-in included: Vite's build under /dist/ (hashed, cached for good) or, in
    /// Development, Vite itself under /_vite/, its HMR websocket included. Call it after <c>UseAuthentication</c> and
    /// <c>UseAuthorization</c>.
    /// </summary>
    public static RazorComponentsEndpointConventionBuilder MapLeveeWeb<TApp>(this WebApplication app) where TApp : IComponent
    {
        ArgumentNullException.ThrowIfNull(app);
        var environment = app.Services.GetRequiredService<IWebHostEnvironment>();
        app.Services.GetRequiredService<ViteAssetsFirst>().Mapped = true;
        app.Services.GetRequiredService<ViteImages>().App = typeof(TApp).Assembly;
        app.UseAntiforgery();
        app.Use(LeveeAntiforgery.Validate);
        // Each platform call a page or fragment makes says which web, page and element it came from (product events' ui).
        var web = environment.ApplicationName;
        app.Use(async (http, next) =>
        {
            using (UiOrigin.Use(web, (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText, http.Request.Headers["HX-Trigger"], http.Request.Headers["HX-Trigger-Name"]))
            {
                try
                {
                    await next(http);
                }
                // A fragment that failed as it rendered (OrFail) is answered as an endpoint's failure would be, nothing it wrote kept.
                catch (FragmentFailedException failed) when (!http.Response.HasStarted)
                {
                    http.Response.Clear();
                    await LeveeResults.Failure(failed.Error).ExecuteAsync(http);
                }
            }
        });
        FragmentEndpoints.Map(app, typeof(TApp).Assembly);
        // A live page's browser answering who it's signed in as now; open to anyone, so one signed out can say so.
        app.MapGet(LiveCaller.RecheckPath, (string token, HttpContext http) =>
        {
            LiveCaller.Answer(token, http.User);
            return Results.NoContent();
        }).AllowAnonymous().ExcludeFromDescription();
        return app.MapRazorComponents<TApp>();
    }
}
