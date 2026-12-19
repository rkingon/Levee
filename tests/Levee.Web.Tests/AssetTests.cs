using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Web.Tests;

/// <summary>
/// A web whose pages begin with route parameters, every one [Authorize]: what its pages link is served ahead of its routes,
/// sign-in and middleware, so no page matches an asset, no challenge answers one and no middleware reads one as a page.
/// On Kestrel, not a test server, whose websocket client brings its own websocket feature.
/// </summary>
public sealed class AssetTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Directory.CreateTempSubdirectory("levee-web-assets-").FullName;
    private readonly List<WebApplication> _apps = [];

    /// <summary>Each request the app's own middleware saw: its path and route values.</summary>
    private readonly ConcurrentQueue<string> _seen = new();

    public async ValueTask DisposeAsync()
    {
        foreach (var app in _apps)
        {
            await app.DisposeAsync();
        }
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task In_development_vite_and_its_hmr_websocket_answer_before_the_pages_routes_and_sign_in()
    {
        var vite = await ViteAsync();
        using var client = await WebAsync("Development", o => o.VitePort = vite);
        await ThePagesAreGuardedAsync(client);

        foreach (var path in new[] { "/_vite/src/main.css", "/_vite/@vite/client" })
        {
            Assert.Equal($"vite {path}", await AssetAsync(client, path));
        }
        using var hmr = new ClientWebSocket();
        hmr.Options.AddSubProtocol("vite-hmr");
        await hmr.ConnectAsync(new UriBuilder(client.BaseAddress!) { Scheme = "ws", Path = "/_vite/", Query = "token=t" }.Uri, Ct);
        Assert.Equal("vite-hmr", hmr.SubProtocol);
        await hmr.SendAsync("hi"u8.ToArray(), WebSocketMessageType.Text, true, Ct);
        var buffer = new byte[256];
        var read = await hmr.ReceiveAsync(buffer, Ct);
        Assert.Equal("/_vite/?token=t hi", Encoding.UTF8.GetString(buffer, 0, read.Count));
        Assert.Empty(_seen);
    }

    [Fact]
    public async Task In_production_the_build_answers_before_the_pages_routes_and_sign_in_and_its_base_is_levees_whole()
    {
        Built();
        using var client = await WebAsync("Production");
        await ThePagesAreGuardedAsync(client);

        Assert.Equal("built", await AssetAsync(client, "/dist/assets/main-1.js"));
        using (var asset = await client.GetAsync("/dist/assets/main-1.js", Ct))
        {
            Assert.Contains("immutable", asset.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        }
        Assert.Equal("icon", await AssetAsync(client, "/dist/favicon.svg"));
        using (var copied = await client.GetAsync("/dist/favicon.svg", Ct))
        {
            Assert.Null(copied.Headers.CacheControl);
        }
        Assert.Equal("v1", await AssetAsync(client, "/dist/version"));
        using var signedOut = SignedOut(client);
        foreach (var path in new[] { "/dist/assets/gone.js", "/dist/.vite/manifest.json", "/dist//.vite/manifest.json", "/dist/.VITE/manifest.json" })
        {
            foreach (var http in new[] { signedOut, client })
            {
                using var missing = await http.GetAsync(path, Ct);
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            }
        }
        Assert.Empty(_seen);
    }

    [Fact]
    public async Task A_host_that_never_maps_the_web_keeps_its_own_routes_under_levees_prefixes()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ContentRootPath = _root });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAppSignIn();
        builder.Services.AddLeveeWeb(o => o.RunVite = false);
        var app = Started(builder.Build());
        app.MapGet("/_vite/probe", () => "the app's");
        await app.StartAsync(Ct);

        using var client = new HttpClient { BaseAddress = new Uri(Address(app)) };
        Assert.Equal("the app's", await client.GetStringAsync("/_vite/probe", Ct));
    }

    /// <summary>The control: signed out a page is challenged; signed in, the app's middleware reads its route values.</summary>
    private async Task ThePagesAreGuardedAsync(HttpClient client)
    {
        using (var signedOut = SignedOut(client))
        {
            using var challenged = await signedOut.GetAsync("/x/y/z", Ct);
            Assert.Equal(HttpStatusCode.Redirect, challenged.StatusCode);
        }
        Assert.Empty(_seen);

        (await client.GetAsync("/sign-in", Ct)).EnsureSuccessStatusCode();
        using var page = await client.GetAsync("/x/y/z", Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(["/sign-in", "/x/y/z a=x b=y c=z"], _seen);
        _seen.Clear();
    }

    /// <summary>An asset, signed out and signed in (the client's cookie), each answered the same.</summary>
    private async Task<string> AssetAsync(HttpClient client, string path)
    {
        using var signedOut = SignedOut(client);
        var answers = new List<string>();
        foreach (var http in new[] { signedOut, client })
        {
            using var response = await http.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            answers.Add(await response.Content.ReadAsStringAsync(Ct));
        }
        Assert.Equal(answers[0], answers[1]);
        return answers[0];
    }

    private static HttpClient SignedOut(HttpClient client) => new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = client.BaseAddress };

    [Fact]
    public async Task Behind_a_proxy_that_mounts_the_web_its_pages_link_the_build_beneath_the_mount_and_the_build_answers_there()
    {
        Built();
        using var client = await WebAsync("Production", mounted: true);
        using var head = new HttpRequestMessage(HttpMethod.Get, "/head");
        head.Headers.Add("X-Forwarded-Prefix", "/app");
        using var asset = new HttpRequestMessage(HttpMethod.Get, "/dist/assets/main-1.js");
        asset.Headers.Add("X-Forwarded-Prefix", "/app");

        var linked = await (await client.SendAsync(head, Ct)).Content.ReadAsStringAsync(Ct);
        var served = await (await client.SendAsync(asset, Ct)).Content.ReadAsStringAsync(Ct);

        Assert.Contains("src=\"/app/dist/assets/main-1.js\"", linked, StringComparison.Ordinal);
        Assert.Contains("href=\"/app/dist/assets/main-2.css\"", linked, StringComparison.Ordinal);
        Assert.DoesNotContain("\"/dist/", linked, StringComparison.Ordinal);
        Assert.Equal("built", served);
    }

    [Fact]
    public async Task A_web_mounted_at_dist_keeps_its_own_pages_and_its_build_beneath_its_mount()
    {
        Built();
        using var client = await WebAsync("Production", pathBase: "/dist");

        var linked = await client.GetStringAsync("/dist/head", Ct);
        Assert.Contains("src=\"/dist/dist/assets/main-1.js\"", linked, StringComparison.Ordinal);
        Assert.Equal("built", await AssetAsync(client, "/dist/dist/assets/main-1.js"));
        // A route of the app's own named as a file of the build is: the app's, beneath its mount, where the build's is beneath that.
        Assert.Equal("the app's", await client.GetStringAsync("/dist/version", Ct));
        Assert.Equal("v1", await AssetAsync(client, "/dist/dist/version"));
    }

    [Fact]
    public async Task Under_a_mount_left_in_the_path_the_build_answers_beneath_it_before_any_page_or_middleware_of_the_apps()
    {
        Built();
        using var client = await WebAsync("Production", pathBase: "/app");
        using var signedOut = SignedOut(client);

        var linked = await client.GetStringAsync("/app/head", Ct);
        using var asset = await signedOut.GetAsync("/app/dist/assets/main-1.js", Ct);

        Assert.Contains("src=\"/app/dist/assets/main-1.js\"", linked, StringComparison.Ordinal);
        // The base a rotated token's forms are held beneath: this web's, never its origin's whole.
        Assert.Contains("data-base=\"/app/\"", linked, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Equal("built", await asset.Content.ReadAsStringAsync(Ct));
        Assert.Contains("immutable", asset.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.Equal("icon", await AssetAsync(client, "/app/dist/favicon.svg"));
        foreach (var path in new[] { "/app/dist/assets/gone.js", "/app/dist/.vite/manifest.json", "/app/dist//.vite/manifest.json" })
        {
            using var missing = await signedOut.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        Assert.DoesNotContain(_seen, s => s.Contains("/dist", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_route_of_the_apps_own_beneath_the_builds_prefix_is_refused_as_the_web_starts_with_where_to_move_it()
    {
        Built();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => WebAsync("Production", map: app => app.MapGet("/dist/version", () => "the app's")));

        Assert.Contains("LeveeWebPaths.Assets answers /dist/version, which the app's own endpoint 'HTTP: GET /dist/version' answers", refused.Message, StringComparison.Ordinal);
        Assert.Contains("o => o.Paths.Assets = \"/<your-path>\"", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_app_that_serves_dist_itself_moves_the_builds_prefix_and_keeps_its_own()
    {
        Built();
        using var client = await WebAsync("Production", o => o.Paths.Assets = "/static/web", map: app =>
        {
            app.MapGet("/dist/version", () => "the app's").AllowAnonymous();
            app.MapGet("/head", () => new Microsoft.AspNetCore.Http.HttpResults.RazorComponentResult<ViteAssets>()).AllowAnonymous();
        });
        using var signedOut = SignedOut(client);

        var head = await signedOut.GetStringAsync("/head", Ct);
        using var version = await signedOut.GetAsync("/dist/version", Ct);

        Assert.Contains("src=\"/static/web/assets/main-1.js\"", head, StringComparison.Ordinal);
        Assert.Contains("href=\"/static/web/assets/main-2.css\"", head, StringComparison.Ordinal);
        Assert.Equal("built", await AssetAsync(client, "/static/web/assets/main-1.js"));
        Assert.Equal((HttpStatusCode.OK, "the app's"), (version.StatusCode, await version.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    public async Task In_development_vite_moved_answers_at_its_prefix_and_its_hmr_websocket_there_too()
    {
        var vite = await ViteAsync("/_dev/vite");
        using var client = await WebAsync("Development", o => (o.VitePort, o.Paths.DevelopmentAssets) = (vite, "/_dev/vite"), map: app =>
            app.MapGet("/head", () => new Microsoft.AspNetCore.Http.HttpResults.RazorComponentResult<ViteAssets>()).AllowAnonymous());
        using var signedOut = SignedOut(client);

        var head = await signedOut.GetStringAsync("/head", Ct);
        using var hmr = new ClientWebSocket();
        hmr.Options.AddSubProtocol("vite-hmr");
        await hmr.ConnectAsync(new UriBuilder(client.BaseAddress!) { Scheme = "ws", Path = "/_dev/vite/" }.Uri, Ct);
        await hmr.SendAsync("hi"u8.ToArray(), WebSocketMessageType.Text, true, Ct);
        var buffer = new byte[256];
        var read = await hmr.ReceiveAsync(buffer, Ct);

        Assert.Contains("src=\"/_dev/vite/@vite/client\"", head, StringComparison.Ordinal);
        Assert.Equal("vite /_dev/vite/src/main.css", await AssetAsync(client, "/_dev/vite/src/main.css"));
        Assert.Equal("/_dev/vite/ hi", Encoding.UTF8.GetString(buffer, 0, read.Count));
    }

    private async Task<HttpClient> WebAsync(string environment, Action<LeveeWebOptions>? options = null, bool mounted = false, string? pathBase = null,
        Action<WebApplication>? map = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment, ContentRootPath = _root });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAppSignIn();
        builder.Services.AddLeveeWeb(o =>
        {
            o.RunVite = false;
            options?.Invoke(o);
        });
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        builder.Services.AddAuthorization();
        var app = Started(builder.Build());
        if (pathBase is not null)
        {
            // A proxy that leaves the web's mount in the path: the app takes it off itself, and routes after.
            app.UsePathBase(pathBase);
            app.UseRouting();
            app.MapGet("/head", () => new Microsoft.AspNetCore.Http.HttpResults.RazorComponentResult<ViteAssets>()).AllowAnonymous();
            app.MapGet("/version", () => "the app's").AllowAnonymous();
        }
        if (mounted)
        {
            // A proxy that takes the web's mount off the path and says what it was, as deploying.md has it.
            var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedPrefix };
            forwarded.KnownIPNetworks.Clear();
            forwarded.KnownProxies.Clear();
            app.UseForwardedHeaders(forwarded);
            app.MapGet("/head", () => new Microsoft.AspNetCore.Http.HttpResults.RazorComponentResult<ViteAssets>()).AllowAnonymous();
        }
        app.UseAuthentication();
        app.UseAuthorization();
        // The app's own middleware, resolving what the page's route names, as one resolving {org}/{project} would.
        app.Use((http, next) =>
        {
            var values = http.GetRouteData().Values.OrderBy(v => v.Key).Select(v => $" {v.Key}={v.Value}");
            _seen.Enqueue(http.Request.Path + string.Concat(values));
            return next(http);
        });
        app.MapGet("/sign-in", async (HttpContext http) =>
        {
            await http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "ada")], CookieAuthenticationDefaults.AuthenticationScheme)));
            return Results.NoContent();
        });
        map?.Invoke(app);
        app.MapLeveeWeb<AssetsApp>();
        await app.StartAsync(Ct);
        return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(Address(app)) };
    }

    /// <summary>Vite's dev server as the proxy reaches it: answering only under its base, the HMR socket only by Vite's subprotocol.</summary>
    private async Task<int> ViteAsync(string under = "/_vite")
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var vite = Started(builder.Build());
        vite.UseWebSockets();
        vite.Run(async http =>
        {
            var target = http.Request.Path + http.Request.QueryString;
            if (!http.Request.Path.StartsWithSegments(under))
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (!http.WebSockets.IsWebSocketRequest)
            {
                await http.Response.WriteAsync($"vite {target}");
                return;
            }
            if (!http.WebSockets.WebSocketRequestedProtocols.Contains("vite-hmr"))
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            using var socket = await http.WebSockets.AcceptWebSocketAsync("vite-hmr");
            var buffer = new byte[256];
            var read = await socket.ReceiveAsync(buffer, http.RequestAborted);
            await socket.SendAsync(Encoding.UTF8.GetBytes($"{target} {Encoding.UTF8.GetString(buffer, 0, read.Count)}"), WebSocketMessageType.Text, true, http.RequestAborted);
            // Held open, as Vite holds its HMR socket, until the page goes.
            await socket.ReceiveAsync(buffer, http.RequestAborted);
        });
        await vite.StartAsync(Ct);
        return new Uri(Address(vite)).Port;
    }

    private WebApplication Started(WebApplication app)
    {
        _apps.Add(app);
        return app;
    }

    private static string Address(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    private void Built()
    {
        var dist = Path.Combine(_root, "wwwroot", "dist");
        Directory.CreateDirectory(Path.Combine(dist, ".vite"));
        Directory.CreateDirectory(Path.Combine(dist, "assets"));
        File.WriteAllText(Path.Combine(dist, ".vite", "manifest.json"), """
            {
              "src/main.ts": { "file": "assets/main-1.js", "isEntry": true },
              "src/main.css": { "file": "assets/main-2.css", "isEntry": true }
            }
            """);
        File.WriteAllText(Path.Combine(dist, "assets", "main-1.js"), "built");
        File.WriteAllText(Path.Combine(dist, "assets", "main-2.css"), "");
        // The image a component of Levee.Web.Pictured shows, which this assembly, AssetsApp's, references.
        File.WriteAllText(Path.Combine(dist, ".vite", "images.json"), """{ "Levee.Web.Pictured/Components/banner.svg": { "src": "assets/banner-3.svg", "type": "image/svg+xml" } }""");
        File.WriteAllText(Path.Combine(dist, "assets", "banner-3.svg"), "");
        // What Vite copies from ui/public/ to the build's root.
        File.WriteAllText(Path.Combine(dist, "favicon.svg"), "icon");
        File.WriteAllText(Path.Combine(dist, "version"), "v1");
    }
}

/// <summary>The root every page renders in; what it renders isn't what these tests read.</summary>
public sealed class AssetsApp : ComponentBase;

/// <summary>Pages that begin with route parameters, each [Authorize], as a web scoped by its URL writes them.</summary>
[Route("/{a}/{b}")]
[Route("/{a}/{b}/{c}")]
[Authorize]
public sealed class ParameterPage : ComponentBase
{
    [Parameter] public string A { get; set; } = "";

    [Parameter] public string B { get; set; } = "";

    [Parameter] public string? C { get; set; }
}
