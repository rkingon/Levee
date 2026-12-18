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
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Levee.Web;

[Brief("Pages a browser shows (a marketing site, the app, an admin)",
    Shape = "A Web project (<LeveeRole>Web</LeveeRole>): AddLeveeWeb(), its paths plain ones of the web's that o.Paths moves, AddLeveeClient(LeveeWebCatalog.Catalog, ...) forwarding the browser's credentials, MapLeveeWeb<App>(); <Picture>, never <img src> (LEVEE042). No handler, DbContext, HttpClient or vendor of its own.",
    Index = "a Web project: `AddLeveeWeb()`, `MapLeveeWeb<App>()`, sending through `LeveeClient`",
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
                o.Cookie.Name = LeveeCookies.Name(LeveeCookies.Antiforgery, environment);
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
        RouteClashes.Register(services);
        return services;
    }
}

public static class LeveeWebApplicationExtensions
{
    /// <summary>
    /// Maps the web's pages, <typeparamref name="TApp"/> its root component; antiforgery, checked on every request that
    /// isn't a GET; and each component marked [Fragment], at its route. What the pages link is served before any sign-in or
    /// middleware of the app's: Vite's build under <see cref="LeveeWebPaths.Assets"/> (hashed, cached for good), beneath the
    /// web's mount, as routing finds it; in Development, Vite itself under <see cref="LeveeWebPaths.DevelopmentAssets"/>, its HMR
    /// websocket included, ahead of the whole pipeline. Call it after
    /// <c>UseAuthentication</c> and <c>UseAuthorization</c>. A live page's browser answers at <see cref="LeveeWebPaths.LiveRecheck"/>.
    /// </summary>
    public static RazorComponentsEndpointConventionBuilder MapLeveeWeb<TApp>(this WebApplication app) where TApp : IComponent
    {
        ArgumentNullException.ThrowIfNull(app);
        app.Services.GetRequiredService<ViteAssetsFirst>().Mapped = true;
        LeveeWebPaths.Require(app.Services, nameof(MapLeveeWeb), nameof(LeveeWebPaths.LiveRecheck), nameof(LeveeWebPaths.Assets), nameof(LeveeWebPaths.DevelopmentAssets));
        var environment = app.Services.GetRequiredService<IWebHostEnvironment>();
        app.Services.GetRequiredService<ViteImages>().App = typeof(TApp).Assembly;
        app.UseAntiforgery();
        app.Use(LeveeAntiforgery.Validate);
        // Each platform call a page or fragment makes says which web, page and element it came from (product events' ui).
        var web = environment.ApplicationName;
        app.Use(async (http, next) =>
        {
            using (UiOrigin.Use(web, (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText, http.Request.Headers["HX-Trigger"], http.Request.Headers["HX-Trigger-Name"]))
            using (SentAsNoOne.Use(() => !http.User.SignedIn()))
            {
                try
                {
                    await next(http);
                }
                // A fragment that failed as it rendered (OrFail) is answered as an endpoint's failure would be, never stored: nothing
                // it wrote kept but its cookies, as an endpoint's failure keeps them, since one set before the render failed (a
                // guest's reservation, a session's renewal) is what the browser's next request goes on with.
                catch (FragmentFailedException failed) when (!http.Response.HasStarted)
                {
                    var cookies = KeptCookies(http);
                    http.Response.Clear();
                    http.Response.Headers.SetCookie = cookies;
                    http.Response.Headers.CacheControl = "no-cache,no-store";
                    await LeveeResults.Failure(failed.Error).ExecuteAsync(http);
                }
            }
        });
        if (!environment.IsDevelopment())
        {
            // The build, beneath whatever mount the app takes off itself (a proxy's X-Forwarded-Prefix, its own UsePathBase),
            // which only the pipeline knows: answered at once as routing finds it, ahead of any route of the app's beneath it
            // (its order first), so no sign-in, authorization or middleware of the app's after routing reads it as a page.
            var build = ((IEndpointRouteBuilder)app).CreateApplicationBuilder();
            ViteAssetsFirst.Build(build, environment);
            var served = build.Build();
            var under = LeveeWebPaths.Of(app.Services).Assets;
            app.Map(under + "/{**file}", http =>
            {
                http.Request.Path.StartsWithSegments(under, out var rest);
                http.Request.PathBase = http.Request.PathBase.Add(under);
                http.Request.Path = rest;
                // Static files serves nothing to a request an endpoint answers, as this one is.
                http.SetEndpoint(null);
                return served(http);
            }).WithOrder(int.MinValue).ShortCircuit().ExcludeFromDescription().WithMetadata(LeveeWebPaths.Route(nameof(LeveeWebPaths.Assets)));
        }
        FragmentEndpoints.Map(app, typeof(TApp).Assembly);
        // A live page's browser answering who it's signed in as now; open to anyone, so one signed out can say so.
        app.MapGet(LeveeWebPaths.Of(app.Services).LiveRecheck, (string token, HttpContext http) =>
        {
            LiveCaller.Answer(token, http.User);
            return Results.NoContent();
        }).AllowAnonymous().ExcludeFromDescription().WithMetadata(LeveeWebPaths.Route(nameof(LeveeWebPaths.LiveRecheck)));
        LeveeWebPaths.CheckedOnceStarted(app, nameof(MapLeveeWeb), registered: true, "builder.Services.AddLeveeWeb()", LeveeWebPaths.AssetsAnswered);
        return app.MapRazorComponents<TApp>();
    }

    /// <summary>
    /// The cookies a failed render's response set, but an antiforgery cookie minted for the form it was preparing: sent, it would
    /// replace the browser's own (a request from another site never carries its Strict one), and every form open elsewhere with it.
    /// </summary>
    private static StringValues KeptCookies(HttpContext http)
    {
        var antiforgery = http.RequestServices.GetService<IOptions<AntiforgeryOptions>>()?.Value.Cookie.Name;
        return new([.. http.Response.Headers.SetCookie.Where(c => c is not null
            && !(antiforgery is not null && SetCookieHeaderValue.TryParse(c, out var set) && set.Name.Value == antiforgery))]);
    }
}
