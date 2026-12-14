using System.Net;
using System.Text;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// A web over a provider that may not answer one refresh token twice alike (any but Levee.Identity), its sessions in a store
/// of its own: a refresh token goes to the provider from one replica at a time, and one whose answer may have been lost is
/// never sent again.
/// </summary>
public sealed partial class SignInTests
{
    /// <summary>The browser's session as the store holds it for <paramref name="cookie"/>, changed by <paramref name="change"/>, as another replica would.</summary>
    private async Task ChangeAsync(string cookie, Func<SessionState, SessionState?> change)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var sessions = WebSessions.Of(http);
        var session = await sessions.LoadAsync(http);
        Assert.NotNull(await sessions.UpdateAsync(http, session.Selected!, change));
    }

    [Fact]
    public async Task A_refresh_whose_answer_may_have_been_lost_is_never_sent_again_the_session_holds_while_its_token_does_then_ends()
    {
        _provider = _ => throw new TaskCanceledException("The provider took too long.");
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(6));

        using var unanswered = await SendAsync("/anyone", cookie, htmx: true);
        _time.Advance(TimeSpan.FromMinutes(1));
        using var held = await SendAsync("/anyone", cookie, htmx: true);
        _time.Advance(TimeSpan.FromMinutes(9));
        using var past = await SendAsync("/anyone", cookie, htmx: true);

        Assert.Equal("first-access", await unanswered.Content.ReadAsStringAsync(Ct));
        Assert.Equal("first-access", await held.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, past.StatusCode);
        Assert.Single(_asked);
    }

    [Fact]
    public async Task A_refresh_another_replica_holds_is_waited_for_and_once_it_lapses_unpublished_is_never_sent_again()
    {
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(16));
        var now = _time.GetUtcNow();
        await ChangeAsync(cookie, s => s with { Refreshing = new("another-replica", now + WebSessions.ClaimFor) });

        // Its token expired: it waits for the other replica's refresh, which never comes. Past the claim, the other replica may
        // have redeemed the refresh token, so it isn't sent again, and with its token expired the session ends.
        using var waited = await WhileTimePassesAsync(SendAsync("/anyone", cookie, htmx: true));
        using var after = await SendAsync("/anyone", cookie, htmx: true);

        Assert.Equal(HttpStatusCode.Unauthorized, waited.StatusCode);
        Assert.True(_time.GetUtcNow() >= now + WebSessions.ClaimFor);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_refresh_another_replica_publishes_while_this_one_waits_is_what_this_request_goes_on_with()
    {
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(16));
        var now = _time.GetUtcNow();
        await ChangeAsync(cookie, s => s with { Refreshing = new("another-replica", now + WebSessions.ClaimFor) });

        var waiting = SendAsync("/anyone", cookie, htmx: true);
        await Task.Delay(50, Ct);
        await ChangeAsync(cookie, s =>
        {
            var ticket = Microsoft.AspNetCore.Authentication.TicketSerializer.Default.Deserialize(s.Ticket!)!;
            ticket.Properties.UpdateTokenValue("access_token", "published-access");
            ticket.Properties.UpdateTokenValue("expires_at", now.AddMinutes(15).ToString("o", System.Globalization.CultureInfo.InvariantCulture));
            return s with { Ticket = Microsoft.AspNetCore.Authentication.TicketSerializer.Default.Serialize(ticket), Generation = s.Generation + 1, Refreshing = null };
        });
        using var answer = await WhileTimePassesAsync(waiting);

        Assert.Equal("published-access", await answer.Content.ReadAsStringAsync(Ct));
        Assert.Empty(_asked);
    }

    /// <summary>A browser's cookies for the web, applied as a browser applies a response's: set, or deleted.</summary>
    private sealed class Jar
    {
        private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

        public string Header => string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}"));

        public void Put(string header)
        {
            foreach (var pair in header.Split("; ", StringSplitOptions.RemoveEmptyEntries))
            {
                _cookies[pair[..pair.IndexOf('=', StringComparison.Ordinal)]] = pair[(pair.IndexOf('=', StringComparison.Ordinal) + 1)..];
            }
        }

        public void Apply(IEnumerable<string> setCookies)
        {
            foreach (var set in Microsoft.Net.Http.Headers.SetCookieHeaderValue.ParseList([.. setCookies]))
            {
                if (set.Value.Length == 0 || set.Expires is { } expires && expires < DateTimeOffset.UnixEpoch.AddYears(1))
                {
                    _cookies.Remove(set.Name.Value!);
                }
                else
                {
                    _cookies[set.Name.Value!] = set.Value.Value!;
                }
            }
        }

        public void Apply(HttpResponseMessage response) => Apply(response.Headers.TryGetValues("Set-Cookie", out var set) ? set : []);
    }

    /// <summary>A person's sign-in from the browser's session (<paramref name="cookie"/>), as its callback writes it: the answer's cookies, held.</summary>
    private async Task<IReadOnlyList<string>> SignInFromAsync(string cookie, string? epoch = null)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var properties = new AuthenticationProperties();
        LeveeSignIn.Begin(properties, _time.GetUtcNow(), scope.ServiceProvider.GetRequiredService<LeveeSignInOptions>());
        properties.StoreTokens([new() { Name = "access_token", Value = "person-access" }, new() { Name = "refresh_token", Value = "person-refresh" },
            new() { Name = "expires_at", Value = _time.GetUtcNow().AddMinutes(15).ToString("o", System.Globalization.CultureInfo.InvariantCulture) }]);
        properties.ExpiresUtc = _time.GetUtcNow() + TimeSpan.FromDays(14);
        var person = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim("sub", "pat"), new System.Security.Claims.Claim("levee_caller", "person")], "test", "sub", null));
        var sessions = WebSessions.Of(http);
        Assert.True(await sessions.BeginAsync(http, person, properties, await sessions.LoadAsync(http), epoch));
        return [.. http.Response.Headers.SetCookie.OfType<string>()];
    }

    /// <summary>The guest grant answered, and a revocation; the guest grant's forms counted.</summary>
    private Func<string, Task<HttpResponseMessage>> Guests => form => Task.FromResult(form.Contains("grant_type=urn", StringComparison.Ordinal) ? GuestAnswer()
        : form.Contains("token_type_hint", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.OK)
        : form.Contains("id_token=", StringComparison.Ordinal) ? Ended()
        : Tokens("next-access", "next-refresh", 900));

    /// <summary>The credential a response wrote, by its name: its value is sealed afresh each time it's written.</summary>
    private static string Credential(HttpResponseMessage response) => Kept(response)[..Kept(response).IndexOf('=', StringComparison.Ordinal)];

    private int GuestsAsked => _asked.Count(a => a.Contains("grant_type=urn", StringComparison.Ordinal));

    private static string? Code(string body) => System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("code").GetString();

    [Fact]
    public async Task A_guest_started_while_a_sign_in_answer_is_late_is_made_in_a_credential_the_browser_held_first_and_that_answer_never_takes_it()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        _time.Advance(TimeSpan.FromSeconds(1));
        // The person's sign-in moves the browser's session on; its answer is late.
        var person = await SignInFromAsync(jar.Header);
        var key = Guid.CreateVersion7().ToString();

        // Another tab's funnel, sent with the old session alone: nothing made, a credential reserved for the guest.
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post, htmx: true, guestKey: key);
        jar.Apply(reserving);
        var asked = GuestsAsked;
        // The form sent again: the guest and its first write, under the reservation the browser holds. Its answer is lost.
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        // The person's sign-in arrives last, deleting the old session's cookie.
        jar.Apply(person);
        using var after = await SendAsync("/me", jar.Header);
        jar.Apply(after);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, LeveeErrors.GuestUnavailable), (reserving.StatusCode, Code(await reserving.Content.ReadAsStringAsync(Ct))));
        Assert.Equal(0, asked);
        Assert.Equal("Guest:guest-access", await made.Content.ReadAsStringAsync(Ct));
        // The guest that made the note, the browser's still; the late sign-in no one's.
        Assert.Equal("g1", await after.Content.ReadAsStringAsync(Ct));
        Assert.Equal("none", await (await SendAsync("/caller", string.Join("; ", person.Select(c => c.Split(';')[0]).Where(c => !c.EndsWith('=')))))
            .Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_guest_signed_out_before_a_late_sign_in_answer_arrives_stays_signed_out()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        _time.Advance(TimeSpan.FromSeconds(1));
        var person = await SignInFromAsync(jar.Header);
        var key = Guid.CreateVersion7().ToString();
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(reserving);
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(made);

        using var left = await SendAsync("/leave", jar.Header, method: HttpMethod.Post);
        jar.Apply(left);
        jar.Apply(person);

        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.Equal("none", await (await SendAsync("/caller", jar.Header)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_sign_in_answer_the_browser_presented_first_is_never_taken_over_by_a_stale_guest_start()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        _time.Advance(TimeSpan.FromSeconds(1));
        var person = await SignInFromAsync(jar.Header);
        var key = Guid.CreateVersion7().ToString();
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(reserving);
        var stale = jar.Header;

        // The person's answer arrives and the browser presents it; the tab's form, sent before, arrives after.
        jar.Apply(person);
        using var signedIn = await SendAsync("/caller", jar.Header);
        jar.Apply(signedIn);
        using var late = await SendAsync("/start", stale, method: HttpMethod.Post, guestKey: key);

        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, late.StatusCode);
        // The guest the provider made for it, which nothing holds, revoked.
        Assert.Contains(_asked, a => a.Contains("token=guest-refresh", StringComparison.Ordinal));
        Assert.Equal("Person", await (await SendAsync("/caller", jar.Header)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_reservations_answer_and_its_guests_answer_both_lost_leave_the_guest_the_browsers()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        _time.Advance(TimeSpan.FromSeconds(1));
        _ = await SignInFromAsync(jar.Header);
        var key = Guid.CreateVersion7().ToString();

        using var lost = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(reserving);
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, lost.StatusCode);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.Equal("g1", await (await SendAsync("/me", jar.Header)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_browser_that_signed_out_starts_its_next_guest_in_a_credential_reserved_first()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        using var left = await SendAsync("/leave", jar.Header, method: HttpMethod.Post);
        jar.Apply(left);
        var key = Guid.CreateVersion7().ToString();

        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(reserving);
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, reserving.StatusCode);
        Assert.Equal("Guest:guest-access", await made.Content.ReadAsStringAsync(Ct));
        Assert.Equal("g1", await (await SendAsync("/me", jar.Header)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_guest_start_on_its_way_with_a_reservation_the_browser_then_signed_out_of_makes_nothing()
    {
        var gate = new TaskCompletionSource();
        _provider = async form =>
        {
            if (form.Contains("grant_type=urn", StringComparison.Ordinal))
            {
                await gate.Task;
            }
            return await Guests(form);
        };
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        using var left = await SendAsync("/leave", jar.Header, method: HttpMethod.Post);
        jar.Apply(left);
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post);
        jar.Apply(reserving);

        var starting = SendAsync("/start", jar.Header, method: HttpMethod.Post);
        await Task.Delay(100, Ct);
        using var again = await SendAsync("/leave", jar.Header, method: HttpMethod.Post);
        jar.Apply(again);
        gate.SetResult();
        using var started = await starting;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, started.StatusCode);
        Assert.Contains(_asked, a => a.Contains("token=guest-refresh", StringComparison.Ordinal));
        Assert.Equal("none", await (await SendAsync("/caller", jar.Header)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_callback_from_a_moved_session_takes_over_its_unpresented_successor_without_revoking_it_and_never_one_presented()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        var first = jar.Header;
        _time.Advance(TimeSpan.FromSeconds(1));
        _ = await SignInFromAsync(first);
        // Two callbacks in a row whose answers are lost, each bound to the moved session as it then read.
        _ = await SignInFromAsync(first, await EpochAsync(first));
        _ = await SignInFromAsync(first, await EpochAsync(first));

        Assert.DoesNotContain(_asked, a => a.Contains("token_type_hint", StringComparison.Ordinal));

        // One the browser presented is the browser's: a callback from the session it moved on from loses.
        var presented = new Jar();
        presented.Put(first);
        presented.Apply(await SignInFromAsync(first, await EpochAsync(first)));
        using var seen = await SendAsync("/caller", presented.Header);
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = first;
        var sessions = WebSessions.Of(http);
        var stale = await sessions.LoadAsync(http);
        var properties = new AuthenticationProperties();
        properties.StoreTokens([new() { Name = "access_token", Value = "late-access" }]);

        Assert.Equal("Person", await seen.Content.ReadAsStringAsync(Ct));
        Assert.False(await sessions.BeginAsync(http, new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity("test")), properties,
            stale, stale.State!.Epoch));
    }

    [Fact]
    public async Task A_moved_sessions_record_is_kept_as_long_as_its_successors()
    {
        await WebAsync();
        string before;
        await using (var signing = _web!.Services.CreateAsyncScope())
        {
            // A session an hour long, moved on by a sign-in that lasts its whole lifetime.
            var http = new DefaultHttpContext { RequestServices = signing.ServiceProvider };
            var properties = new AuthenticationProperties { ExpiresUtc = _time.GetUtcNow().AddHours(1) };
            properties.StoreTokens([new() { Name = "access_token", Value = "first-access" }]);
            await http.SignInAsync(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme,
                new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", "ada")], "test", "sub", null)), properties);
            before = string.Join("; ", Microsoft.Net.Http.Headers.SetCookieHeaderValue.ParseList([.. http.Response.Headers.SetCookie.OfType<string>()]).Select(c => $"{c.Name}={c.Value}"));
        }
        _time.Advance(TimeSpan.FromSeconds(1));
        var successor = new Jar();
        successor.Apply(await SignInFromAsync(before));
        // Past the old session's own end and the day its record would have been kept after it; its successor lives on.
        _time.Advance(TimeSpan.FromDays(2));

        await using var scope = _web!.Services.CreateAsyncScope();
        var read = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        read.Request.Headers.Cookie = before;
        Assert.Equal(await IdAsync(successor.Header), (await WebSessions.Of(read).LoadAsync(read)).State?.MovedTo);
    }

    [Fact]
    public async Task A_form_sent_again_after_its_guests_answer_was_lost_is_answered_with_that_guest_and_a_new_form_makes_another()
    {
        _provider = Guests;
        await WebAsync();
        var key = Guid.CreateVersion7().ToString();

        using var made = await SendAsync("/start", cookie: null, method: HttpMethod.Post, guestKey: key);
        using var again = await SendAsync("/start", cookie: null, method: HttpMethod.Post, guestKey: key);
        using var andAgain = await SendAsync("/start", cookie: null, method: HttpMethod.Post, guestKey: key);
        var once = GuestsAsked;
        using var me = await SendAsync("/me", Kept(andAgain));
        using var presentedSince = await SendAsync("/start", cookie: null, method: HttpMethod.Post, guestKey: key);
        using var another = await SendAsync("/start", cookie: null, method: HttpMethod.Post);
        using var keyless = await SendAsync("/start", cookie: null, method: HttpMethod.Post, htmx: true, guestKey: "");

        Assert.All(new[] { made, again, andAgain }, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        // One guest, its own credential given back each time the form came again.
        Assert.Equal(1, once);
        Assert.Equal(Credential(made), Credential(again));
        Assert.Equal(Credential(made), Credential(andAgain));
        Assert.Equal("g1", await me.Content.ReadAsStringAsync(Ct));
        // Once the browser presented it, the key gives it to no one else.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, presentedSince.StatusCode);
        Assert.Equal(HttpStatusCode.OK, another.StatusCode);
        Assert.NotEqual(Credential(made), Credential(another));
        Assert.Equal((HttpStatusCode.BadRequest, LeveeErrors.GuestKeyMissing), (keyless.StatusCode, Code(await keyless.Content.ReadAsStringAsync(Ct))));
        Assert.Equal(2, GuestsAsked);
    }

    private async Task<string> IdAsync(string cookie)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        return (await WebSessions.Of(http).LoadAsync(http)).Selected!.Id;
    }

    [Fact]
    public async Task A_sign_out_of_a_session_already_ended_refuses_the_sign_in_its_end_started()
    {
        _provider = _ => Task.FromResult(Refused());
        await WebAsync(recheck: TimeSpan.Zero);
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using var ended = await SendAsync("/anyone", cookie, htmx: true);
        var endedEpoch = await EpochAsync(cookie);
        // The browser no one by now, its endpoint's sign-out reached.
        _time.Advance(WebSessions.EndedFor);

        using var left = await SendAsync("/leave", cookie, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, left.StatusCode);
        Assert.NotEqual(endedEpoch, await EpochAsync(cookie));
    }

    private async Task<string> EpochAsync(string cookie)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        return (await WebSessions.Of(http).LoadAsync(http)).State!.Epoch;
    }
}
