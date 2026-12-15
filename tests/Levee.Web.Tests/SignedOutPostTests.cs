using System.Net;
using System.Text;
using Levee.Testing;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Levee.Web.Tests;

/// <summary>
/// A form posted by someone signed out, whose operation needs a caller: the browser is sent to the web's sign-in and back to
/// the page it was on, through Development's sign-in and Levee.Identity's alike, under a path base too; never reloaded to the
/// same form, empty.
/// </summary>
public sealed class SignedOutPostTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WebApplication? _web;

    public async ValueTask DisposeAsync()
    {
        if (_web is not null)
        {
            await _web.DisposeAsync();
        }
    }

    private async Task<HttpClient> WebAsync(bool development, string? pathBase = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ApplicationName = "Levee.Web.Tests.SignedOutPost" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAppSignIn();
        builder.Services.AddLeveeWeb(o => o.RunVite = false);
        if (development)
        {
            builder.Services.AddAuthentication().AddLeveeDevelopmentSignIn(new DevelopmentSignInField("sub", "Subject"));
        }
        else
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:Authority"] = "https://identity.test/",
                ["Identity:ClientId"] = "web",
                ["Identity:ClientSecret"] = "web-secret",
            });
            builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration);
            builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o => o.Configuration = new OpenIdConnectConfiguration
            {
                Issuer = "https://identity.test/",
                AuthorizationEndpoint = "https://identity.test/connect/authorize",
                TokenEndpoint = "https://identity.test/connect/token",
            });
        }
        builder.Services.AddAuthorization();
        var web = builder.Build();
        if (pathBase is not null)
        {
            web.UsePathBase(pathBase);
        }
        web.UseAuthentication();
        web.UseAuthorization();
        if (development)
        {
            web.MapLeveeDevelopmentSignIn();
        }
        else
        {
            web.MapLeveeSignIn();
        }
        // A post fragment whose operation the platform refused: no caller.
        web.MapPost("/notes", () => LeveeResults.Failure(Error.Unauthenticated("'member' needs a caller who's signed in: sign in first.")));
        await web.StartAsync(Ct);
        _web = web;
        return web.GetTestClient();
    }

    private static HttpRequestMessage Posted(string path, string page, string? cookie = null)
    {
        var post = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent("text=Hello", Encoding.UTF8, "application/x-www-form-urlencoded") };
        post.Headers.Add("HX-Request", "true");
        post.Headers.Add("HX-Current-URL", $"http://localhost{page}");
        if (cookie is not null)
        {
            post.Headers.Add("Cookie", cookie);
        }
        return post;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/portal")]
    public async Task Signed_out_a_post_goes_to_developments_sign_in_and_back_to_its_page(string? pathBase)
    {
        var web = await WebAsync(development: true, pathBase);

        using var refused = await web.SendAsync(Posted($"{pathBase}/notes", $"{pathBase}/notes/new"), Ct);
        var signIn = Assert.Single(refused.Headers.GetValues("HX-Redirect"));
        using var form = await web.GetAsync(signIn, Ct);
        var page = await form.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.False(refused.Headers.Contains("HX-Refresh"));
        Assert.Equal($"{pathBase}/sign-in?returnUrl={Uri.EscapeDataString($"{pathBase}/notes/new")}", signIn);
        Assert.Equal(HttpStatusCode.OK, form.StatusCode);
        Assert.Contains($"""action="{pathBase}/sign-in"><input""", page, StringComparison.Ordinal);
        Assert.Contains($"name=\"returnUrl\" value=\"{pathBase}/notes/new\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signed_out_a_post_goes_to_the_identity_providers_sign_in_and_back_to_its_page()
    {
        var web = await WebAsync(development: false);

        using var refused = await web.SendAsync(Posted("/notes", "/notes/new"), Ct);
        var signIn = Assert.Single(refused.Headers.GetValues("HX-Redirect"));
        // A browser presenting no cookie at all takes the sign-in's one step of the web's own first, as its refresh does.
        using var step = await web.GetAsync(signIn, Ct);
        var continued = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(await step.Content.ReadAsStringAsync(Ct), "content=\"0;url=([^\"]+)\"").Groups[1].Value);
        using var again = new HttpRequestMessage(HttpMethod.Get, continued);
        again.Headers.Add("Cookie", string.Join("; ", step.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
        using var challenged = await web.SendAsync(again, Ct);

        Assert.Equal("/sign-in?returnUrl=%2Fnotes%2Fnew", signIn);
        Assert.StartsWith("/sign-in/continue?state=", continued, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, challenged.StatusCode);
        Assert.StartsWith("https://identity.test/connect/authorize?", challenged.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signed_in_a_post_the_platform_refuses_as_no_one_reloads_the_page_for_the_sessions_own_sign_in()
    {
        var web = await WebAsync(development: false);
        var session = await LeveeWebSession.CookieAsync(_web!.Services, "the-callers-token", ("sub", "ada"), ("levee_caller", "person"));

        using var refused = await web.SendAsync(Posted("/notes", "/notes/new", session), Ct);

        Assert.Equal("true", Assert.Single(refused.Headers.GetValues("HX-Refresh")));
        Assert.False(refused.Headers.Contains("HX-Redirect"));
    }
}
