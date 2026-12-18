using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// A browser whose session ended (signed out, from this site or another, two sign-outs at once, or ended as a request used it)
/// is handed the credential its next guest goes into with the answer that ended it: its first form after makes the guest at
/// once, never a "try again" first, and a sign-in still carrying its last guest is answered first all the same.
/// </summary>
public sealed partial class SignInTests
{
    [Fact]
    public async Task A_sign_out_from_another_site_reserves_the_next_guest_and_a_form_sent_before_its_answer_reserves_no_second()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        // Sent from another site: no antiforgery cookie to bind its reservation to.
        using var left = await SendAsync("/leave", jar.Header, method: HttpMethod.Post, browser: null);

        // Another tab's form, sent before the sign-out's answer arrived.
        using var early = await SendAsync("/start", jar.Header, method: HttpMethod.Post);
        jar.Apply(left);
        jar.Apply(early);
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post);

        Assert.NotNull(SessionCookie(left));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, early.StatusCode);
        Assert.Null(SessionCookie(early));
        Assert.Equal("Guest:guest-access", await made.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, GuestsAsked);
        Assert.Equal([await MeAsync(jar.Header)], _notes);
    }

    [Fact]
    public async Task A_sign_out_from_another_site_whose_answer_is_late_leaves_the_browser_one_reservation_it_can_use_once_that_answer_is_past()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        using var late = await SendAsync("/leave", jar.Header, method: HttpMethod.Post, browser: null);

        using var waiting = await SendAsync("/start", jar.Header, method: HttpMethod.Post);
        _time.Advance(WebSessions.ReservedFor);
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post);
        jar.Apply(reserving);
        // The sign-out's answer arrives after all: the reservation it carries was retired as the browser's own was made.
        jar.Apply(late);
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, waiting.StatusCode);
        Assert.Null(SessionCookie(waiting));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, reserving.StatusCode);
        Assert.NotNull(SessionCookie(reserving));
        Assert.Equal("Guest:guest-access", await made.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, GuestsAsked);
        Assert.Equal([await MeAsync(jar.Header)], _notes);
    }

    [Fact]
    public async Task Two_sign_outs_of_one_live_session_at_once_leave_a_reservation_the_first_form_makes_its_guest_in()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        await using var one = _web!.Services.CreateAsyncScope();
        await using var two = _web!.Services.CreateAsyncScope();
        var (first, second) = (new DefaultHttpContext { RequestServices = one.ServiceProvider }, new DefaultHttpContext { RequestServices = two.ServiceProvider });
        first.Request.Headers.Cookie = second.Request.Headers.Cookie = Browsed(jar.Header).Header;
        // Both read the session live; the second's end lands after the first's.
        Assert.Equal(SessionStatus.Live, (await WebSessions.Of(first).LoadAsync(first)).Status);
        Assert.Equal(SessionStatus.Live, (await WebSessions.Of(second).LoadAsync(second)).Status);
        await WebSessions.Of(first).EndAsync(first, WebSessions.SignedOut);
        await WebSessions.Of(second).EndAsync(second, WebSessions.SignedOut);

        jar.Apply(first.Response.Headers.SetCookie.OfType<string>());
        jar.Apply(second.Response.Headers.SetCookie.OfType<string>());
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post);

        Assert.Equal("Guest:guest-access", await made.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, GuestsAsked);
    }

    [Fact]
    public async Task A_session_ended_as_a_request_used_it_hands_the_browser_its_next_guests_credential()
    {
        _provider = form => form.Contains("grant_type=urn", StringComparison.Ordinal) ? Guests(form) : Task.FromResult(Refused());
        await WebAsync(recheck: TimeSpan.Zero);
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));

        using var ended = await WhileTimePassesAsync(SendAsync("/anyone", jar.Header));
        jar.Apply(ended);
        _time.Advance(WebSessions.EndedFor);
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.Redirect, ended.StatusCode);
        Assert.Equal("Guest:guest-access", await made.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, GuestsAsked);
    }

    [Fact]
    public async Task A_guest_whose_session_ended_while_a_sign_in_carries_it_starts_no_other_in_the_reservation_its_end_handed_over()
    {
        _provider = Guests;
        await WebAsync();
        using var started = await SendAsync("/start", cookie: null, method: HttpMethod.Post);
        var jar = new Jar();
        jar.Apply(started);
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = Browsed(jar.Header).Header;
        var sessions = WebSessions.Of(http);
        var principal = (await sessions.LoadAsync(http)).Ticket!.Principal;
        Assert.NotNull(await sessions.KeepReferenceAsync(http, new MergeReference(principal.FindFirst("sub")!.Value, principal.FindFirst("sid")!.Value,
            "carried-transfer-00", _time.GetUtcNow().AddHours(1))));
        await sessions.EndAsync(http, WebSessions.EndedHere);
        // The reservation alone, the guest's own cookie lost since.
        var reserved = new Jar();
        reserved.Apply(http.Response.Headers.SetCookie.OfType<string>());
        Assert.NotEmpty(reserved.Header);
        _time.Advance(WebSessions.EndedFor);

        using var form = await SendAsync("/start", reserved.Header, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.Unauthorized, form.StatusCode);
        Assert.Equal(1, GuestsAsked);
    }

    [Fact]
    public async Task A_sign_outs_reservation_carries_none_of_the_tokens_it_revoked()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));

        using var left = await SendAsync("/leave", jar.Header, method: HttpMethod.Post);

        Assert.NotNull(SessionCookie(left));
        Assert.True(RevokedAny("first-refresh"));
        Assert.Empty(await _sessions!.RevokingAsync(Ct));
    }
}
