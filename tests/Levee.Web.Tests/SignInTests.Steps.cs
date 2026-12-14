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
        Assert.Contains("Try again", await third.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_guests_start_from_another_site_takes_the_same_site_step_before_anything_is_asked_of_the_provider()
    {
        await WebAsync();

        using var entered = await SendAsync(LeveeSignIn.GuestPath + "?returnUrl=/drafts", cookie: null, browser: null);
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
}
