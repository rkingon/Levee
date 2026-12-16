using System.Net;
using System.Security.Claims;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Levee.Web.Tests;

/// <summary>
/// A session's end and its refresh, whoever asks and whoever waits: the token revoked is the one the end cleared, a refresh
/// is claimed, asked and published whether or not a request still waits for it, and a provider's own sign-out is the browser's.
/// </summary>
public sealed partial class SignInTests
{
    /// <summary>The browser's session as the store holds it for <paramref name="cookie"/> now.</summary>
    private async Task<SessionState?> StateAsync(string cookie)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var sessions = WebSessions.Of(http);
        return await sessions.ReadFreshAsync(http, (await sessions.LoadAsync(http)).Selected!);
    }

    private async Task UntilAsync(Func<Task<bool>> holds)
    {
        for (var tries = 0; !await holds(); tries++)
        {
            Assert.True(tries < 200, "It never held.");
            await Task.Delay(10, Ct);
        }
    }

    private int RefreshesAsked => Asked.Count(a => a.Contains("grant_type=refresh_token", StringComparison.Ordinal));

    private static bool Revoked(string form, string token) =>
        form.Contains("token_type_hint=refresh_token", StringComparison.Ordinal) && form.Contains($"token={token}&", StringComparison.Ordinal);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_sign_out_whose_own_request_refreshes_revokes_the_token_the_refresh_rotated_to(bool endpoint)
    {
        _provider = form => Task.FromResult(form.Contains("token_type_hint", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.OK)
            : Tokens("next-access", "next-refresh", 900));
        await WebAsync(services: s => s.AddAntiforgery());
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(6));

        HttpResponseMessage left;
        if (endpoint)
        {
            left = await SendAsync("/leave", cookie, method: HttpMethod.Post);
        }
        else
        {
            await using var scope = _web!.Services.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Scheme = "https";
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "ada")], "test", "sub", null));
            var tokens = scope.ServiceProvider.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http);
            var antiforgery = SetCookieHeaderValue.ParseList([.. http.Response.Headers.SetCookie.OfType<string>()]).Single();
            using var client = _web.GetTestClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test" + AppSignIn.SignOut)
            {
                Content = new FormUrlEncodedContent([KeyValuePair.Create(tokens.FormFieldName, tokens.RequestToken!), KeyValuePair.Create("returnUrl", "/")]),
            };
            request.Headers.Add("Cookie", $"{cookie}; {antiforgery.Name}={antiforgery.Value}");
            left = await client.SendAsync(request, Ct);
        }
        using var _left = left;

        Assert.Equal(HttpStatusCode.Redirect, left.StatusCode);
        Assert.Contains(Asked, a => Revoked(a, "next-refresh"));
        Assert.DoesNotContain(Asked, a => Revoked(a, "first-refresh"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refresh_answered_after_the_browser_signed_out_revokes_its_successor_and_one_answered_after_a_sign_in_leaves_it(bool signedOut)
    {
        var gate = new TaskCompletionSource();
        _provider = async form =>
        {
            if (form.Contains("grant_type=refresh_token", StringComparison.Ordinal))
            {
                await gate.Task;
                return Tokens("next-access", "next-refresh", 900);
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(6));

        var refreshing = SendAsync("/anyone", cookie, htmx: true);
        await UntilAsync(() => Task.FromResult(RefreshesAsked == 1));
        if (signedOut)
        {
            // Another replica signs the browser out, and the browser signs in again from that credential.
            await using var scope = _web!.Services.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers.Cookie = cookie;
            Assert.NotNull(await WebSessions.Of(http).EndAsync(http, WebSessions.SignedOut));
        }
        _ = await SignInFromAsync(cookie);
        gate.SetResult();
        using var answered = await refreshing;

        if (signedOut)
        {
            Assert.Contains(Asked, a => Revoked(a, "next-refresh"));
        }
        else
        {
            // Moved on by a sign-in, never signed out: its provider sign-in may be the new session's.
            Assert.DoesNotContain(Asked, a => Revoked(a, "next-refresh"));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refresh_whose_only_request_stopped_waiting_is_still_published_or_its_refusal_kept(bool refused)
    {
        var gate = new TaskCompletionSource();
        _provider = async form =>
        {
            await gate.Task;
            return refused ? Refused() : Tokens("next-access", "next-refresh", 900);
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(6));

        using (var client = _web!.GetTestClient())
        using (var gone = new CancellationTokenSource())
        using (var request = new HttpRequestMessage(HttpMethod.Get, "https://web.test/anyone") { Headers = { { "Cookie", cookie }, { "HX-Request", "true" } } })
        {
            var sent = client.SendAsync(request, gone.Token);
            await UntilAsync(() => Task.FromResult(RefreshesAsked == 1));
            await gone.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sent);
        }
        gate.SetResult();
        await UntilAsync(async () => await StateAsync(cookie) is { } state && (refused ? state.Refused == 0 : state.Generation == 1));
        using var next = await SendAsync("/anyone", cookie, htmx: true);

        Assert.Equal(1, RefreshesAsked);
        if (refused)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        }
        else
        {
            Assert.Equal("next-access", await next.Content.ReadAsStringAsync(Ct));
        }
    }

    [Fact]
    public async Task A_refresh_whose_claim_took_its_time_to_write_asks_nothing_past_the_claims_own_deadline()
    {
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using var presented = await SendAsync("/anyone", cookie);
        _time.Advance(TimeSpan.FromMinutes(6));
        var slow = new TaskCompletionSource();
        var writing = new TaskCompletionSource();
        _sessions!.BeforeWrite = () =>
        {
            writing.TrySetResult();
            return slow.Task;
        };

        var refreshing = SendAsync("/anyone", cookie, htmx: true);
        await writing.Task.WaitAsync(Ct);
        _time.Advance(WebSessions.ClaimFor - TimeSpan.FromSeconds(1));
        _sessions.BeforeWrite = null;
        slow.SetResult();
        using var held = await refreshing;
        var state = await StateAsync(cookie);

        Assert.Equal("first-access", await held.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, RefreshesAsked);
        // Released, and certainly not redeemed: the next request asks.
        Assert.Equal((null, false), (state!.Refreshing, state.Uncertain));
    }

    [Fact]
    public async Task A_refresh_answered_past_the_sessions_end_after_the_browser_signed_out_revokes_its_successor()
    {
        var gate = new TaskCompletionSource();
        _provider = async form =>
        {
            if (form.Contains("grant_type=refresh_token", StringComparison.Ordinal))
            {
                await gate.Task;
                // Past the session's own end, its record still kept the day after.
                _time.Advance(TimeSpan.FromDays(14));
                return Tokens("next-access", "next-refresh", 900);
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(6));

        var refreshing = SendAsync("/anyone", cookie, htmx: true);
        await UntilAsync(() => Task.FromResult(RefreshesAsked == 1));
        await using (var scope = _web!.Services.CreateAsyncScope())
        {
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers.Cookie = cookie;
            Assert.NotNull(await WebSessions.Of(http).EndAsync(http, WebSessions.SignedOut));
        }
        gate.SetResult();
        using var answered = await refreshing;

        Assert.Contains(Asked, a => Revoked(a, "next-refresh"));
    }

    [Fact]
    public async Task A_refresh_answered_in_time_is_published_however_long_the_store_takes_past_its_claim()
    {
        var answered = false;
        _provider = _ =>
        {
            answered = true;
            return Task.FromResult(Tokens("next-access", "next-refresh", 900));
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using var presented = await SendAsync("/anyone", cookie);
        _time.Advance(TimeSpan.FromMinutes(6));
        var slow = new TaskCompletionSource();
        var publishing = new TaskCompletionSource();
        _sessions!.BeforeWrite = () =>
        {
            if (!answered)
            {
                return Task.CompletedTask;
            }
            publishing.TrySetResult();
            return slow.Task;
        };

        var refreshing = SendAsync("/anyone", cookie, htmx: true);
        await publishing.Task.WaitAsync(Ct);
        var claimed = (await StateAsync(cookie))!.Refreshing!;
        _time.Advance(WebSessions.ClaimFor + TimeSpan.FromSeconds(5));
        // Past the provider's part, still within the claim: no other replica takes it as abandoned while it's kept.
        Assert.True(claimed.Until > _time.GetUtcNow());
        _sessions.BeforeWrite = null;
        slow.SetResult();
        using var refreshed = await refreshing;

        Assert.Equal("next-access", await refreshed.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, (await StateAsync(cookie))!.Generation);
    }

    [Fact]
    public async Task A_providers_own_sign_out_of_a_person_leaves_the_browser_no_one_never_sent_to_sign_in_again()
    {
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), "first-refresh", ("levee_caller", "person"), ("sid", "s1"));

        using var remote = await SendAsync("/signout-oidc?sid=s1", cookie);
        using var page = await SendAsync("/anyone", cookie);

        Assert.Equal(WebSessions.SignedOut, (await StateAsync(cookie))!.Ended);
        Assert.Equal((HttpStatusCode.OK, "no one"), (page.StatusCode, await page.Content.ReadAsStringAsync(Ct)));
    }

    /// <summary>Whether <paramref name="response"/> deletes a session's credential cookie.</summary>
    private bool DeletesCredential(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var set) && SetCookieHeaderValue.ParseList([.. set]).Any(c =>
            c.Name.Value!.StartsWith(LeveeCookies.Name(LeveeCookies.Session, "Levee.Web.Tests.SignIn") + ".", StringComparison.Ordinal)
            && c.Expires < _time.GetUtcNow());

    [Fact]
    public async Task A_session_signed_out_in_another_tab_is_no_one_at_the_next_request_its_cookie_kept_and_what_needs_someone_asks_for_a_sign_in()
    {
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var left = await SendAsync("/leave", cookie, method: HttpMethod.Post);
        using var page = await SendAsync("/anyone", cookie);
        using var needs = await SendAsync("/me", cookie);
        using var fragment = await SendAsync("/unauthenticated", cookie, htmx: true);

        Assert.Equal(WebSessions.SignedOut, (await StateAsync(cookie))!.Ended);
        Assert.Equal((HttpStatusCode.OK, "no one"), (page.StatusCode, await page.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.Redirect, needs.StatusCode);
        Assert.StartsWith("https://identity.test/connect/authorize", needs.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, fragment.StatusCode);
        Assert.StartsWith("/sign-in?returnUrl=", fragment.Headers.GetValues("HX-Redirect").Single(), StringComparison.Ordinal);
        Assert.All(new[] { left, page, needs, fragment }, r => Assert.False(DeletesCredential(r)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_apps_own_refusal_ends_the_session_the_store_keeps_by_signing_out_of_the_cookie_scheme(bool validating)
    {
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync(services: s => s.PostConfigure<CookieAuthenticationOptions>(
            CookieAuthenticationDefaults.AuthenticationScheme, o =>
            {
                var levee = o.Events.OnValidatePrincipal;
                o.Events.OnValidatePrincipal = async context =>
                {
                    await levee(context);
                    if (validating && context.HttpContext.Request.Path == "/anyone" && context.Principal is not null)
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    }
                };
            }), map: web => web.MapPost("/refuse", async (HttpContext http) =>
            {
                await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.Text("refused");
            }));
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var refused = validating ? await SendAsync("/anyone", cookie) : await SendAsync("/refuse", cookie, method: HttpMethod.Post);
        // Revoked by the sign-out itself, before any later request could ask again.
        await UntilAsync(() => Task.FromResult(Asked.Any(a => Revoked(a, "first-refresh"))));
        using var needs = await SendAsync("/me", cookie);

        Assert.Equal(validating ? "no one" : "refused", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(WebSessions.SignedOut, (await StateAsync(cookie))!.Ended);
        Assert.Equal(HttpStatusCode.Redirect, needs.StatusCode);
        Assert.StartsWith("https://identity.test/connect/authorize", needs.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_ended_as_a_request_used_it_keeps_its_cookie_and_once_the_moment_passes_is_no_one()
    {
        _provider = _ => Task.FromResult(Refused());
        await WebAsync(recheck: TimeSpan.Zero);
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var ended = await WhileTimePassesAsync(SendAsync("/anyone", cookie));
        _time.Advance(WebSessions.EndedFor);
        using var later = await SendAsync("/anyone", cookie);

        Assert.Equal(HttpStatusCode.Redirect, ended.StatusCode);
        Assert.StartsWith("https://identity.test/connect/authorize", ended.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.OK, "no one"), (later.StatusCode, await later.Content.ReadAsStringAsync(Ct)));
        Assert.False(DeletesCredential(ended));
        Assert.False(DeletesCredential(later));
    }

    [Fact]
    public async Task Two_webs_on_one_path_whose_names_share_a_prefix_never_open_or_delete_each_others_sessions()
    {
        _provider = Guests;
        await using var admin = await WebAsync(application: "Acme.Admin");
        using var started = await SendAsync("/start", cookie: null, method: HttpMethod.Post);
        var adminCookie = Kept(started);
        _web = null;
        await WebAsync(application: "Acme");

        using var acme = await SendAsync("/caller", adminCookie);
        using var acmeGuest = await SendAsync("/start", adminCookie, method: HttpMethod.Post);
        var both = adminCookie + "; " + Kept(acmeGuest);
        using var asAcme = await SendAsync("/me", both);
        using var client = admin.GetTestClient();
        using var asAdmin = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://web.test/me") { Headers = { { "Cookie", both } } }, Ct);

        Assert.StartsWith(".Levee.Session.Acme.Admin.", adminCookie, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.OK, "none"), (acme.StatusCode, await acme.Content.ReadAsStringAsync(Ct)));
        Assert.All(new[] { acme, acmeGuest, asAcme }, r => Assert.DoesNotContain(r.Headers.TryGetValues("Set-Cookie", out var set) ? set : [],
            c => c.StartsWith(".Levee.Session.Acme.Admin.", StringComparison.Ordinal)));
        // Each web's own guest, the first one Acme.Admin's still.
        Assert.Equal("g2", await asAcme.Content.ReadAsStringAsync(Ct));
        Assert.Equal("g1", await asAdmin.Content.ReadAsStringAsync(Ct));
        Assert.Matches(@"^\.Levee\.Session\.Acme\.[A-Za-z0-9_-]{12}=", Kept(acmeGuest));
    }
}
