using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Web.Tests;

/// <summary>
/// Two webs of one app in one browser, as development runs them: both on localhost, where the browser sends each the
/// cookies the other set. Each web's sign-in and antiforgery cookies are its own, so signing into one leaves the other
/// signed in and its form still sends.
/// </summary>
public sealed partial class CookieTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly List<WebApplication> _webs = [];

    /// <summary>localhost's cookies, sent to every web as a browser sends them to every port.</summary>
    private readonly Dictionary<string, string> _localhost = new(StringComparer.Ordinal);

    public async ValueTask DisposeAsync()
    {
        foreach (var web in _webs)
        {
            await web.DisposeAsync();
        }
    }

    private async Task<HttpClient> WebAsync(string name)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = name, EnvironmentName = "Development" });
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
            [".Levee.Antiforgery.Acme.Admin", ".Levee.Antiforgery.Acme.Portal", ".Levee.DevelopmentSignIn.Acme.Admin", ".Levee.DevelopmentSignIn.Acme.Portal"],
            _localhost.Keys.Order(StringComparer.Ordinal));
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
