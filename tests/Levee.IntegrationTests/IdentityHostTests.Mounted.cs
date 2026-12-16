using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Levee.AspNetCore;
using Levee.Fixtures;
using Levee.Identity;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The provider and a web each mounted under a path of one site by a proxy that takes the mount off and says what it was
/// (X-Forwarded-Prefix), the provider's endpoints and pages, and the Host's operations and probes, at paths the app chose: every
/// URL either writes is beneath its own mount.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string Site = "https://site.test";

    /// <summary>The visitor's address, as the proxy names it to the apps behind it.</summary>
    private const string Visitor = "203.0.113.7";

    /// <summary>The proxy's own address, the one the apps behind it trust to name the rest.</summary>
    private static readonly IPAddress ProxyAddress = IPAddress.Parse("10.0.0.2");

    /// <summary>
    /// The site's proxy: <c>/auth</c> to the provider, <c>/app</c> to the web, each reached at an internal address over http with
    /// its mount taken off; and the origin's well-known documents for the provider's mount, as RFC 8414 and RFC 9728 place them,
    /// to the provider as they are. Anything else is answered here, never by either app, and kept.
    /// </summary>
    private sealed class Proxy(WebApplication? host) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker? _host = host is null ? null : new(host.GetTestServer().CreateHandler());

        public HttpMessageInvoker? Web { get; set; }

        /// <summary>Whether each app's mount is left in the path it's sent, for the app to take off itself (its UsePathBase), and not named.</summary>
        public bool KeepsMounts { get; init; }

        /// <summary>What reached neither app: an address outside both mounts.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<string> Escaped { get; } = new();

        /// <summary>Each cookie an app wrote, by the mount it came through and the path it was scoped to.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<(string Mount, string Cookie, string? Path)> Cookies { get; } = new();

        /// <summary>Each address an app sent the browser or a client to, by the mount it came through.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<(string Mount, string Location)> Locations { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var at = request.RequestUri!;
            var path = at.AbsolutePath;
            var (app, mount, inside) = path switch
            {
                _ when at.Host != "site.test" => (null, "", ""),
                _ when Under(path, "/auth") => (_host, "/auth", "identity.internal"),
                _ when Under(path, "/app") => (Web, "/app", "web.internal"),
                _ when Under(path, "/.well-known/oauth-authorization-server/auth") || Under(path, "/.well-known/oauth-protected-resource/auth") => (_host, "", "identity.internal"),
                _ => (null, "", ""),
            };
            if (app is null)
            {
                Escaped.Enqueue(at.ToString());
                return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };
            }
            var strip = KeepsMounts ? "" : mount;
            var rest = path[strip.Length..];
            using var forwarded = new HttpRequestMessage(request.Method, $"http://{inside}{(rest.Length == 0 ? "/" : rest)}{at.Query}") { Content = request.Content };
            foreach (var header in request.Headers.Where(h => !h.Key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)))
            {
                forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            forwarded.Headers.Add("X-Forwarded-For", Visitor);
            forwarded.Headers.Add("X-Forwarded-Proto", "https");
            forwarded.Headers.Add("X-Forwarded-Host", "site.test");
            if (strip.Length > 0)
            {
                forwarded.Headers.Add("X-Forwarded-Prefix", strip);
            }
            var response = await app.SendAsync(forwarded, cancellationToken);
            response.RequestMessage = request;
            foreach (var cookie in response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [])
            {
                var scoped = cookie.Split(';').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("path=", StringComparison.OrdinalIgnoreCase));
                Cookies.Enqueue((mount, cookie.Split('=')[0], scoped?["path=".Length..]));
            }
            if (response.Headers.Location is { } location)
            {
                Locations.Enqueue((mount, location.ToString()));
            }
            return response;
        }

        private static bool Under(string path, string mount) => path == mount || path.StartsWith(mount + "/", StringComparison.Ordinal);
    }

    /// <summary>
    /// What each app behind the proxy runs first: the proxy's address is the connection's, and only it is trusted to name the
    /// visitor, the scheme, the host and the mount, as deploying.md has an app do.
    /// </summary>
    private static void BehindTheProxy(WebApplication app)
    {
        app.Use((http, next) =>
        {
            http.Connection.RemoteIpAddress = ProxyAddress;
            return next(http);
        });
        var forwarded = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost | ForwardedHeaders.XForwardedPrefix,
        };
        forwarded.KnownIPNetworks.Clear();
        forwarded.KnownProxies.Clear();
        forwarded.KnownProxies.Add(ProxyAddress);
        forwarded.AllowedHosts.Add("site.test");
        app.UseForwardedHeaders(forwarded);
    }

    /// <summary>The provider's paths, each moved from its default to one of the app's.</summary>
    private static void MovedPaths(LeveeIdentityOptions o)
    {
        o.Paths.Authorize = "/oauth/authorize";
        o.Paths.Token = "/oauth/token";
        o.Paths.EndSession = "/oauth/logout";
        o.Paths.Revoke = "/oauth/revoke";
        o.Paths.GuestMerge = "/webs/guest/merge";
        o.Paths.GuestEnd = "/webs/guest/end";
        o.Paths.WebSession = "/webs/session";
        o.Paths.WebSessionWrite = "/webs/session/write";
        o.Paths.Keys = "/oauth/keys";
        o.Paths.Account = "/account";
        o.Paths.Pages.Login = "/sign-in";
    }

    private async Task<(WebApplication Host, WebApplication Web, Proxy Proxy, HttpClient Browser, Counter Refreshes)> MountedAsync(bool keeps)
    {
        var db = await DatabaseAsync();
        await using (var owner = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.WebClientAsync(owner, "mounted", "mounted-secret", new Uri(Site + "/app/signin-oidc"),
                new Uri(Site + "/app/signout-callback-oidc"), guests: true, Ct);
        }
        var refreshes = new Counter();
        var host = await HostAsync(db, m => Guests(m.Passwords()), identity: MovedPaths, levee: o => (o.Paths.Operations, o.Paths.Live, o.Paths.Ready) = ("/api", "/probes/live", "/probes/ready"),
            services: s => { s.AddHealthChecks(); CountRefreshes(refreshes)(s); }, front: BehindTheProxy, pathBase: keeps ? "/auth" : null,
            map: app =>
            {
                app.MapLeveeHealth().AllowAnonymous();
                app.MapGet("/seen", (HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase} {http.Connection.RemoteIpAddress}").AllowAnonymous();
            });
        var proxy = new Proxy(host) { KeepsMounts = keeps };
        var (web, _) = await WebAsync(host, recheck: TimeSpan.Zero, client: "mounted", authority: Site + "/auth/", backchannel: _ => new Proxy(host) { KeepsMounts = keeps },
            front: web =>
            {
                BehindTheProxy(web);
                if (keeps)
                {
                    web.UsePathBase("/app");
                    web.UseRouting();
                }
            }, map: web => web.MapGet("/seen", (HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase} {http.Connection.RemoteIpAddress}"));
        proxy.Web = new HttpMessageInvoker(web.GetTestServer().CreateHandler());
        var browser = new HttpClient(new TwoSites(proxy)) { BaseAddress = new Uri(Site + "/") };
        return (host, web, proxy, browser, refreshes);
    }

    /// <summary>A form of the provider's page posted as a browser posts it, from the page it read its token on.</summary>
    private static async Task<HttpResponseMessage> PostPageAsync(HttpClient browser, string page, string tokenFrom, string handler, params (string Key, string Value)[] fields)
    {
        var token = Antiforgery().Match(await browser.GetStringAsync(tokenFrom, Ct)).Groups[1].Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{page.Split('?')[0]}?handler={handler}")
        {
            Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Key, f.Value)).Append(KeyValuePair.Create("__RequestVerificationToken", token))),
        };
        request.Headers.Add("Origin", Site);
        return await browser.SendAsync(request, Ct);
    }

    /// <summary>
    /// Signs in from the web's own sign-in, at the provider's moved page, by <paramref name="prove"/>, which answers where the
    /// browser was sent back to: the web's <c>/caller</c>.
    /// </summary>
    private static async Task<HttpResponseMessage> MountedSignInAsync(HttpClient browser, Func<string, string, Task<HttpResponseMessage>> prove)
    {
        using var login = await browser.GetAsync($"{Site}/app{AppSignIn.SignIn}?returnUrl=/app/caller", Ct);
        var page = login.RequestMessage!.RequestUri!;
        Assert.Equal("/auth/sign-in", page.AbsolutePath);
        var back = HttpUtility.ParseQueryString(page.Query)["ReturnUrl"]!;
        Assert.StartsWith("/auth/oauth/authorize?", back, StringComparison.Ordinal);
        // The page's links to its siblings, made by routing, beneath the mount and the moved pages.
        var html = await login.Content.ReadAsStringAsync(Ct);
        Assert.Contains("action=\"/auth/account/Code?handler=Send\"", html, StringComparison.Ordinal);
        Assert.Contains("action=\"/auth/sign-in?handler=Password\"", html, StringComparison.Ordinal);
        return await prove(page.ToString(), back);
    }

    /// <summary>Who <paramref name="token"/> is, asked of the operations at the Host's path, through the proxy.</summary>
    private static async Task<string> MountedSubjectAsync(HttpClient browser, string token, string operations = "/auth/api")
    {
        using var whoami = new HttpRequestMessage(HttpMethod.Post, operations + "/identity.whoami") { Content = JsonContent.Create(new { }) };
        whoami.Headers.Authorization = new("Bearer", token);
        using var who = await browser.SendAsync(whoami, Ct);
        Assert.Equal(HttpStatusCode.OK, who.StatusCode);
        return (await who.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("subject").GetString()!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mounted_under_a_proxy_the_provider_and_a_web_keep_every_url_beneath_their_own_mount(bool keeps)
    {
        var (host, web, proxy, browser, refreshes) = await MountedAsync(keeps);
        await using var _host = host;
        await using var _web = web;
        using var _browser = browser;
        var password = $"p{Guid.NewGuid():N}@example.test";
        var person = await UserAsync(host, password, "Correct-horse-41");

        // What each app saw: the visitor, the site's scheme and host, its own mount.
        Assert.Equal($"https://site.test/auth {Visitor}", await browser.GetStringAsync("/auth/seen", Ct));
        Assert.Equal($"https://site.test/app {Visitor}", await browser.GetStringAsync("/app/seen", Ct));
        // The probes, where the Host put them.
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/auth/probes/live", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/auth/probes/ready", Ct)).StatusCode);
        // Discovery, every URL in it beneath the provider's mount, at the paths the Host chose.
        var discovery = JsonDocument.Parse(await browser.GetStringAsync("/auth/.well-known/openid-configuration", Ct)).RootElement;
        Assert.Equal(Site + "/auth", discovery.GetProperty("issuer").GetString());
        Assert.Equal(Site + "/auth/oauth/authorize", discovery.GetProperty("authorization_endpoint").GetString());
        Assert.Equal(Site + "/auth/oauth/token", discovery.GetProperty("token_endpoint").GetString());
        Assert.Equal(Site + "/auth/oauth/keys", discovery.GetProperty("jwks_uri").GetString());
        Assert.Equal(Site + "/auth/connect/device", discovery.GetProperty("device_authorization_endpoint").GetString());
        Assert.Equal(Site + "/auth/webs/guest/merge", discovery.GetProperty(IdentityDiscovery.GuestMerge).GetString());
        Assert.Equal(Site + "/auth/webs/session", discovery.GetProperty(IdentityDiscovery.WebSession).GetString());

        // A visitor's guest, made by the web's form, its work moved to whoever signs in by a code.
        var (caller, guestToken) = await MountedStartAsync(browser);
        var guest = await MountedSubjectAsync(browser, guestToken);
        var address = Address();
        using var coded = await MountedSignInAsync(browser, async (page, back) =>
        {
            using var sent = await PostPageAsync(browser, $"{Site}/auth/account/Code", page, "Send", ("Via", "email"), ("Address", address), ("ReturnUrl", back));
            return await PostPageAsync(browser, $"{Site}/auth/account/Code", page, "Verify", ("Code", Outbox.Last(address)));
        });
        Assert.Equal((Site + "/app/caller", "Person"), (coded.RequestMessage!.RequestUri!.ToString(), await coded.Content.ReadAsStringAsync(Ct)));
        var coder = await MountedSubjectAsync(browser, await browser.GetStringAsync("/app/me", Ct));
        Assert.Equal("Guest", caller);
        Assert.Equal(1, Outbox.Promotions[$"{guest}->{coder}"]);

        // A refresh, through the provider's moved token endpoint, and the operations at the Host's path with the token it gave.
        var before = refreshes.Count;
        var access = await browser.GetStringAsync("/app/me", Ct);
        Assert.True(refreshes.Count > before);
        Assert.Equal(coder, await MountedSubjectAsync(browser, access));

        // Signing out, at the web and at the provider, back to the web.
        using var left = await browser.PostAsync("/app/leave", null, Ct);
        Assert.True(left.RequestMessage!.RequestUri!.ToString().StartsWith(Site + "/app", StringComparison.Ordinal),
            $"{left.StatusCode} at {left.RequestMessage.RequestUri}: {string.Join(", ", proxy.Locations)} escaped {string.Join(", ", proxy.Escaped)}");
        Assert.Equal("no one", await browser.GetStringAsync("/app/anyone", Ct));

        // A second person, by password, on the provider's moved sign-in page.
        using var other = new HttpClient(new TwoSites(proxy), disposeHandler: false) { BaseAddress = new Uri(Site + "/") };
        using var passworded = await MountedSignInAsync(other, (page, back) =>
            PostPageAsync(other, page, page, "Password", ("Name", password), ("Password", "Correct-horse-41"), ("ReturnUrl", back)));
        var passwordedPage = await passworded.Content.ReadAsStringAsync(Ct);
        Assert.True(passwordedPage == "Person", $"{passworded.StatusCode} at {passworded.RequestMessage!.RequestUri}: {System.Text.RegularExpressions.Regex.Replace(passwordedPage, "\\s+", " ")[..Math.Min(3000, passwordedPage.Length)]}");
        Assert.Equal(person, await MountedSubjectAsync(other, await other.GetStringAsync("/app/me", Ct)));

        // The defaults the Host moved away from answer nothing, and nothing either app wrote left its mount.
        foreach (var gone in new[] { "/auth/connect/token", "/auth/Identity/Account/Login", "/auth/health/live", "/auth/ops" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(gone, Ct)).StatusCode);
        }
        Assert.Empty(proxy.Escaped);
        Assert.All(proxy.Locations, l => Assert.True(Beneath(l.Location), $"{l.Mount} sent {l.Location}"));
        Assert.All(proxy.Cookies, c => Assert.True(c.Path is { } path && (path == c.Mount || path.StartsWith(c.Mount + "/", StringComparison.Ordinal)),
            $"{c.Mount} scoped {c.Cookie} to {c.Path}"));

        // A return the browser would read as outside the web's mount lands at its root.
        foreach (var away in new[] { "/auth/account/Logout", "/app/../auth/x", "/other" })
        {
            using var back = await other.GetAsync($"/app{AppSignIn.SignIn}?returnUrl={Uri.EscapeDataString(away)}", Ct);
            Assert.Equal(Site + "/app/", back.RequestMessage!.RequestUri!.ToString());
        }
    }

    [Theory]
    [InlineData("https://site.test/auth")]
    [InlineData("https://site.test/auth/")]
    public async Task An_issuer_under_a_mount_names_every_url_beneath_it_and_answers_each_document_where_its_specification_puts_it(string issuer)
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, registration: true, issuer: issuer, front: BehindTheProxy,
            map: app =>
            {
                app.MapPost("/auth/mcp", () => "beside").LeveeResource("Beside", "integration");
                app.MapPost("/", () => "root").LeveeResource("Root", "integration");
            });
        using var http = new HttpClient(new Proxy(app)) { BaseAddress = new Uri(Site + "/") };
        var directory = Site + "/auth/";

        using var challenged = await http.PostAsync("/auth/mcp", JsonContent.Create(new { }), Ct);
        var canonical = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/auth/mcp", Ct);
        var mounted = await http.GetFromJsonAsync<JsonElement>("/auth/.well-known/oauth-protected-resource/mcp", Ct);
        var beside = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/auth/auth/mcp", Ct);
        var server = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server/auth", Ct);
        var oidc = await http.GetFromJsonAsync<JsonElement>("/auth/.well-known/openid-configuration", Ct);
        using var rootChallenged = await http.PostAsync("/auth/", JsonContent.Create(new { }), Ct);
        var root = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/auth/", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, challenged.StatusCode);
        Assert.Contains($"resource_metadata=\"{Site}/.well-known/oauth-protected-resource/auth/mcp\"", challenged.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        Assert.Equal(directory + "mcp", canonical.GetProperty("resource").GetString());
        Assert.Equal(directory + "mcp", mounted.GetProperty("resource").GetString());
        Assert.Equal(directory + "auth/mcp", beside.GetProperty("resource").GetString());
        Assert.Contains($"resource_metadata=\"{Site}/.well-known/oauth-protected-resource/auth/\"", rootChallenged.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        Assert.Equal(directory, root.GetProperty("resource").GetString());
        Assert.Equal(issuer, canonical.GetProperty("authorization_servers")[0].GetString());
        foreach (var document in new[] { server, oidc })
        {
            Assert.Equal(issuer, document.GetProperty("issuer").GetString());
            Assert.Equal(directory + "connect/token", document.GetProperty("token_endpoint").GetString());
            Assert.Equal(directory + "connect/authorize", document.GetProperty("authorization_endpoint").GetString());
            Assert.Equal(directory + ".well-known/jwks", document.GetProperty("jwks_uri").GetString());
            Assert.Equal(directory + "connect/register", document.GetProperty("registration_endpoint").GetString());
            Assert.Equal(directory + "connect/guest/merge", document.GetProperty(IdentityDiscovery.GuestMerge).GetString());
        }
    }

    [Theory]
    [InlineData("Token", "connect/token", "isn't written from the root")]
    [InlineData("Keys", "/.well-known/openid-configuration", "the specification's document")]
    [InlineData("Token", "/Identity/Account/Token", "o.Paths.Account")]
    [InlineData("Revoke", "/connect/token", "o.Paths.Token")]
    [InlineData("Login", "/Identity/Account/Register", "o.Paths.Pages.Register")]
    [InlineData("DevSignIn", "/_levee/dev;sign-in", "a ; ends it in a cookie's path")]
    public async Task A_provider_path_that_isnt_its_own_route_is_refused_as_it_composes(string name, string path, string why)
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => m.Passwords(), identity: o =>
        {
            if (name == "Login")
            {
                o.Paths.Pages.Login = path;
            }
            else
            {
                typeof(LeveeIdentityPaths).GetProperty(name)!.SetValue(o.Paths, path);
            }
        }));

        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/probes/keys", "/probes/keys")]
    [InlineData("/api/account", "/api")]
    public async Task A_Host_path_the_provider_answers_too_is_refused_as_it_maps(string identity, string operations)
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => m.Passwords(),
            identity: o => (o.Paths.Keys, o.Paths.Account) = identity.EndsWith("keys", StringComparison.Ordinal) ? (identity, o.Paths.Account) : (o.Paths.Keys, identity),
            levee: o => (o.Paths.Operations, o.Paths.Ready) = operations == "/api" ? ("/api", o.Paths.Ready) : (o.Paths.Operations, operations)));

        Assert.Contains("meets AddLeveeIdentity's", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_webs_built_assets_answer_beneath_its_mount_whether_the_proxy_takes_it_off_or_the_web_does(bool keeps)
    {
        var root = Directory.CreateDirectory(Path.Combine(_keys, $"web-{Guid.CreateVersion7():N}")).FullName;
        var dist = Directory.CreateDirectory(Path.Combine(root, "wwwroot", "dist")).FullName;
        Directory.CreateDirectory(Path.Combine(dist, ".vite"));
        Directory.CreateDirectory(Path.Combine(dist, "assets"));
        await File.WriteAllTextAsync(Path.Combine(dist, ".vite", "manifest.json"), """
            { "src/main.ts": { "file": "assets/main-1.js", "isEntry": true }, "src/main.css": { "file": "assets/main-2.css", "isEntry": true } }
            """, Ct);
        await File.WriteAllTextAsync(Path.Combine(dist, "assets", "main-1.js"), "built", Ct);
        await File.WriteAllTextAsync(Path.Combine(dist, "assets", "main-2.css"), "body{background:url(./bg-3.svg)}", Ct);
        await File.WriteAllTextAsync(Path.Combine(dist, "assets", "bg-3.svg"), "<svg/>", Ct);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production", ContentRootPath = root, ApplicationName = "Levee.IntegrationTests.Web" });
        builder.WebHost.UseTestServer();
        builder.Services.AddLeveeWeb(o =>
        {
            o.RunVite = false;
            o.Paths.LiveRecheck = "/live/recheck";
        });
        builder.Services.AddAuthorization(o => o.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAssertion(_ => false).Build());
        await using var web = builder.Build();
        BehindTheProxy(web);
        if (keeps)
        {
            web.UsePathBase("/app");
            web.UseRouting();
        }
        web.UseAuthorization();
        web.MapGet("/head", () => new Microsoft.AspNetCore.Http.HttpResults.RazorComponentResult<Levee.Web.ViteAssets>()).AllowAnonymous();
        web.MapLeveeWeb<MountedApp>();
        await web.StartAsync(Ct);
        using var proxy = new Proxy(null) { Web = new HttpMessageInvoker(web.GetTestServer().CreateHandler()), KeepsMounts = keeps };
        using var browser = new HttpClient(proxy, disposeHandler: false) { BaseAddress = new Uri(Site + "/") };

        var head = await browser.GetStringAsync("/app/head", Ct);
        using var script = await browser.GetAsync("/app/dist/assets/main-1.js", Ct);
        using var styles = await browser.GetAsync("/app/dist/assets/main-2.css", Ct);
        // What the stylesheet names, resolved beside it as a browser resolves it.
        using var background = await browser.GetAsync(new Uri(new Uri(Site + "/app/dist/assets/main-2.css"), "./bg-3.svg"), Ct);
        using var gone = await browser.GetAsync("/app/dist/assets/gone.js", Ct);

        Assert.Contains("src=\"/app/dist/assets/main-1.js\"", head, StringComparison.Ordinal);
        Assert.Contains("href=\"/app/dist/assets/main-2.css\"", head, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.OK, "built"), (script.StatusCode, await script.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.OK, styles.StatusCode);
        Assert.Equal(HttpStatusCode.OK, background.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Empty(proxy.Escaped);
    }

    [Theory]
    [InlineData(false, "Register", "/connect/register")]
    [InlineData(false, "Keys", "/.well-known/openid-configuration/keys")]
    public async Task A_provider_path_beside_a_route_it_doesnt_map_is_its_own(bool registers, string name, string path)
    {
        var db = await DatabaseAsync();

        await using var app = await HostAsync(db, m => m.Passwords(), identity: o =>
        {
            if (registers)
            {
                o.ThirdPartyClients(t => t.DynamicRegistration());
            }
            if (name == "Register")
            {
                o.Paths.Pages.Register = path;
            }
            else
            {
                typeof(LeveeIdentityPaths).GetProperty(name)!.SetValue(o.Paths, path);
            }
        });

        Assert.NotNull(app);
    }

    [Theory]
    [InlineData("/%61uth/x?y=1", "/auth/x?y=1")]
    [InlineData("/auth/../app/x", "/auth/")]
    [InlineData("/auth/%2e%2e/app", "/auth/")]
    [InlineData("/auth/%252e%252e/app", "/auth/")]
    [InlineData("/app/x", "/auth/")]
    [InlineData("/Auth/x", "/auth/")]
    [InlineData("/auth", "/auth")]
    [InlineData(null, "/auth/")]
    public void A_return_under_a_mount_is_the_path_the_browser_reaches_or_the_mounts_root(string? returnUrl, string local)
    {
        var http = new DefaultHttpContext { Request = { PathBase = "/auth" } };

        Assert.Equal(local, Levee.Identity.Addresses.Local(http, returnUrl));
    }

    [Theory]
    [InlineData("/pw")]
    [InlineData("/pw/")]
    [InlineData("/account/Login")]
    public void A_moved_page_is_read_by_its_cookie_however_routing_takes_its_spelling(string path)
    {
        var options = new LeveeIdentityOptions();
        options.SignIn.Passwords();
        options.Paths.Account = "/account";
        options.Paths.Pages.Password = "/pw";
        // A page the declared methods leave unrouted: its path is whatever else the Host maps there, its bearer's.
        options.Paths.Pages.Passkeys = "/reports";

        Assert.True(IdentityEndpoints.Pages(new PathString(path), options));
        Assert.False(IdentityEndpoints.Pages(new PathString("/pwx"), options));
        Assert.False(IdentityEndpoints.Pages(new PathString("/reports"), options));
    }

    [Fact]
    public async Task A_device_is_approved_beneath_the_mount_at_the_page_the_Host_moved_and_its_token_is_the_issuers()
    {
        var db = await DatabaseAsync();
        await using (var owner = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(owner, "mounted-cli", "Acme CLI", Ct);
        }
        await using var app = await HostAsync(db, m => m.Passwords(), identity: o =>
        {
            o.Issuer = new Uri(Site + "/auth");
            o.Paths.Pages.Device = "/approve";
        }, front: BehindTheProxy);
        var id = await UserAsync(app, "dee@example.test", "Correct-horse-61");
        using var proxy = new Proxy(app);
        using var device = new Levee.Client.LeveeDeviceSignIn(new Uri(Site + "/auth"), "mounted-cli", proxy);
        using var browser = new HttpClient(new Cookies(proxy), disposeHandler: false) { BaseAddress = new Uri(Site + "/auth/") };

        var code = (await device.StartAsync(Ct)).Value;
        var waiting = device.WaitAsync(code, Ct);
        var login = await browser.GetStringAsync("Identity/Account/Login", Ct);
        using (var signedIn = await browser.PostAsync("Identity/Account/Login?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = "dee@example.test", ["Password"] = "Correct-horse-61", ["ReturnUrl"] = "/auth/approve",
            ["__RequestVerificationToken"] = Antiforgery().Match(login).Groups[1].Value,
        }), Ct))
        {
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        }
        var page = await browser.GetStringAsync($"approve?user_code={Uri.EscapeDataString(code.UserCode)}", Ct);
        using (var approved = await browser.PostAsync("approve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["user_code"] = code.UserCode, ["approve"] = "yes", ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        }), Ct))
        {
            Assert.Equal(HttpStatusCode.Redirect, approved.StatusCode);
            Assert.StartsWith("/auth/approve", approved.Headers.Location!.ToString(), StringComparison.Ordinal);
        }
        var tokens = (await waiting).Value;
        var refreshed = (await device.RefreshAsync(tokens.RefreshToken!, Ct)).Value;

        Assert.Equal(Site + "/auth/approve", code.VerificationUri.GetLeftPart(UriPartial.Path));
        Assert.StartsWith(Site + "/auth/approve?", code.VerificationUriComplete!.ToString(), StringComparison.Ordinal);
        // The Host takes a token only under its own issuer, exactly: one issued under another is refused there.
        Assert.Equal(id, await MountedSubjectAsync(new HttpClient(proxy, disposeHandler: false) { BaseAddress = new Uri(Site + "/") }, refreshed.AccessToken, "/auth/ops"));
    }

    [Theory]
    [InlineData("/oauth/authorize", "/auth/oauth/authorize?client_id=web")]
    [InlineData("/oauth/authorize", "/auth/oauth/authorize/?client_id=web")]
    [InlineData("/autorisé", "/auth/autoris%C3%A9?client_id=web")]
    [InlineData("/autorisé", "/auth/autoris%C3%A9/?client_id=web")]
    public void A_fresh_sign_in_binds_its_proof_to_the_authorization_however_routing_takes_its_spelling(string authorize, string returnUrl)
    {
        using var services = new ServiceCollection().AddSingleton(new LeveeIdentityOptions { Paths = { Authorize = authorize } })
            .AddDataProtection().Services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services, Request = { PathBase = "/auth" } };

        var bound = LoginProofs.Bind(http, returnUrl, "subject", "session");

        Assert.Contains(LoginProofs.Parameter + "=", bound, StringComparison.Ordinal);
    }

    [Fact]
    public async Task At_the_origins_root_a_resource_at_the_root_is_answered_where_RFC_9728_puts_it_beside_the_others()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, map: app => app.MapPost("/", () => "root").LeveeResource("Root", "integration"));
        using var http = Connector(app);

        using var challenged = await http.PostAsync("/", JsonContent.Create(new { }), Ct);
        var root = await http.GetFromJsonAsync<JsonElement>(".well-known/oauth-protected-resource", Ct);
        var mcp = await http.GetFromJsonAsync<JsonElement>(".well-known/oauth-protected-resource/mcp", Ct);

        Assert.Contains("resource_metadata=\"https://app.test/.well-known/oauth-protected-resource\"", challenged.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        Assert.Equal("https://app.test/", root.GetProperty("resource").GetString());
        Assert.Equal("https://app.test/mcp", mcp.GetProperty("resource").GetString());
    }

    /// <summary>Whether an address an app sent the browser to is on the site beneath one of its mounts, never its root's or an internal host's.</summary>
    private static bool Beneath(string location)
    {
        var at = new Uri(new Uri(Site + "/"), location);
        return at.Host == "site.test" && at.Scheme == "https"
            && (at.AbsolutePath is "/auth" or "/app" || at.AbsolutePath.StartsWith("/auth/", StringComparison.Ordinal) || at.AbsolutePath.StartsWith("/app/", StringComparison.Ordinal));
    }

    /// <summary>The web's first write, a guest made by its form, as <see cref="StartAsync"/> sends it, under the web's mount.</summary>
    private static async Task<(string Caller, string Token)> MountedStartAsync(HttpClient browser)
    {
        var token = await browser.GetStringAsync("/app/form", Ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/app/start")
        {
            Headers = { { "Idempotency-Key", Guid.CreateVersion7().ToString() }, { "RequestVerificationToken", token } },
        };
        using var started = await browser.SendAsync(request, Ct);
        var body = await started.Content.ReadAsStringAsync(Ct);
        Assert.True(started.StatusCode == HttpStatusCode.OK, $"{started.StatusCode}: {body}");
        var at = body.IndexOf(':', StringComparison.Ordinal);
        return (body[..at], body[(at + 1)..]);
    }
}

/// <summary>The root a mounted web's pages render in; what it renders isn't what the tests read.</summary>
public sealed class MountedApp : Microsoft.AspNetCore.Components.ComponentBase;
