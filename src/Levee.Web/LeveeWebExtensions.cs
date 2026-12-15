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
    /// Development, Vite itself under /_vite/, its HMR websocket included. Under a mount still in the path (the app's
    /// <c>UsePathBase</c>), the build answers as routing finds it, short of everything after. Call it after
    /// <c>UseAuthentication</c> and <c>UseAuthorization</c>. A live page's browser answers at <see cref="LeveeWebPaths.LiveRecheck"/>.
    /// </summary>
    public static RazorComponentsEndpointConventionBuilder MapLeveeWeb<TApp>(this WebApplication app) where TApp : IComponent
    {
        ArgumentNullException.ThrowIfNull(app);
        LeveeWebPaths.Require(app.Services, nameof(MapLeveeWeb), nameof(LeveeWebPaths.LiveRecheck));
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
            using (SentAsNoOne.Use(() => !http.User.SignedIn()))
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
        if (!environment.IsDevelopment())
        {
            // A mount left in the path (a proxy that keeps it, the app's own UsePathBase) is taken off only inside the
            // pipeline, past the branch ahead of it: the build answers here too, beneath whatever the request's path base is,
            // at once as routing finds it, so no sign-in, authorization or middleware of the app's reads it as a page.
            var build = ((IEndpointRouteBuilder)app).CreateApplicationBuilder();
            ViteAssetsFirst.Build(build, environment);
            var served = build.Build();
            var under = ViteLayout.BuildBase.TrimEnd('/');
            app.MapMethods(under + "/{**file}", [HttpMethods.Get, HttpMethods.Head], http =>
            {
                http.Request.Path.StartsWithSegments(under, out var rest);
                http.Request.PathBase = http.Request.PathBase.Add(under);
                http.Request.Path = rest;
                // Static files serves nothing to a request an endpoint answers, as this one is.
                http.SetEndpoint(null);
                return served(http);
            }).ShortCircuit().ExcludeFromDescription();
        }
        FragmentEndpoints.Map(app, typeof(TApp).Assembly);
        // A live page's browser answering who it's signed in as now; open to anyone, so one signed out can say so.
        app.MapGet(LeveeWebPaths.Of(app.Services).LiveRecheck, (string token, HttpContext http) =>
        {
            LiveCaller.Answer(token, http.User);
            return Results.NoContent();
        }).AllowAnonymous().ExcludeFromDescription();
        return app.MapRazorComponents<TApp>();
    }
}
