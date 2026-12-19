using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Net.Http.Headers;

namespace Levee.Web.Tests;

/// <summary>
/// A web's guest made server-to-server, against a provider faked at its token endpoint: the ticket written only from an answer
/// that holds, the same request forwarding its token, what the app shows when there's none; and an endpoint's sign-out.
/// </summary>
public sealed partial class SignInTests
{
    private static readonly RsaSecurityKey Signing = new(RSA.Create(2048)) { KeyId = "test" };

    /// <summary>The provider's answer to the guest grant: an identity token naming a guest, signed, its <c>at_hash</c> the access token's.</summary>
    private static HttpResponseMessage GuestAnswer(string access = "guest-access", string? refresh = "guest-refresh", string caller = "guest",
        string audience = "web", string? atHashOf = null, bool sid = true, string? web = "web", object? expiresIn = null, string subject = "g1", string? nonce = null,
        string? firstParty = null)
    {
        var claims = new Dictionary<string, object> { ["sub"] = subject, ["levee_caller"] = caller, ["at_hash"] = AtHash(atHashOf ?? access) };
        if (firstParty is not null)
        {
            claims["levee_first_party"] = firstParty;
        }
        if (nonce is not null)
        {
            claims["nonce"] = nonce;
        }
        if (web is not null)
        {
            claims["levee_web_guest"] = web;
        }
        if (sid)
        {
            claims["sid"] = "s1";
        }
        var id = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "https://identity.test/",
            Audience = audience,
            Claims = claims,
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(Signing, SecurityAlgorithms.RsaSha256),
        });
        var body = new Dictionary<string, object> { ["access_token"] = access, ["id_token"] = id, ["token_type"] = "Bearer", ["expires_in"] = expiresIn ?? 900 };
        if (refresh is not null)
        {
            body["refresh_token"] = refresh;
        }
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }

    private static string AtHash(string token) => Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(token))[..16]);

    private static HttpResponseMessage Answered(HttpStatusCode status, string error, int? retryAfter = null)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent($$"""{"error":"{{error}}"}""", Encoding.UTF8, "application/json") };
        if (retryAfter is { } seconds)
        {
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
        }
        return response;
    }

    private static string? SessionCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var set)
            ? SetCookieHeaderValue.ParseList([.. set]).FirstOrDefault(c => c.Name.Value!.StartsWith(".Levee.Session", StringComparison.Ordinal) && c.Value.Length > 0) is { } cookie
                ? $"{cookie.Name}={cookie.Value}"
                : null
            : null;

    [Fact]
    public async Task A_guest_is_made_server_to_server_and_the_same_request_forwards_its_token()
    {
        _provider = _ => Task.FromResult(GuestAnswer());
        await WebAsync();

        using var started = await SendAsync("/start", cookie: null, method: HttpMethod.Post);
        var cookie = SessionCookie(started);
        using var again = await SendAsync("/start", cookie, method: HttpMethod.Post);
        using var caller = await SendAsync("/caller", cookie);

        Assert.Equal("Guest:guest-access", await started.Content.ReadAsStringAsync(Ct));
        Assert.Null(started.Headers.Location);
        Assert.NotNull(cookie);
        // The grant, asked once: who is signed in already is who they are.
        var asked = Assert.Single(Asked);
        Assert.Contains("grant_type=urn%3Alevee%3Aparams%3Aoauth%3Agrant-type%3Aguest", asked, StringComparison.Ordinal);
        Assert.Contains("scope=openid+offline_access", asked, StringComparison.Ordinal);
        Assert.Equal("Guest:guest-access", await again.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Guest", await caller.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_sign_in_carrying_the_webs_guest_asks_the_provider_afresh_and_one_carrying_none_doesnt()
    {
        _provider = _ => Task.FromResult(GuestAnswer());
        await WebAsync();
        using var started = await SendAsync("/start", cookie: null, method: HttpMethod.Post);

        using var carrying = await SendAsync("/sign-in?returnUrl=%2Fdrafts", SessionCookie(started));
        // Another browser: this one's claim holds its guest, which a sign-in from it carries whether or not it presents it.
        using var none = await SendAsync("/sign-in?returnUrl=%2Fdrafts", cookie: null, browser: "another-browser");

        Assert.StartsWith("https://identity.test/connect/authorize?", carrying.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Contains("prompt=login", carrying.Headers.Location!.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("prompt=", none.Headers.Location!.Query, StringComparison.Ordinal);
    }

    public static TheoryData<string> Unheld { get; } = new("partial", "person", "audience", "mixed", "sessionless", "unmarked", "another-webs");

    [Theory]
    [MemberData(nameof(Unheld))]
    public async Task A_guest_answer_that_doesnt_hold_writes_no_cookie(string answer)
    {
        _provider = _ => Task.FromResult(answer switch
        {
            "partial" => GuestAnswer(refresh: null),
            "person" => GuestAnswer(caller: "person"),
            "audience" => GuestAnswer(audience: "another-web"),
            // Another guest's access token beside this one's identity token.
            "mixed" => GuestAnswer(atHashOf: "another-guests-access"),
            // A provider of a release before, which made the guest without marking it this web's: no merge could take it.
            "unmarked" => GuestAnswer(web: null),
            "another-webs" => GuestAnswer(web: "another-web"),
            _ => GuestAnswer(sid: false),
        });
        await WebAsync();

        using var started = await SendAsync("/start", cookie: null, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, started.StatusCode);
        Assert.Null(SessionCookie(started));
    }

    [Fact]
    public async Task A_guest_answer_whose_lifetime_isnt_a_number_is_kept_without_one_and_refreshed_as_it_goes()
    {
        _provider = _ => Task.FromResult(GuestAnswer(expiresIn: "soon"));
        await WebAsync();

        using var started = await SendAsync("/start", cookie: null, method: HttpMethod.Post);

        Assert.Equal("Guest:guest-access", await started.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_guest_the_provider_refuses_or_counts_out_is_the_apps_to_show_never_an_exception()
    {
        await WebAsync();

        _provider = _ => Task.FromResult(Answered(HttpStatusCode.TooManyRequests, "temporarily_unavailable", retryAfter: 120));
        using var tooMany = await SendAsync("/start", cookie: null, method: HttpMethod.Post, htmx: true);
        _provider = _ => Task.FromResult(Answered(HttpStatusCode.BadRequest, "invalid_grant"));
        using var refused = await SendAsync("/start", cookie: null, method: HttpMethod.Post, htmx: true);
        // An unanswered sign-in decision isn't the visitor's rate.
        _provider = _ => Task.FromResult(Answered(HttpStatusCode.BadRequest, "temporarily_unavailable"));
        using var undecided = await SendAsync("/start", cookie: null, method: HttpMethod.Post, htmx: true);
        _provider = _ => throw new HttpRequestException("The provider can't be reached.");
        using var unreachable = await SendAsync("/start", cookie: null, method: HttpMethod.Post, htmx: true);

        async Task<(HttpStatusCode, string?)> CodeAsync(HttpResponseMessage response) =>
            (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString());
        Assert.Equal((HttpStatusCode.TooManyRequests, LeveeErrors.GuestsTooMany), await CodeAsync(tooMany));
        Assert.Equal("120", tooMany.Headers.GetValues("Retry-After").Single());
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.GuestRefused), await CodeAsync(refused));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, LeveeErrors.GuestUnavailable), await CodeAsync(undecided));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, LeveeErrors.GuestUnavailable), await CodeAsync(unreachable));
    }

    [Fact]
    public async Task Outside_development_the_webs_credentials_never_go_to_a_provider_endpoint_over_http()
    {
        _provider = _ => Task.FromResult(GuestAnswer());
        await WebAsync(provider: "http://identity.test/");

        using var started = await SendAsync("/start", cookie: null, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, started.StatusCode);
        Assert.Empty(Asked);
    }

    /// <summary>
    /// A session as the provider's sign-in writes it, a person's or a guest's the provider started (<paramref name="guest"/>), or
    /// the web's guest made server-to-server (<paramref name="madeHere"/>).
    /// </summary>
    private async Task<string> SignedInAsync(bool madeHere, bool guest = false)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var properties = new AuthenticationProperties();
        LeveeSignIn.Begin(properties, _time.GetUtcNow(), scope.ServiceProvider.GetRequiredService<LeveeSignInOptions>());
        properties.StoreTokens([new() { Name = "access_token", Value = "the-access" }, new() { Name = "refresh_token", Value = "the-refresh" },
            new() { Name = "id_token", Value = "the-id-token" },
            new() { Name = "expires_at", Value = _time.GetUtcNow().AddMinutes(15).ToString("o", CultureInfo.InvariantCulture) }]);
        if (madeHere)
        {
            properties.Items[GuestMerge.MadeHere] = "1";
        }
        var identity = new ClaimsIdentity([new Claim("sub", "ada"), new Claim("levee_caller", madeHere || guest ? "guest" : "person")], "test", "sub", null);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), properties);
        return string.Join("; ", SetCookieHeaderValue.ParseList([.. http.Response.Headers.SetCookie.OfType<string>()]).Select(c => $"{c.Name}={c.Value}"));
    }

    private static bool Cleared(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var set) && set.Any(c => c.StartsWith(".Levee.Session", StringComparison.Ordinal)
            && c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task An_endpoints_sign_out_revokes_clears_and_ends_the_providers_session_then_comes_back()
    {
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var person = await SignedInAsync(madeHere: false);

        using var left = await SendAsync("/leave?returnUrl=%2Fbye", person, method: HttpMethod.Post);
        // A sign-out sent with the session it already ended ends nothing more: no one, straight back.
        using var again = await SendAsync("/leave?returnUrl=%2Fbye", person, method: HttpMethod.Post);
        using var htmx = await SendAsync("/leave?returnUrl=%2Fbye", await SignedInAsync(madeHere: false), htmx: true, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.Redirect, left.StatusCode);
        Assert.StartsWith("https://identity.test/connect/endsession?", left.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Contains("id_token_hint=the-id-token", left.Headers.Location!.Query, StringComparison.Ordinal);
        // Its credential kept, ended in the store: what a later sign-in on this browser moves on from.
        Assert.False(Cleared(left));
        Assert.Contains(Asked, a => a.Contains("token=the-refresh", StringComparison.Ordinal) && a.Contains("token_type_hint=refresh_token", StringComparison.Ordinal));
        Assert.Equal("/bye", again.Headers.Location!.ToString());
        // htmx would follow a redirect in place: the whole page goes instead.
        Assert.Equal(HttpStatusCode.OK, htmx.StatusCode);
        Assert.StartsWith("https://identity.test/connect/endsession?", htmx.Headers.GetValues("HX-Redirect").Single(), StringComparison.Ordinal);
    }

    /// <summary>The provider's end of a guest's session answered as it ends it.</summary>
    private static HttpResponseMessage Ended() => new(HttpStatusCode.OK) { Content = new StringContent("""{"ended":true}""", Encoding.UTF8, "application/json") };

    [Fact]
    public async Task An_endpoints_sign_out_of_a_guest_the_web_made_or_of_no_one_goes_straight_back_and_a_return_elsewhere_is_the_webs_root()
    {
        _provider = form => Task.FromResult(form.Contains("id_token=", StringComparison.Ordinal) ? Ended() : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var guest = await SignedInAsync(madeHere: true);

        using var local = await SendAsync("/leave?returnUrl=%2Fbye", guest, method: HttpMethod.Post);
        var asked = Asked.ToList();
        using var noOne = await SendAsync("/leave?returnUrl=%2Fbye", cookie: null, method: HttpMethod.Post);
        using var elsewhere = await SendAsync("/leave?returnUrl=https%3A%2F%2Fevil.test%2F", guest, method: HttpMethod.Post);

        // A guest the web made has no session at the provider to end: its session ended there first, its refresh token revoked,
        // ended in the store, back.
        Assert.Equal("/bye", local.Headers.Location!.ToString());
        Assert.Equal(2, asked.Count);
        Assert.Contains("id_token=the-id-token", asked[0], StringComparison.Ordinal);
        Assert.Contains("token=the-refresh", asked[1], StringComparison.Ordinal);
        Assert.False(Cleared(local));
        Assert.Equal("/bye", noOne.Headers.Location!.ToString());
        Assert.Equal("/", elsewhere.Headers.Location!.ToString());
        Assert.False(Cleared(elsewhere));
    }

    [Fact]
    public async Task An_endpoints_sign_out_of_a_guest_the_provider_started_ends_it_there_and_goes_straight_back()
    {
        _provider = form => Task.FromResult(form.Contains("id_token=", StringComparison.Ordinal) ? Ended() : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var guest = await SignedInAsync(madeHere: false, guest: true);

        using var left = await SendAsync("/leave?returnUrl=%2Fbye", guest, method: HttpMethod.Post);

        // It holds no sign-in in the browser at the provider: a person signed in there since is asked nothing.
        Assert.Equal("/bye", left.Headers.Location!.ToString());
        Assert.Contains(Asked, a => a.Contains("id_token=the-id-token", StringComparison.Ordinal));
        Assert.Contains(Asked, a => a.Contains("token=the-refresh", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(409, "guest_pending")]
    [InlineData(503, "temporarily_unavailable")]
    public async Task A_guests_sign_out_the_provider_doesnt_end_keeps_its_cookie_and_asks_to_try_again(int status, string error)
    {
        _provider = form => Task.FromResult(form.Contains("id_token=", StringComparison.Ordinal)
            ? new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent($$"""{"error":"{{error}}"}""", Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var guest = await SignedInAsync(madeHere: true);

        using var page = await SendAsync("/leave?returnUrl=%2Fbye", guest, method: HttpMethod.Post);
        using var htmx = await SendAsync("/leave?returnUrl=%2Fbye", guest, htmx: true, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, page.StatusCode);
        Assert.False(page.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, htmx.StatusCode);
        Assert.Equal(LeveeErrors.SessionUnavailable, JsonDocument.Parse(await htmx.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain(Asked, a => a.Contains("token=the-refresh", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_endpoints_sign_out_given_a_return_elsewhere_still_ends_the_providers_session_and_comes_back_to_the_webs_root()
    {
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var person = await SignedInAsync(madeHere: false);

        using var left = await SendAsync("/leave?returnUrl=%2F%2Fevil.test", person, method: HttpMethod.Post);

        Assert.StartsWith("https://identity.test/connect/endsession?", left.Headers.Location!.ToString(), StringComparison.Ordinal);
        // Its credential kept, ended in the store: what a later sign-in on this browser moves on from.
        Assert.False(Cleared(left));
        Assert.Contains(Asked, a => a.Contains("token=the-refresh", StringComparison.Ordinal));
        Assert.Equal("/", ComesBackTo(left));
    }

    [Fact]
    public async Task An_endpoints_sign_out_under_developments_sign_in_clears_its_cookie_and_comes_back()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAppSignIn();
        builder.Services.AddAuthentication().AddLeveeDevelopmentSignIn(new DevelopmentSignInField("sub", "Subject"));
        builder.Services.AddAntiforgery();
        await using var web = builder.Build();
        web.UseAuthentication();
        web.MapLeveeDevelopmentSignIn();
        web.MapPost("/leave", (string? returnUrl) => LeveeSignIn.SignOut(returnUrl));
        await web.StartAsync(Ct);
        using var client = web.GetTestClient();

        using var left = await client.PostAsync("/leave?returnUrl=%2Fbye", null, Ct);

        Assert.Equal("/bye", left.Headers.Location!.ToString());
        Assert.Contains(left.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".Levee.DevelopmentSignIn", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/signin-oidc/help", null, true)]
    [InlineData("/login", "/login", false)]
    [InlineData("/signin-oidc", null, false)]
    [InlineData("/sign-in/continue", null, false)]
    [InlineData("/sign-out", null, false)]
    [InlineData("/SIGN-OUT", null, false)]
    public async Task A_sign_in_path_the_provider_answers_already_is_refused_as_the_web_maps_it(string path, string? callback, bool mapped)
    {
        var mapping = WebAsync(signInPath: path, oidc: o => o.CallbackPath = callback ?? o.CallbackPath);

        if (mapped)
        {
            await mapping;
        }
        else
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => mapping);
            Assert.StartsWith($"LeveeWebPaths.SignIn answers {path}, which ", refused.Message, StringComparison.Ordinal);
            Assert.Contains(" answers too, so a request there reaches only one of them, or neither. Fix: ", refused.Message, StringComparison.Ordinal);
        }
    }
}
