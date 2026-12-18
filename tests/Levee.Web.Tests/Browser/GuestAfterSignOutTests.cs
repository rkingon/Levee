using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Playwright;

namespace Levee.Web.Tests.Browser;

/// <summary>
/// A funnel's first answer in a real browser after its person signed out, the web at <c>localhost</c> and its provider at
/// <c>127.0.0.1</c> over https, two sites: a guest, then a person's sign-in whose landing signs them straight out (reached by the
/// provider's redirect, another site's navigation, without the browser's Strict antiforgery cookie), then one action on the
/// first answer. The web is the sample's build, so its pages load Levee's own runtime, htmx and its antiforgery header with it.
/// </summary>
[Collection(SampleWeb.Name)]
public sealed partial class GuestAfterSignOutTests(BuiltSample built, Browsers browsers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, string, string, bool> Starts()
    {
        var starts = new TheoryData<string, string, string, bool>();
        foreach (var engine in new[] { "chromium", "firefox", "webkit" })
        {
            foreach (var at in new[] { "endpoint", "fragment" })
            {
                foreach (var by in new[] { "plain", "fetch", "htmx" })
                {
                    starts.Add(engine, at, by, false);
                    starts.Add(engine, at, by, true);
                }
            }
        }
        return starts;
    }

    /// <summary>
    /// One action on the first answer (a plain form, the form sent by <c>fetch</c>, or by htmx through Levee's runtime), in the
    /// same tab or a new one, posting to an endpoint or a post fragment whose load starts the guest: it makes a new guest, from the
    /// form as it was sent (its token, its key, its answer), the browser sending it again once itself; htmx's next post goes on as
    /// that guest, under the token its start handed the page; and a new tab's first answer after it is that guest.
    /// </summary>
    [Theory, MemberData(nameof(Starts))]
    public async Task One_action_after_a_sign_out_from_another_sites_landing_makes_the_next_guest(string engine, string at, string by, bool newTab)
    {
        if (built.Skipped is { } why)
        {
            Assert.Skip(why);
        }
        await using var sites = await SitesAsync(at == "fragment" ? "/guest-start" : "/start");
        await using var context = await (await browsers.LaunchAsync(engine)).NewContextAsync(new() { IgnoreHTTPSErrors = true });
        var page = await context.NewPageAsync();
        await page.GotoAsync(sites.Web + "funnel");
        var first = await StartAsync(page, "plain");
        await page.GotoAsync(sites.Web + "attempt");
        await page.WaitForURLAsync(sites.Web + "funnel", new() { Timeout = 30_000 });
        var signedOut = await page.TextContentAsync("#who");
        if (newTab)
        {
            page = await context.NewPageAsync();
            await page.GotoAsync(sites.Web + "funnel");
        }

        var sentAgain = new List<IResponse>();
        page.Response += (_, r) =>
        {
            if (r.Status == 307)
            {
                sentAgain.Add(r);
            }
        };
        var started = await StartAsync(page, by);
        var redirect = Assert.Single(sentAgain);
        var headers = await redirect.AllHeadersAsync();
        var noted = by == "htmx" ? await NoteAsync(page) : null;
        var tab = await context.NewPageAsync();
        await tab.GotoAsync(sites.Web + "funnel");
        var again = await StartAsync(tab, "plain");

        Assert.Equal("Guest:g1:42", first);
        Assert.Equal("no one", signedOut);
        Assert.Equal("Guest:g2:42", started);
        Assert.True(by != "htmx" || noted == "noted:g2", noted);
        Assert.Equal("Guest:g2:42", again);
        Assert.Equal(2, sites.Provider.GuestsGranted);
        Assert.Equal(1, sites.SentAgain);
        // The 307 carries the reservation's cookie, whatever answered the failure (WebKit shows no redirect's cookies to the
        // page's listener), and is never stored.
        Assert.True(engine == "webkit" || headers["set-cookie"].Contains(".Levee.Session.", StringComparison.Ordinal), string.Join(", ", headers.Keys));
        Assert.Contains("no-store", headers["cache-control"], StringComparison.Ordinal);
        Assert.EndsWith("levee_reserved=1", headers["location"], StringComparison.Ordinal);
    }

    /// <summary>The first answer's form sent as <paramref name="by"/> says: the answer it ends on, its markup's text alone.</summary>
    private static async Task<string> StartAsync(IPage page, string by)
    {
        if (by == "plain")
        {
            var answer = await page.RunAndWaitForResponseAsync(() => page.ClickAsync("#plain"),
                r => r.Request.IsNavigationRequest && r.Request.Method == "POST" && r.Status != 307, new() { Timeout = 30_000 });
            Assert.Equal(200, answer.Status);
            return Text(await answer.TextAsync());
        }
        await page.ClickAsync("#" + by);
        var shown = await page.WaitForSelectorAsync("#out:not(:empty)", new() { Timeout = 30_000 });
        return Text(await shown!.InnerHTMLAsync());
    }

    /// <summary>htmx's next post on the page, which Levee's antiforgery check holds to the page's token.</summary>
    private static async Task<string> NoteAsync(IPage page)
    {
        await page.ClickAsync("#note");
        var shown = await page.WaitForSelectorAsync("#noted:not(:empty)", new() { Timeout = 30_000 });
        return Text(await shown!.InnerHTMLAsync());
    }

    private static string Text(string html) => WebUtility.HtmlDecode(Tags().Replace(html, "")).Trim();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    private sealed class Running(WebApplication provider, WebApplication web, Provider stub, string webAt, Func<int> sentAgain) : IAsyncDisposable
    {
        public Provider Provider => stub;

        public string Web => webAt;

        /// <summary>How many guest starts the browser sent again (<c>levee_reserved</c>).</summary>
        public int SentAgain => sentAgain();

        public async ValueTask DisposeAsync()
        {
            await web.StopAsync();
            await provider.StopAsync();
            await web.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    /// <summary>The provider and the sample's web, each on a free port, the first answer posting to <paramref name="action"/>.</summary>
    private static async Task<Running> SitesAsync(string action)
    {
        using var certificate = Certificate();
        var stub = new Provider();
        var provider = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        provider.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null))));
        var providerApp = provider.Build();
        stub.Map(providerApp);
        await providerApp.StartAsync(Ct);
        var providerPort = new Uri(providerApp.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        stub.Issuer = $"https://127.0.0.1:{providerPort}/";

        var sample = Repo.Path("tests", "Fixtures", "Levee.Web.Sample");
        var web = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production", ApplicationName = "Levee.Web.Sample", ContentRootPath = sample });
        web.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null))));
        web.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Authority"] = stub.Issuer, ["Identity:ClientId"] = "web", ["Identity:ClientSecret"] = "web-secret",
        });
        web.Services.AddSingleton<IWebSessionStore>(new MemorySessions(TimeProvider.System));
        web.Services.AddLeveeWeb();
        web.Services.AddAppSignIn();
        web.Services.AddAuthentication().AddLeveeSignIn(web.Configuration, o => o.ProviderRevokesRotatedTokens = true);
        web.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
            o.BackchannelHttpHandler = new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator });
        web.Services.AddAuthorization();
        var webApp = web.Build();
        var sentAgain = 0;
        webApp.Use(async (http, next) =>
        {
            if (http.Request.Query.ContainsKey("levee_reserved"))
            {
                Interlocked.Increment(ref sentAgain);
            }
            await next(http);
        });
        webApp.UseAuthentication();
        webApp.UseAuthorization();
        webApp.MapLeveeSignIn();
        webApp.MapLeveeWeb<WebSample.Components.App>();
        var runtime = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(sample, "wwwroot", "dist", ".vite", "manifest.json"), Ct))
            .RootElement.GetProperty("src/main.ts").GetProperty("file").GetString();
        // A funnel's first page: its first answer a plain form, the same form sent by fetch, and by htmx, with a later htmx post.
        webApp.MapGet("/funnel", (HttpContext http, IAntiforgery antiforgery) =>
        {
            var token = antiforgery.GetAndStoreTokens(http).RequestToken;
            var fields = $"""
                <input type="hidden" name="__RequestVerificationToken" value="{token}" />
                <input type="hidden" name="{GuestKey.Field}" value="{Guid.CreateVersion7()}" />
                <input name="answer" value="42" />
                """;
            return Results.Content($$"""
                <!DOCTYPE html><html><head>
                <meta name="levee-antiforgery" content="{{token}}" data-header="RequestVerificationToken" />
                <script type="module" src="/dist/{{runtime}}"></script>
                </head><body>
                <p id="who">{{http.User.LeveeCaller()?.ToString() ?? "no one"}}</p>
                <form id="f" method="post" action="{{action}}">{{fields}}<button id="plain" type="submit">Next</button></form>
                <button id="fetch" type="button">Next by fetch</button>
                <form hx-post="{{action}}" hx-target="#out">{{fields}}<button id="htmx" type="submit">Next by htmx</button></form>
                <button id="note" hx-post="/note" hx-target="#noted">Note</button>
                <div id="out"></div>
                <div id="noted"></div>
                <script>
                  document.getElementById('fetch').onclick = async () => {
                    const r = await fetch('{{action}}', { method: 'POST', body: new FormData(document.getElementById('f')) });
                    document.getElementById('out').innerHTML = r.status === 200 ? await r.text() : 'status ' + r.status;
                  };
                </script>
                </body></html>
                """, "text/html");
        });
        webApp.MapPost("/start", async (HttpContext http) =>
        {
            var started = await http.SignInAsGuestAsync(http.RequestAborted);
            return started.IsSuccess
                ? Results.Text($"{started.Value}:{http.User.FindFirst("sub")?.Value}:{(await http.Request.ReadFormAsync())["answer"]}")
                : LeveeResults.Failure(started.Error!);
        });
        webApp.MapPost("/note", (HttpContext http) => Results.Text($"noted:{http.User.FindFirst("sub")?.Value}"));
        webApp.MapGet("/attempt", () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/land" }, [OpenIdConnectDefaults.AuthenticationScheme]));
        // An app's landing with nothing for the person to be signed in to: signed straight out, back to the funnel.
        webApp.MapGet("/land", (HttpContext http) => http.User.LeveeCaller() is Caller.Person ? LeveeSignIn.SignOut("/funnel") : Results.Redirect("/funnel"));
        await webApp.StartAsync(Ct);
        var webPort = new Uri(webApp.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        return new Running(providerApp, webApp, stub, $"https://localhost:{webPort}/", () => Volatile.Read(ref sentAgain));
    }

    private static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
    }

    /// <summary>
    /// A provider as small as the flow needs: discovery and keys, a person's sign-in by redirect, a guest granted to the web
    /// server-to-server, a guest's merge answered done, revocation, and its end session sending the browser back.
    /// </summary>
    private sealed class Provider
    {
        private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "guests" };
        private readonly ConcurrentDictionary<string, string> _nonces = new();
        private int _guests;
        private int _people;

        private static readonly JsonSerializerOptions Unwritten = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

        public string Issuer { get; set; } = "";

        public int GuestsGranted => Volatile.Read(ref _guests);

        public void Map(WebApplication app)
        {
            app.MapGet("/.well-known/openid-configuration", () => Results.Json(new Dictionary<string, object>
            {
                ["issuer"] = Issuer, ["authorization_endpoint"] = Issuer + "connect/authorize", ["token_endpoint"] = Issuer + "connect/token",
                ["end_session_endpoint"] = Issuer + "connect/endsession", ["revocation_endpoint"] = Issuer + "connect/revoke",
                ["levee_guest_merge_endpoint"] = Issuer + "connect/guest/merge", ["levee_guest_end_endpoint"] = Issuer + "connect/guest/end",
                ["jwks_uri"] = Issuer + ".well-known/jwks", ["response_types_supported"] = new[] { "code" },
                ["subject_types_supported"] = new[] { "public" }, ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            }));
            app.MapGet("/.well-known/jwks", () => Results.Text(
                JsonSerializer.Serialize(new { keys = new[] { JsonWebKeyConverter.ConvertFromRSASecurityKey(_key) } }, Unwritten), "application/json"));
            app.MapGet("/connect/authorize", (HttpContext http) =>
            {
                var query = http.Request.Query;
                var code = Guid.NewGuid().ToString("N");
                _nonces[code] = query["nonce"].ToString();
                return Results.Redirect(query["redirect_uri"] + QueryString.Create([KeyValuePair.Create("state", (string?)query["state"]),
                    KeyValuePair.Create("iss", (string?)Issuer), KeyValuePair.Create("code", (string?)code)]).ToString());
            });
            app.MapPost("/connect/token", async (HttpContext http) =>
            {
                var form = await http.Request.ReadFormAsync();
                if (form["grant_type"] == "urn:levee:params:oauth:grant-type:guest")
                {
                    return Tokens("g" + Interlocked.Increment(ref _guests), new() { ["levee_caller"] = "guest", ["levee_web_guest"] = "web" });
                }
                if (!_nonces.TryRemove(form["code"].ToString(), out var nonce))
                {
                    return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
                }
                return Tokens("p" + Interlocked.Increment(ref _people), new() { ["levee_caller"] = "person", ["nonce"] = nonce });
            });
            app.MapPost("/connect/revoke", () => Results.Ok());
            app.MapPost("/connect/guest/merge", () => Results.Json(new { merged = true }));
            app.MapPost("/connect/guest/end", () => Results.Json(new { ended = true }));
            app.MapGet("/connect/endsession", (HttpContext http) =>
                Results.Redirect(http.Request.Query["post_logout_redirect_uri"] + QueryString.Create("state", http.Request.Query["state"].ToString()).ToString()));
        }

        private IResult Tokens(string subject, Dictionary<string, object> claims)
        {
            var access = "access-" + subject + "-" + Guid.NewGuid().ToString("N");
            claims["sub"] = subject;
            claims["sid"] = "sid-" + subject;
            claims["at_hash"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(access))[..16]);
            var id = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer, Audience = "web", Claims = claims, Expires = DateTime.UtcNow.AddMinutes(10),
                SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
            });
            return Results.Json(new Dictionary<string, object>
            {
                ["access_token"] = access, ["refresh_token"] = "refresh-" + subject, ["id_token"] = id, ["token_type"] = "Bearer", ["expires_in"] = 900,
            });
        }
    }
}
