using System.Net;
using System.Text.Json;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// A web's session over the Host's provider, as Levee.Web keeps it: its tokens refreshed as it goes on, revoked as it signs
/// out, and a guest's started with no page.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>A web, at https://web.test, signing in against the Host at https://localhost through its test server.</summary>
    private static async Task<WebApplication> WebAsync(WebApplication host, TimeSpan recheck)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production", ApplicationName = "Levee.IntegrationTests.Web" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Authority"] = "https://localhost/",
            ["Identity:ClientId"] = "web",
            ["Identity:ClientSecret"] = "web-secret",
        });
        builder.Services.AddAntiforgery();
        builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration, o => o.Recheck = recheck);
        builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o => o.BackchannelHttpHandler = host.GetTestServer().CreateHandler());
        builder.Services.AddAuthorization();
        var web = builder.Build();
        web.UseAuthentication();
        web.UseAuthorization();
        web.MapLeveeSignIn();
        web.MapGet("/me", async (HttpContext http, CancellationToken ct) => Results.Text(await http.GetTokenAsync("access_token") ?? "")).RequireAuthorization();
        web.MapGet("/guest", (HttpContext http) => http.SignInAsGuestAsync("/me"));
        web.MapGet("/form", (HttpContext http, IAntiforgery antiforgery) => Results.Text(antiforgery.GetAndStoreTokens(http).RequestToken!));
        await web.StartAsync(Ct);
        return web;
    }

    [System.Text.RegularExpressions.GeneratedRegex("<form name=\"form\" method=\"post\" action=\"([^\"]+)\">(.*?)</form>", System.Text.RegularExpressions.RegexOptions.Singleline)]
    private static partial System.Text.RegularExpressions.Regex FormPost();

    [System.Text.RegularExpressions.GeneratedRegex("<input type=\"hidden\" name=\"([^\"]+)\" value=\"([^\"]*)\"")]
    private static partial System.Text.RegularExpressions.Regex Field();

    /// <summary>A browser across the two sites: each request to the server its host names, one cookie jar, redirects followed.</summary>
    private sealed class TwoSites(WebApplication host, WebApplication web) : DelegatingHandler(new Cookies(new Router(host, web)))
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            for (var hops = 0; hops < 10; hops++)
            {
                if (response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found or HttpStatusCode.SeeOther && response.Headers.Location is { } location)
                {
                    var next = location.IsAbsoluteUri ? location : new Uri(response.RequestMessage?.RequestUri ?? request.RequestUri!, location);
                    response.Dispose();
                    response = await base.SendAsync(new HttpRequestMessage(HttpMethod.Get, next), cancellationToken);
                    continue;
                }
                // The provider's answer as a form the page posts back at once (response_mode=form_post), as a browser's script does.
                var html = response.Content.Headers.ContentType?.MediaType == "text/html" ? await response.Content.ReadAsStringAsync(cancellationToken) : "";
                if (FormPost().Match(html) is not { Success: true } form)
                {
                    return response;
                }
                var fields = Field().Matches(form.Groups[2].Value).Select(m => KeyValuePair.Create(m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value)));
                response.Dispose();
                response = await base.SendAsync(new HttpRequestMessage(HttpMethod.Post, WebUtility.HtmlDecode(form.Groups[1].Value)) { Content = new FormUrlEncodedContent(fields) },
                    cancellationToken);
            }
            return response;
        }

        private sealed class Router(WebApplication host, WebApplication web) : HttpMessageHandler
        {
            private readonly HttpMessageInvoker _host = new(host.GetTestServer().CreateHandler());
            private readonly HttpMessageInvoker _web = new(web.GetTestServer().CreateHandler());

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                (request.RequestUri!.Host == "web.test" ? _web : _host).SendAsync(request, cancellationToken);
        }
    }

    private static async Task<string> AccessAsync(HttpClient browser) => await browser.GetStringAsync("https://web.test/me", Ct);

    [Fact]
    public async Task A_webs_session_refreshes_its_token_and_revokes_it_as_it_signs_out()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        await using var web = await WebAsync(host, recheck: TimeSpan.Zero);
        using var browser = new HttpClient(new TwoSites(host, web));
        using var api = Client(host);

        using var started = await browser.GetAsync("https://web.test/guest", Ct);
        var first = await AccessAsync(browser);
        var second = await AccessAsync(browser);
        var who = await SendAsync(api, "identity.whoami", new { }, second);
        var token = await browser.GetStringAsync("https://web.test/form", Ct);
        using var signOut = new HttpRequestMessage(HttpMethod.Post, "https://web.test" + LeveeSignIn.SignOutPath)
        {
            Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token)]),
        };
        using var signedOut = await browser.SendAsync(signOut, Ct);
        using var after = await browser.GetAsync("https://web.test/me", Ct);

        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.NotEqual(first, second);
        Assert.Equal("Visitor", who.Body.GetProperty("kind").GetString());
        // The session's authorization is revoked at the provider, so no refresh of it holds; its access token lives out its lifetime.
        var subject = who.Body.GetProperty("subject").GetString();
        await using var owner = new Npgsql.NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var valid = new Npgsql.NpgsqlCommand($"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{subject}' and \"Status\" = 'valid'", owner);
        Assert.Equal(0L, await valid.ExecuteScalarAsync(Ct));
        Assert.NotEqual("https://web.test/me", after.RequestMessage!.RequestUri!.ToString());
    }

    [Fact]
    public async Task A_sign_out_another_site_posts_is_refused()
    {
        var db = await DatabaseAsync();
        await using var host = await HostAsync(db, Guests);
        await using var web = await WebAsync(host, recheck: TimeSpan.FromMinutes(5));
        using var browser = new HttpClient(new TwoSites(host, web));
        await browser.GetAsync("https://web.test/guest", Ct);

        using var forged = await browser.PostAsync("https://web.test" + LeveeSignIn.SignOutPath, new FormUrlEncodedContent([]), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.NotEqual("", await AccessAsync(browser));
    }
}
