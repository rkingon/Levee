using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Playwright;

namespace Levee.Web.Tests.Browser;

/// <summary>
/// A web's sign-in in Chromium, Firefox and WebKit, every hop a redirect the browser follows, against a provider served beside
/// it: Development over http, the provider at another localhost port, and production's https across two sites, the
/// correlation and nonce cookies kept by the browser's own policy, not copied by hand.
/// </summary>
public sealed class SignInHopTests(Browsers browsers) : IClassFixture<Browsers>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, bool> Sites { get; } = new()
    {
        { "chromium", false }, { "firefox", false }, { "webkit", false },
        { "chromium", true }, { "firefox", true }, { "webkit", true },
    };

    [Theory, MemberData(nameof(Sites))]
    public async Task A_sign_in_is_redirects_the_browser_follows_back_to_the_web_signed_in(string engine, bool https)
    {
        await using var sites = await SitesAsync(https);
        await using var context = await (await browsers.LaunchAsync(engine)).NewContextAsync(new() { IgnoreHTTPSErrors = true });
        var page = await context.NewPageAsync();
        var callbacks = new ConcurrentQueue<IRequest>();
        page.Request += (_, request) =>
        {
            if (request.Url.Contains("/signin-oidc", StringComparison.Ordinal))
            {
                callbacks.Enqueue(request);
            }
        };

        // A browser with no cookie of the web's takes the sign-in's one step of the web's own first: the page it lands on is the one
        // the callback sends it back to.
        var answered = await page.RunAndWaitForResponseAsync(() => page.GotoAsync(sites.Web + "me"),
            r => r.Request.IsNavigationRequest && r.Request.RedirectedFrom?.Url.Contains("/signin-oidc", StringComparison.Ordinal) == true, new() { Timeout = 30_000 });
        await page.WaitForLoadStateAsync(LoadState.Load, new() { Timeout = 30_000 });

        Assert.Equal("ada", await page.TextContentAsync("body", new() { Timeout = 30_000 }));
        Assert.Equal(200, answered!.Status);
        var callback = Assert.Single(callbacks);
        Assert.Equal("GET", callback.Method);
        Assert.Contains("iss=", new Uri(callback.Url).Query, StringComparison.Ordinal);
        // The provider was asked by a redirect, and answered by one: no page of its own posted the answer.
        Assert.DoesNotContain(sites.Provider.Asked, a => a.StartsWith("POST /connect/authorize", StringComparison.Ordinal));
    }

    [Theory, MemberData(nameof(Sites))]
    public async Task A_sign_in_the_provider_refuses_comes_back_by_a_redirect_to_the_page_that_starts_it_again(string engine, bool https)
    {
        await using var sites = await SitesAsync(https, refuse: true);
        await using var context = await (await browsers.LaunchAsync(engine)).NewContextAsync(new() { IgnoreHTTPSErrors = true });
        var page = await context.NewPageAsync();

        var answered = await page.RunAndWaitForResponseAsync(() => page.GotoAsync(sites.Web + "me?tab=2"),
            r => r.Request.IsNavigationRequest && r.Url.Contains("/signin-oidc", StringComparison.Ordinal), new() { Timeout = 30_000 });
        await page.WaitForLoadStateAsync(LoadState.Load, new() { Timeout = 30_000 });

        Assert.Equal(400, answered.Status);
        Assert.Equal("Sign-in didn't finish", await page.TextContentAsync("h1", new() { Timeout = 30_000 }));
        Assert.Equal("/me?tab=2", await page.GetAttributeAsync("a", "href", new() { Timeout = 30_000 }));
    }

    private sealed class Running(WebApplication provider, WebApplication web, Stub stub, string providerAt, string webAt) : IAsyncDisposable
    {
        public Stub Provider => stub;

        public string ProviderAt => providerAt;

        public string Web => webAt;

        public async ValueTask DisposeAsync()
        {
            await web.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    /// <summary>
    /// The provider and the web, each on a free port: over http, both at <c>localhost</c> in Development; over https, the web
    /// at <c>localhost</c> and the provider at <c>127.0.0.1</c>, two sites, in Production.
    /// </summary>
    private static async Task<Running> SitesAsync(bool https, bool refuse = false)
    {
        using var certificate = https ? Certificate() : null;
        var stub = new Stub(refuse);
        var provider = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        provider.WebHost.UseKestrel(k => k.Listen(https ? IPAddress.Loopback : IPAddress.Loopback, 0, l =>
        {
            if (certificate is not null)
            {
                l.UseHttps(X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null));
            }
        }));
        var providerApp = provider.Build();
        stub.Map(providerApp);
        await providerApp.StartAsync(Ct);
        var providerPort = new Uri(providerApp.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        var providerAt = https ? $"https://127.0.0.1:{providerPort}/" : $"http://localhost:{providerPort}/";
        stub.Issuer = providerAt;

        var web = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = https ? "Production" : "Development", ApplicationName = "Levee.Web.Tests.Hops" });
        web.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, 0, l =>
        {
            if (certificate is not null)
            {
                l.UseHttps(X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null));
            }
        }));
        web.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Authority"] = providerAt, ["Identity:ClientId"] = "web", ["Identity:ClientSecret"] = "web-secret",
        });
        web.Services.AddSingleton<IWebSessionStore>(new MemorySessions(TimeProvider.System));
        web.Services.AddAppSignIn();
        web.Services.AddAuthentication().AddLeveeSignIn(web.Configuration, o => o.ProviderRevokesRotatedTokens = true);
        // The provider's test certificate, trusted for the web's own calls to it as a deployment's CA would be.
        web.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
            o.BackchannelHttpHandler = new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator });
        web.Services.AddAuthorization();
        var webApp = web.Build();
        webApp.UseAuthentication();
        webApp.UseAuthorization();
        webApp.MapLeveeSignIn();
        webApp.MapGet("/me", (HttpContext http) => Results.Text(http.User.FindFirst("sub")?.Value ?? "")).RequireAuthorization();
        await webApp.StartAsync(Ct);
        var webPort = new Uri(webApp.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        return new Running(providerApp, webApp, stub, providerAt, $"{(https ? "https" : "http")}://localhost:{webPort}/");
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
    /// A provider as small as a sign-in needs: its discovery document and keys, an authorization answered by a redirect
    /// (<c>code</c>, <c>state</c>, <c>iss</c>), or a refusal, and the code redeemed for an identity token carrying the nonce.
    /// </summary>
    internal sealed class Stub(bool refuse)
    {
        private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "hops" };
        private readonly ConcurrentDictionary<string, string> _nonces = new();

        private static readonly System.Text.Json.JsonSerializerOptions Unwritten = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

        public string Issuer { get; set; } = "";

        public ConcurrentQueue<string> Asked { get; } = new();

        public void Map(WebApplication app)
        {
            app.Use((http, next) =>
            {
                Asked.Enqueue($"{http.Request.Method} {http.Request.Path}");
                return next(http);
            });
            app.MapGet("/.well-known/openid-configuration", () => Results.Json(new Dictionary<string, object>
            {
                ["issuer"] = Issuer, ["authorization_endpoint"] = Issuer + "connect/authorize", ["token_endpoint"] = Issuer + "connect/token",
                ["jwks_uri"] = Issuer + ".well-known/jwks", ["response_types_supported"] = new[] { "code" },
                ["subject_types_supported"] = new[] { "public" }, ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            }));
            app.MapGet("/.well-known/jwks", () => Results.Text(
                System.Text.Json.JsonSerializer.Serialize(new { keys = new[] { JsonWebKeyConverter.ConvertFromRSASecurityKey(_key) } }, Unwritten), "application/json"));
            app.MapGet("/connect/authorize", (HttpContext http) =>
            {
                var query = http.Request.Query;
                var back = QueryString.Create([KeyValuePair.Create("state", (string?)query["state"]), KeyValuePair.Create("iss", (string?)Issuer)]);
                if (refuse)
                {
                    return Results.Redirect(query["redirect_uri"] + back.Add("error", "access_denied").ToString());
                }
                var code = Guid.NewGuid().ToString("N");
                _nonces[code] = query["nonce"].ToString();
                return Results.Redirect(query["redirect_uri"] + back.Add("code", code).ToString());
            });
            app.MapPost("/connect/token", async (HttpContext http) =>
            {
                var form = await http.Request.ReadFormAsync();
                if (!_nonces.TryRemove(form["code"].ToString(), out var nonce))
                {
                    return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
                }
                const string access = "the-access-token";
                var id = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                {
                    Issuer = Issuer,
                    Audience = "web",
                    Claims = new Dictionary<string, object>
                    {
                        ["sub"] = "ada", ["nonce"] = nonce, ["levee_caller"] = "person", ["sid"] = "s1",
                        ["at_hash"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(access))[..16]),
                    },
                    Expires = DateTime.UtcNow.AddMinutes(10),
                    SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
                });
                return Results.Json(new Dictionary<string, object>
                {
                    ["access_token"] = access, ["refresh_token"] = "the-refresh-token", ["id_token"] = id, ["token_type"] = "Bearer", ["expires_in"] = 900,
                });
            });
        }
    }
}
