using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// Every challenge that can install a session takes the same-site step first, a guest's start included; a step's continuation is
/// this browser's own, checked before anything else, and one taken by a browser that keeps no cookie ends at the page to try again.
/// </summary>
public sealed partial class SignInTests
{
    [Fact]
    public async Task A_continuation_another_entry_brought_is_the_step_taken_again_whatever_cookies_the_browser_presents_and_keeps_what_the_app_asked()
    {
        await WebAsync();

        using var first = await SendAsync("/account/fresh", cookie: null, browser: null);
        var (at, _) = await StepAsync(first);
        // Its address reached with the browser's antiforgery cookie but not its step's own (a link to it, from elsewhere).
        using var presenting = await SendAsync(at, cookie: null);
        var (again, cookie) = await StepAsync(presenting);
        using var continued = await SendAsync(again, cookie);

        Assert.Equal(HttpStatusCode.Redirect, continued.StatusCode);
        var asked = System.Web.HttpUtility.ParseQueryString(continued.Headers.Location!.Query);
        Assert.Equal(("login", "60"), (asked["prompt"], asked["max_age"]));
        Assert.Contains("reports", asked["scope"]!.Split(' '));
    }

    [Theory]
    // An app's own start, from its page, which asks again what it asked (a fresh sign-in, a scope).
    [InlineData(false, null, "/account/fresh", "/account/fresh")]
    [InlineData(true, null, "/account/fresh", "/account/fresh")]
    // Levee's starts as they began, back to where they were going, held to the mount.
    [InlineData(false, null, "/sign-in?returnUrl=%2Fdrafts%3Ftab%3D2", "/sign-in?returnUrl=%2Fdrafts%3Ftab%3D2")]
    [InlineData(false, "/app", "/app/sign-in?returnUrl=%2Felsewhere", "/app/sign-in?returnUrl=%2Fapp%2F")]
    [InlineData(true, "/app", "/app/guest?returnUrl=%2Fapp%2Fdrafts", "/app/guest?returnUrl=%2Fapp%2Fdrafts")]
    // A guest's start at a path a header carries escaped.
    [InlineData(false, "/app", "/app/invit%C3%A9?returnUrl=%2Fapp%2Fdrafts", "/app/invit%C3%A9?returnUrl=%2Fapp%2Fdrafts")]
    // An app's start whose page is too long to carry: a sign-in from the start, never one to where it was going.
    [InlineData(false, null, "/account/fresh?pad={pad}", "/sign-in")]
    public async Task A_step_past_its_minute_starts_again_as_it_began(bool firstPartyOnly, string? pathBase, string start, string expected)
    {
        await (firstPartyOnly ? FirstPartyOnlyWebAsync(pathBase)
            : WebAsync(pathBase: pathBase, services: s => s.PostConfigure<LeveeWebOptions>(o => o.Paths.Guest = "/invité")));

        using var first = await SendAsync(start.Replace("{pad}", new string('x', 2100), StringComparison.Ordinal), cookie: null, browser: null);
        var (at, cookie) = await StepAsync(first);
        _time.Advance(TimeSpan.FromMinutes(2));
        using var expired = await SendAsync(at, cookie, browser: null);

        Assert.Equal(HttpStatusCode.Redirect, expired.StatusCode);
        Assert.Equal(expected, expired.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_browser_that_keeps_no_cookie_through_two_steps_is_answered_with_the_page_to_try_again_nothing_asked_of_the_provider()
    {
        await WebAsync();

        using var first = await SendAsync("/account/fresh", cookie: null, browser: null);
        var (at, _) = await StepAsync(first);
        using var second = await SendAsync(at, cookie: null, browser: null);
        var (again, _) = await StepAsync(second);
        using var third = await SendAsync(again, cookie: null, browser: null);

        Assert.Equal(HttpStatusCode.BadRequest, third.StatusCode);
        Assert.Null(third.Headers.Location);
        // Answered here, none of them asked the provider: none leaves a correlation or nonce cookie.
        Assert.All(new[] { first, second, third }, r => Assert.Empty(ChallengeCookies(r)));
        Assert.Contains("Try again", await third.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_guests_start_from_another_site_takes_the_same_site_step_before_anything_is_asked_of_the_provider()
    {
        await WebAsync();

        using var entered = await SendAsync(AppSignIn.Guest + "?returnUrl=/drafts", cookie: null, browser: null);
        var (at, cookie) = await StepAsync(entered);
        using var continued = await SendAsync(at, cookie, browser: null);

        Assert.Equal(HttpStatusCode.Redirect, continued.StatusCode);
        Assert.Equal("1", System.Web.HttpUtility.ParseQueryString(continued.Headers.Location!.Query)["levee_guest"]);
    }

    [Fact]
    public async Task Two_challenges_of_one_guests_session_at_once_carry_one_transfer_and_a_callback_is_held_to_it()
    {
        _provider = _ => Task.FromResult(GuestAnswer());
        await WebAsync();
        using var started = await SendAsync("/start", cookie: null, method: HttpMethod.Post);
        await using var scope = _web!.Services.CreateAsyncScope();
        async Task<(HttpContext Http, WebSessions Sessions)> ReadAsync()
        {
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers.Cookie = SessionCookie(started);
            var sessions = WebSessions.Of(http);
            await sessions.LoadAsync(http);
            return (http, sessions);
        }
        var (one, two) = (await ReadAsync(), await ReadAsync());
        var session = (await one.Sessions.LoadAsync(one.Http)).Ticket!.Principal;
        var (guest, sid) = (session.FindFirst("sub")!.Value, session.FindFirst("sid")!.Value);
        var until = DateTimeOffset.UtcNow.AddHours(1);

        // Both read no transfer kept, each makes its own: the second carries the first's.
        var first = await one.Sessions.KeepReferenceAsync(one.Http, new MergeReference(guest, sid, "first-transfer-000", until));
        var second = await two.Sessions.KeepReferenceAsync(two.Http, new MergeReference(guest, sid, "second-transfer-00", until));
        var (marking, _) = await ReadAsync();
        var epoch = (await WebSessions.Of(marking).LoadAsync(marking)).State!.Epoch;

        Assert.Equal("first-transfer-000", first!.Transfer);
        Assert.Equal("first-transfer-000", second!.Transfer);
        Assert.Null(await WebSessions.Of(marking).MarkAsync(marking, epoch, "second-transfer-00"));
        Assert.NotNull(await WebSessions.Of(marking).MarkAsync(marking, epoch, "first-transfer-000"));
    }

    [Fact]
    public async Task A_form_claiming_the_browser_as_its_guests_sign_in_is_kept_finds_that_sign_in_and_starts_no_other_guest()
    {
        _provider = _ => Task.FromResult(GuestAnswer());
        await WebAsync();
        using var started = await SendAsync("/start", cookie: null, method: HttpMethod.Post);
        var cookie = SessionCookie(started);
        // Presented once, then a form rendered past it from a tab that lost the guest's cookie: one that may claim the browser anew.
        using (await SendAsync("/caller", cookie))
        {
        }
        _time.Advance(WebSessions.ClockSkew + TimeSpan.FromSeconds(1));
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = Browsed(cookie).Header;
        var sessions = WebSessions.Of(http);
        var session = await sessions.LoadAsync(http);
        var (key, principal) = (session.Selected!.Key, session.Ticket!.Principal);
        var asked = GuestsAsked;
        // The form has read the guest's record twice (the browser's outstanding sign-ins, then its claim's own); on its third read,
        // another tab's challenge keeps its sign-in with the guest's session.
        var reads = 0;
        _sessions!.OnRead = async read =>
        {
            if (read == key && Interlocked.Increment(ref reads) == 3)
            {
                Assert.NotNull(await sessions.KeepReferenceAsync(http, new MergeReference(principal.FindFirst("sub")!.Value, principal.FindFirst("sid")!.Value,
                    "kept-meanwhile-0000", _time.GetUtcNow().AddHours(1))));
            }
        };

        using var form = await SendAsync("/start", cookie: null, method: HttpMethod.Post);
        _sessions.OnRead = null;

        Assert.NotEqual(HttpStatusCode.OK, form.StatusCode);
        Assert.Equal(asked, GuestsAsked);
    }
}
