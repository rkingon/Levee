using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Examples.Host;
using Levee.Identity;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Examples.Tests;

/// <summary>
/// A member's Drive consent under a path base, for a tenant whose name the browser escapes (<c>a#b</c>, sent as <c>a%23b</c>):
/// the form it begins from and the page it comes back to are that one segment again, never cut at a fragment.
/// </summary>
public sealed partial class DriveConsentTests : IAsyncDisposable
{
    private const string Mount = "/app";

    private static readonly Guid Connection = Guid.Parse("0193b6a2-5c4e-7d1f-9a3b-2c4d5e6f7a8b");

    private static readonly string Page = $"{Mount}/a%23b/drive/{Connection}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("examples-consent-keys");

    public ValueTask DisposeAsync()
    {
        _keys.Delete(recursive: true);
        return ValueTask.CompletedTask;
    }

    [GeneratedRegex("""<form method="post" action="([^"]*)">""")]
    private static partial Regex Action();

    [GeneratedRegex("""<a href="([^"]*)"[^>]*>Back</a>""")]
    private static partial Regex Back();

    [Fact]
    public async Task A_Hosts_form_posts_to_and_its_consent_comes_back_to_the_tenants_own_segment_under_its_mount()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAntiforgery().AddAuthorization()
            .AddAuthentication().AddScheme<AuthenticationSchemeOptions, BrowserSession>(LeveeIdentitySession.Scheme, null);
        builder.AddConsentRefusedPage();
        await using var host = builder.Build();
        host.UsePathBase(Mount);
        host.UseRouting();
        host.UseAuthorization();
        host.MapDriveConsent();
        await host.StartAsync(Ct);
        using var browser = host.GetTestClient();

        var form = await FormPageAsync(browser, Page);
        var action = WebUtility.HtmlDecode(Action().Match(form).Groups[1].Value);
        // A form whose token isn't there is refused before anything is begun, and its page links back to where it began.
        using var refused = await Post(browser, action);
        var back = WebUtility.HtmlDecode(Back().Match(await refused.Content.ReadAsStringAsync(Ct)).Groups[1].Value);
        var again = await FormPageAsync(browser, back);

        Assert.Equal(Page, action);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(Page, back);
        Assert.Equal(action, WebUtility.HtmlDecode(Action().Match(again).Groups[1].Value));
    }

    [GeneratedRegex("""url=([^"]*)" """)]
    private static partial Regex Refresh();

    /// <summary>The form's page, its one same-site step taken as a browser holding no antiforgery cookie takes it.</summary>
    private static async Task<string> FormPageAsync(HttpClient browser, string address)
    {
        using var step = await browser.GetAsync(address, Ct);
        var nonce = step.Headers.GetValues("Set-Cookie").Single(c => c.Contains("ConsentStep", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Get, WebUtility.HtmlDecode(Refresh().Match(await step.Content.ReadAsStringAsync(Ct)).Groups[1].Value));
        request.Headers.Add("Cookie", nonce);
        using var page = await browser.SendAsync(request, Ct);
        return await page.Content.ReadAsStringAsync(Ct);
    }

    [Fact]
    public async Task A_webs_consent_comes_back_to_the_tenants_own_segment_under_its_mount()
    {
        await using var web = Web();
        using var browser = web.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // No one signed in: nothing begun, and the page links back to the form's own address.
        using var refused = await Post(browser, Page);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(Page, WebUtility.HtmlDecode(Back().Match(await refused.Content.ReadAsStringAsync(Ct)).Groups[1].Value));
    }

    private static async Task<HttpResponseMessage> Post(HttpClient browser, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent([]) };
        request.Headers.Accept.ParseAdd("text/html");
        return await browser.SendAsync(request, Ct);
    }

    /// <summary>The docs' web, mounted beneath <see cref="Mount"/>; nothing it's asked here reaches its platform or provider.</summary>
    private WebApplicationFactory<Examples.Web.Components.App> Web()
    {
        var certificate = Path.Combine(_keys.FullName, "keys.pfx");
        using (var rsa = RSA.Create(2048))
        {
            var request = new CertificateRequest("CN=examples-consent-keys", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            File.WriteAllBytes(certificate, made.Export(X509ContentType.Pkcs12, "keys"));
        }
        return new WebApplicationFactory<Examples.Web.Components.App>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Development");
            web.UseSetting("Identity:Authority", "https://localhost:5443/").UseSetting("Identity:ClientId", "portal").UseSetting("Identity:ClientSecret", "unused");
            web.UseSetting("Levee:Platform", "https://localhost:5443/");
            web.UseSetting("Keys:Directory", _keys.FullName).UseSetting("Keys:Certificate", certificate).UseSetting("Keys:Password", "keys");
            web.ConfigureTestServices(services =>
            {
                services.Configure<LeveeWebOptions>(o => o.RunVite = false);
                services.AddSingleton<IStartupFilter, Mounted>();
            });
        });
    }

    private sealed class Mounted : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.UsePathBase(Mount);
            next(app);
        };
    }

    /// <summary>A browser's session, signed in as Identity's would be.</summary>
    private sealed class BrowserSession(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "ada"), new Claim("sid", "sign-in-1")], Scheme.Name)), Scheme.Name)));
    }
}
