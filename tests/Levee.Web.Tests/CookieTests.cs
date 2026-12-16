using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Web.Tests;

/// <summary>
/// Two webs of one app in one browser, as development runs them: both on localhost, where the browser sends each the
/// cookies the other set. Each web's sign-in and antiforgery cookies are its own, so signing into one leaves the other
/// signed in and its form still sends. So are two checkouts' of one web, in Development.
/// </summary>
public sealed partial class CookieTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly List<WebApplication> _webs = [];

    /// <summary>localhost's cookies, sent to every web as a browser sends them to every port.</summary>
    private readonly Dictionary<string, string> _localhost = new(StringComparer.Ordinal);

    private readonly List<string> _checkouts = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var web in _webs)
        {
            await web.DisposeAsync();
        }
        foreach (var checkout in _checkouts)
        {
            Directory.Delete(checkout, recursive: true);
        }
    }

    /// <summary>A checkout of the web: its own directory, so its own content root and key ring.</summary>
    private string Checkout()
    {
        var checkout = Directory.CreateTempSubdirectory("levee-checkout-").FullName;
        _checkouts.Add(checkout);
        return checkout;
    }

    private async Task<HttpClient> WebAsync(string name, string? checkout = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = name, EnvironmentName = "Development", ContentRootPath = checkout });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAppSignIn();
        builder.Services.AddLeveeWeb();
        builder.Services.AddAuthentication().AddLeveeDevelopmentSignIn(new("sub", "Subject"), new("tenant", "Tenant"));
        var web = builder.Build();
        _webs.Add(web);
        web.UseAuthentication();
        web.UseAntiforgery();
        web.Use(LeveeAntiforgery.Validate);
        web.MapLeveeDevelopmentSignIn();
        await web.StartAsync(Ct);
        return web.GetTestClient();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient web, HttpRequestMessage request)
    {
        if (_localhost.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", _localhost.Select(c => $"{c.Key}={c.Value}")));
        }
        var response = await web.SendAsync(request, Ct);
        foreach (var cookie in response.Headers.TryGetValues("Set-Cookie", out var set) ? set : [])
        {
            var (pair, name) = (cookie.Split(';')[0], cookie[..cookie.IndexOf('=', StringComparison.Ordinal)]);
            _localhost[name] = pair[(name.Length + 1)..];
        }
        return response;
    }

    private async Task<string> FormAsync(HttpClient web)
    {
        using var form = await SendAsync(web, new HttpRequestMessage(HttpMethod.Get, "/sign-in"));
        return await form.Content.ReadAsStringAsync(Ct);
    }

    private async Task<HttpStatusCode> SignInAsync(HttpClient web, string subject)
    {
        var token = Token().Match(await FormAsync(web)).Groups[1].Value;
        using var signedIn = await SendAsync(web, new HttpRequestMessage(HttpMethod.Post, "/sign-in")
        {
            Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("sub", subject), new("tenant", "acme")]),
        });
        return signedIn.StatusCode;
    }

    [GeneratedRegex("""name="__RequestVerificationToken" value="([^"]+)" """)]
    private static partial Regex Token();

    /// <summary>A cookie name's checkout: eight characters of base64url, last.</summary>
    [GeneratedRegex("""\.[A-Za-z0-9_-]{8}$""")]
    private static partial Regex Suffixed();

    [Fact]
    public async Task Two_webs_on_localhost_keep_their_own_sign_in_and_antiforgery_cookies()
    {
        var admin = await WebAsync("Acme.Admin");
        var portal = await WebAsync("Acme.Portal");

        Assert.Equal(HttpStatusCode.Redirect, await SignInAsync(portal, "bob"));
        Assert.Equal(HttpStatusCode.Redirect, await SignInAsync(admin, "ada"));

        Assert.Contains("Signed in as bob", await FormAsync(portal), StringComparison.Ordinal);
        Assert.Contains("Signed in as ada", await FormAsync(admin), StringComparison.Ordinal);
        // The form the portal rendered before the admin's sign-in still sends: its token is checked against its own cookie.
        Assert.Equal(HttpStatusCode.Redirect, await SignInAsync(portal, "bob"));
        Assert.Equal(
            [".Levee.Antiforgery.Acme.Admin.", ".Levee.Antiforgery.Acme.Portal.", ".Levee.DevelopmentSignIn.Acme.Admin.", ".Levee.DevelopmentSignIn.Acme.Portal."],
            _localhost.Keys.Order(StringComparer.Ordinal).Select(k => Suffixed().Replace(k, ".")));
    }

    [Fact]
    public async Task Two_checkouts_of_one_web_on_localhost_keep_their_own_sign_in_and_antiforgery_cookies()
    {
        var first = await WebAsync("Acme.Admin", Checkout());
        var second = await WebAsync("Acme.Admin", Checkout());

        Assert.Equal(HttpStatusCode.Redirect, await SignInAsync(first, "ada"));
        var rendered = Token().Match(await FormAsync(first)).Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, await SignInAsync(second, "bob"));

        Assert.Contains("Signed in as ada", await FormAsync(first), StringComparison.Ordinal);
        Assert.Contains("Signed in as bob", await FormAsync(second), StringComparison.Ordinal);
        // The form the first rendered before the second's sign-in still sends: its token is checked against its own cookie.
        using var sent = await SendAsync(first, new HttpRequestMessage(HttpMethod.Post, "/sign-in")
        {
            Content = new FormUrlEncodedContent([new("__RequestVerificationToken", rendered), new("sub", "ada"), new("tenant", "acme")]),
        });
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.Equal(4, _localhost.Count);
    }

    [Fact]
    public async Task A_checkouts_web_neither_opens_nor_clears_the_session_credential_another_checkout_of_it_set_on_localhost()
    {
        var first = await SessionWebAsync(Checkout());
        var second = await SessionWebAsync(Checkout());
        var (ours, theirs) = (Credential(first), Credential(second));
        using var client = first.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", $"{ours}=unreadable; {theirs}=unreadable");

        using var answered = await client.SendAsync(request, Ct);
        var cleared = answered.Headers.TryGetValues("Set-Cookie", out var set) ? set.Select(c => c[..c.IndexOf('=', StringComparison.Ordinal)]).ToList() : [];

        // Its own it can't open is cleared, as always; the other checkout's is left to it.
        Assert.Contains(ours, cleared);
        Assert.DoesNotContain(theirs, cleared);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Outside_development_a_webs_cookie_is_named_for_the_web_alone(string environment)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Acme.Admin", EnvironmentName = environment, ContentRootPath = Checkout() });

        Assert.Equal(".Levee.Session.Acme.Admin", LeveeCookies.Name(LeveeCookies.Session, builder.Environment));
    }

    /// <summary>A credential cookie's name of <paramref name="web"/>'s: its prefix and a label.</summary>
    private static string Credential(WebApplication web) =>
        LeveeCookies.Name(LeveeCookies.Session, web.Services.GetRequiredService<IHostEnvironment>()) + ".AAAAAAAAAAAA";

    /// <summary>A provider that answers its discovery document and nothing else.</summary>
    private sealed class Discovery : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"issuer":"https://identity.test/","authorization_endpoint":"https://identity.test/connect/authorize","token_endpoint":"https://identity.test/connect/token","jwks_uri":"https://identity.test/.well-known/jwks"}""",
                System.Text.Encoding.UTF8, "application/json"),
        });
    }

    private async Task<WebApplication> SessionWebAsync(string checkout)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Acme.Admin", EnvironmentName = "Development", ContentRootPath = checkout });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Authority"] = "https://identity.test/", ["Identity:ClientId"] = "web", ["Identity:ClientSecret"] = "web-secret",
        });
        builder.Services.AddSingleton<IWebSessionStore>(new MemorySessions(TimeProvider.System));
        builder.Services.AddAppSignIn();
        builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration, o => o.ProviderRevokesRotatedTokens = true);
        builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o => o.Backchannel = new HttpClient(new Discovery()));
        builder.Services.AddAuthorization();
        var web = builder.Build();
        _webs.Add(web);
        web.UseAuthentication();
        web.MapLeveeSignIn();
        web.MapGet("/", () => "page");
        await web.StartAsync(Ct);
        return web;
    }

    [Fact]
    public async Task Developments_sign_in_page_posts_its_own_token_and_one_that_isnt_its_browsers_is_refused()
    {
        var web = await WebAsync("Acme.Admin");
        var token = Token().Match(await FormAsync(web)).Groups[1].Value;

        using var forged = await SendAsync(web, new HttpRequestMessage(HttpMethod.Post, "/sign-in")
        {
            Content = new FormUrlEncodedContent([new("__RequestVerificationToken", "not-this-browsers"), new("sub", "ada")]),
        });
        using var nobody = await SendAsync(web, new HttpRequestMessage(HttpMethod.Post, "/sign-in")
        {
            Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("sub", " "), new("returnUrl", "/notes")]),
        });
        var again = await nobody.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nobody.StatusCode);
        Assert.Contains("<p role=\"alert\">Say who you are (Subject, Tenant)", again, StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/notes\"", again, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Acme.Admin", ".Levee.Antiforgery.Acme.Admin")]
    [InlineData("Acme Admin+", ".Levee.Antiforgery.Acme-Admin-")]
    public void A_webs_cookie_is_named_for_it_in_what_a_cookie_name_may_hold(string web, string named) =>
        Assert.Equal(named, LeveeCookies.Name(LeveeCookies.Antiforgery, web));

    [Fact]
    public void A_web_that_names_its_own_antiforgery_cookie_keeps_it()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Acme.Admin", EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAppSignIn();
        builder.Services.AddLeveeWeb();
        builder.Services.AddAntiforgery(o => o.Cookie.Name = "admin-xsrf");
        using var web = builder.Build();

        Assert.Equal("admin-xsrf", web.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name);
    }
}
