using System.Net;
using System.Reflection;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Levee.Web.Tests;

/// <summary>
/// A guest the browser holds by its claim alone, met by a sign-in's challenge, a form sent again, or a verification: held while
/// its session may still be refreshed, a new one made once it's gone, and a spent code answered as one, not a wait.
/// </summary>
public sealed partial class SignInTests
{
    /// <summary>The guest's first form committed and its answer lost, then its token past its time with the provider not answering its refresh.</summary>
    private async Task<Func<bool, bool>> HeldUnrefreshedAsync()
    {
        var refreshDown = false;
        var guests = Guests;
        _provider = form => refreshDown && form.Contains("grant_type=refresh_token", StringComparison.Ordinal)
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":"temporarily_unavailable"}""", System.Text.Encoding.UTF8, "application/json"),
            })
            : guests(form);
        await WebAsync();
        using (await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow))
        {
        }
        _time.Advance(TimeSpan.FromMinutes(20));
        refreshDown = true;
        return down => refreshDown = down;
    }

    [Fact]
    public async Task A_persons_sign_in_from_a_browser_whose_held_guests_refresh_went_unanswered_begins_none_and_keeps_the_guest()
    {
        var refreshDown = await HeldUnrefreshedAsync();

        using var signIn = await SendAsync("/sign-in?returnUrl=%2Fdrafts", Browser);
        var jar = new Jar();
        jar.Put(Browser);
        jar.Apply(signIn);
        // Tried again with the guest's cookie now, its refresh still unanswered: still none begun.
        using var again = await SendAsync("/sign-in?returnUrl=%2Fdrafts", jar.Header);
        refreshDown(false);
        using var answered = await SendAsync("/sign-in?returnUrl=%2Fdrafts", jar.Header);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable), (signIn.StatusCode, again.StatusCode));
        Assert.DoesNotContain("identity.test", (signIn.Headers.Location?.ToString() ?? "") + again.Headers.Location, StringComparison.Ordinal);
        Assert.Contains(".Levee.Session", jar.Header, StringComparison.Ordinal);
        // Once its refresh is answered, the sign-in begins, carrying the guest.
        Assert.StartsWith("https://identity.test/connect/authorize", answered.Headers.Location?.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_guests_start_from_a_browser_whose_held_guests_refresh_went_unanswered_makes_no_second_guest()
    {
        await HeldUnrefreshedAsync();

        using var started = await SendAsync("/guest?returnUrl=%2Fdrafts", Browser);
        var jar = new Jar();
        jar.Apply(started);

        Assert.Equal(HttpStatusCode.Redirect, started.StatusCode);
        Assert.Equal("/drafts", started.Headers.Location?.ToString());
        Assert.Contains(".Levee.Session", jar.Header, StringComparison.Ordinal);
        Assert.Equal(1, GuestsAsked);
    }

    [Fact]
    public async Task A_guest_form_sent_again_soon_after_its_guest_was_found_gone_makes_a_guest_of_its_own()
    {
        var refused = false;
        var guests = Guests;
        // A guest whose token lasts half a minute: its refresh is due well inside the two minutes a key's claim is held for.
        _provider = form => refused && form.Contains("grant_type=refresh_token", StringComparison.Ordinal)
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":"invalid_grant"}""", System.Text.Encoding.UTF8, "application/json"),
            })
            : form.Contains("grant_type=urn", StringComparison.Ordinal)
                ? Task.FromResult(GuestAnswer(subject: "g" + Interlocked.Increment(ref _guests), refresh: "guest-refresh-" + _guests, expiresIn: 30))
                : guests(form);
        await WebAsync();
        var key = RenderedNow;
        using (await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: key))
        {
        }
        _time.Advance(TimeSpan.FromMinutes(1));
        refused = true;

        using var gone = await SendAsync("/start", Browser, htmx: true, method: HttpMethod.Post, guestKey: key);
        refused = false;
        using var again = await SendAsync("/start", Browser, htmx: true, method: HttpMethod.Post, guestKey: key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, gone.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(2, GuestsAsked);
    }

    [Fact]
    public async Task A_code_whose_tries_are_spent_is_answered_as_one_to_send_again_never_a_wait()
    {
        // The flow's cookie is sealed for its time on the machine's clock: the web's clock is that one here.
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = form => Task.FromResult(form.Contains("login_hint=", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"auth_session":"flow-1","levee_address":"person@example.test","levee_channel":"email","expires_in":600,"levee_codes_per_hour":5}""",
                    System.Text.Encoding.UTF8, "application/json"),
            }
            : new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("""{"error":"too_many_attempts"}""", System.Text.Encoding.UTF8, "application/json"),
            });
        await WebAsync(
            oidc: o => o.Configuration!.AdditionalData["levee_challenge_endpoint"] = "https://identity.test/connect/challenge",
            map: web =>
            {
                web.MapPost("/start/send", async (HttpContext http, CancellationToken ct) =>
                    await http.SendSignInCodeAsync("person@example.test", ct) is { IsSuccess: false } failed ? LeveeResults.Failure(failed.Error!) : Results.Ok());
                web.MapPost("/start/check", async (HttpContext http, CancellationToken ct) =>
                    await http.VerifySignInCodeAsync("123456", ct: ct) is { IsSuccess: false } failed ? LeveeResults.Failure(failed.Error!) : Results.Ok());
            });
        using var sent = await SendAsync("/start/send", Browser, method: HttpMethod.Post);
        var jar = new Jar();
        jar.Put(Browser);
        jar.Apply(sent);

        using var spent = await SendAsync("/start/check", jar.Header, htmx: true, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Contains(Asked, a => a.Contains("auth_session=flow-1", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.BadRequest, spent.StatusCode);
        Assert.Equal(LeveeErrors.SignInCodeExpired, Code(await spent.Content.ReadAsStringAsync(Ct)));
        Assert.Null(spent.Headers.RetryAfter);
    }

    [Theory]
    [InlineData(429, """{"error":"slow_down"}""", "sign_in.too_many")]
    [InlineData(429, "", "sign_in.unavailable")]
    [InlineData(429, """{"error":"rate_limited"}""", "sign_in.unavailable")]
    [InlineData(503, """{"error":"slow_down"}""", "sign_in.unavailable")]
    [InlineData(429, """{"error":"invalid_client"}""", "sign_in.unavailable")]
    [InlineData(429, """{"error":"unauthorized_client"}""", "sign_in.unavailable")]
    public async Task A_send_answered_429_is_the_visitors_rate_only_when_the_provider_says_so(int status, string body, string code)
    {
        _provider = _ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(5)) },
        });
        await WebAsync(
            oidc: o => o.Configuration!.AdditionalData["levee_challenge_endpoint"] = "https://identity.test/connect/challenge",
            map: web => web.MapPost("/start/send", async (HttpContext http, CancellationToken ct) =>
                await http.SendSignInCodeAsync("person@example.test", ct) is { IsSuccess: false } failed ? LeveeResults.Failure(failed.Error!) : Results.Ok()));

        using var sent = await SendAsync("/start/send", Browser, htmx: true, method: HttpMethod.Post);

        Assert.Equal(code, Code(await sent.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(code == "sign_in.too_many" ? TimeSpan.FromMinutes(5) : null, sent.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task A_web_that_read_discovery_from_an_older_host_finds_the_challenge_endpoint_once_the_host_rolls_forward()
    {
        _provider = form => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"auth_session":"flow-1","levee_address":"person@example.test","levee_channel":"email","expires_in":600,"levee_codes_per_hour":5}""",
                System.Text.Encoding.UTF8, "application/json"),
        });
        await WebAsync("Development", discovery: true, oidc: o => o.RefreshInterval = TimeSpan.FromSeconds(1),
            map: web => web.MapPost("/start/send", async (HttpContext http, CancellationToken ct) =>
                await http.SendSignInCodeAsync("person@example.test", ct) is { IsSuccess: false } failed ? LeveeResults.Failure(failed.Error!) : Results.Ok()));

        using var beside = await SendAsync("/start/send", Browser, htmx: true, method: HttpMethod.Post);
        var read = _discoveries;
        // The Host rolls to a release whose discovery names it; the web, never restarted, asks again past its refresh interval.
        _challengeDiscovered = true;
        await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);
        // Read again in the background: asked until it lands, within a bound no refresh interval comes near.
        HttpStatusCode? after = null;
        for (var deadline = DateTime.UtcNow.AddSeconds(15); after != HttpStatusCode.OK && DateTime.UtcNow < deadline; await Task.Delay(100, Ct))
        {
            using var again = await SendAsync("/start/send", Browser, htmx: true, method: HttpMethod.Post);
            after = again.StatusCode;
        }

        Assert.Equal(LeveeErrors.SignInUnavailable, Code(await beside.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.OK, after);
        Assert.InRange(_discoveries - read, 1, 3);
    }

    [Fact]
    public void A_sessions_validation_set_aside_takes_every_marker_and_puts_each_back()
    {
        var http = new DefaultHttpContext();
        var markers = new[] { "KeptThisRequest", "EndOf", "HeldThisRequest" }
            .Select(name => typeof(LeveeSignIn).GetField(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!)
            .ToArray();
        // Two decided, one not: what's validated in between leaves all three, and only the two come back.
        http.Items[markers[0]] = true;
        http.Items[markers[2]] = true;

        var aside = LeveeSignIn.SetAside(http);
        var left = markers.Count(http.Items.ContainsKey);
        foreach (var marker in markers)
        {
            http.Items[marker] = false;
        }
        LeveeSignIn.Restore(http, aside);

        Assert.Equal(0, left);
        Assert.Equal((true, false, true), (http.Items[markers[0]] is true, http.Items.ContainsKey(markers[1]), http.Items[markers[2]] is true));
    }
}
