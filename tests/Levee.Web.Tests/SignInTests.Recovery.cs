using System.Net;
using System.Security.Claims;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Levee.Web.Tests;

/// <summary>
/// A browser whose answers arrive late, out of order or never: a guest's first write is always under a credential the browser
/// held before it, so nothing it receives later takes that work away or signs a signed-out guest back in, and a form sent
/// again after its answer was lost is answered with the guest it made.
/// </summary>
public sealed partial class SignInTests
{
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
            foreach (var set in SetCookieHeaderValue.ParseList([.. setCookies]))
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

    /// <summary>
    /// A person's sign-in from the browser's session (<paramref name="cookie"/>), as its callback writes it (bound to
    /// <paramref name="epoch"/>, the session its challenge began from): the answer's cookies, held.
    /// </summary>
    private async Task<IReadOnlyList<string>> SignInFromAsync(string cookie, string? epoch = null, bool begins = true)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var properties = new AuthenticationProperties();
        LeveeSignIn.Begin(properties, _time.GetUtcNow(), scope.ServiceProvider.GetRequiredService<LeveeSignInOptions>());
        properties.StoreTokens([new() { Name = "access_token", Value = "person-access" }, new() { Name = "refresh_token", Value = "person-refresh" },
            new() { Name = "expires_at", Value = _time.GetUtcNow().AddMinutes(15).ToString("o", System.Globalization.CultureInfo.InvariantCulture) }]);
        properties.ExpiresUtc = _time.GetUtcNow() + TimeSpan.FromDays(14);
        var person = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "pat"), new Claim("levee_caller", "person")], "test", "sub", null));
        var sessions = WebSessions.Of(http);
        Assert.Equal(begins, await sessions.BeginAsync(http, person, properties, await sessions.LoadAsync(http), epoch));
        return [.. http.Response.Headers.SetCookie.OfType<string>()];
    }

    private int _guests;

    /// <summary>The guest grant answered with a guest of its own each time, a guest's end and a revocation; the guest grant's forms counted.</summary>
    private Func<string, Task<HttpResponseMessage>> Guests => form => Task.FromResult(form.Contains("grant_type=urn", StringComparison.Ordinal)
        ? GuestAnswer(subject: "g" + Interlocked.Increment(ref _guests), refresh: "guest-refresh-" + _guests)
        : form.Contains("token_type_hint", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.OK)
        : form.Contains("id_token=", StringComparison.Ordinal) ? Ended()
        : Tokens("next-access", "next-refresh", 900));

    private int GuestsAsked => Asked.Count(a => a.Contains("grant_type=urn", StringComparison.Ordinal));

    private bool RevokedAny(string prefix) => Asked.Any(a => a.Contains("token_type_hint", StringComparison.Ordinal) && a.Contains("token=" + prefix, StringComparison.Ordinal));

    /// <summary>A guest start answered by the browser sending its form again, the credential just reserved for its guest with it.</summary>
    private static void AssertSentAgain(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal("?levee_reserved=1", response.Headers.Location?.OriginalString);
    }

    private static string? Code(string body) => System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("code").GetString();

    /// <summary>The credential a response wrote, by its name: its value is sealed afresh each time it's written.</summary>
    private static string Credential(HttpResponseMessage response) => Kept(response)[..Kept(response).IndexOf('=', StringComparison.Ordinal)];

    private async Task<string> MeAsync(string cookie) => await (await SendAsync("/me", cookie)).Content.ReadAsStringAsync(Ct);

    private async Task<string> CallerAsync(string cookie) => await (await SendAsync("/caller", cookie)).Content.ReadAsStringAsync(Ct);

    /// <summary>A person signed in from the browser's session, its answer held; the browser holding the session it moved on from.</summary>
    private async Task<(Jar Jar, IReadOnlyList<string> Person)> MovedOnAsync()
    {
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        _time.Advance(TimeSpan.FromSeconds(1));
        return (jar, await SignInFromAsync(jar.Header));
    }

    [Fact]
    public async Task A_guest_started_while_a_sign_in_answer_is_late_keeps_its_note_when_that_answer_arrives()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, person) = await MovedOnAsync();
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();

        // Another tab's funnel, sent with the old session alone: nothing made, a credential reserved for the guest.
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post, htmx: true, guestKey: key);
        jar.Apply(reserving);
        var asked = GuestsAsked;
        // The form sent again: the guest and its note, under the reservation the browser holds. Its answer is lost.
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        // The person's sign-in arrives last, deleting the old session's cookie.
        jar.Apply(person);
        using var after = await SendAsync("/me", jar.Header);
        jar.Apply(after);
        var latePerson = new Jar();
        latePerson.Apply(person);

        AssertSentAgain(reserving);
        Assert.Equal(0, asked);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        var guest = await after.Content.ReadAsStringAsync(Ct);
        Assert.Equal([guest], _notes);
        Assert.Equal("none", await CallerAsync(latePerson.Header));
    }

    [Fact]
    public async Task A_guest_signed_out_before_a_late_sign_in_answer_arrives_stays_signed_out()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, person) = await MovedOnAsync();
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key));
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(made);

        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        jar.Apply(person);

        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.Equal("none", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_sign_in_answer_the_browser_presented_first_is_never_taken_over_by_a_stale_guest_start()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, person) = await MovedOnAsync();
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key));
        var stale = jar.Header;

        // The person's answer arrives and the browser presents it; the tab's form, sent before, arrives after.
        jar.Apply(person);
        using var signedIn = await SendAsync("/caller", jar.Header);
        jar.Apply(signedIn);
        using var late = await SendAsync("/start", stale, method: HttpMethod.Post, guestKey: key);

        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, late.StatusCode);
        // The reservation was retired as the browser presented its live session: no guest asked for, its cookie deleted.
        Assert.Equal(0, GuestsAsked);
        Assert.True(Cleared(late));
        Assert.Empty(_notes);
        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_reservations_answer_and_its_guests_answer_both_lost_leave_the_guest_and_its_note_the_browsers()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, _) = await MovedOnAsync();
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();

        using var lost = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(reserving);
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);

        AssertSentAgain(lost);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.Equal([await MeAsync(jar.Header)], _notes);
    }

    [Fact]
    public async Task A_browser_that_signed_out_starts_its_next_guest_in_a_credential_reserved_first()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();

        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(reserving);
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);

        AssertSentAgain(reserving);
        Assert.Equal("Guest:guest-access", await made.Content.ReadAsStringAsync(Ct));
        Assert.Equal([await MeAsync(jar.Header)], _notes);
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
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post));

        var starting = SendAsync("/start", jar.Header, method: HttpMethod.Post);
        await UntilAsync(() => Task.FromResult(GuestsAsked == 1));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        gate.SetResult();
        using var started = await starting;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, started.StatusCode);
        Assert.True(RevokedAny("guest-refresh-1"));
        Assert.Empty(_notes);
        Assert.Equal("none", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_sign_out_that_read_a_reservation_a_guest_start_used_meanwhile_leaves_that_guests_credential()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post));
        await using var scope = _web!.Services.CreateAsyncScope();
        var leaving = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        leaving.Request.Headers.Cookie = jar.Header;
        var sessions = WebSessions.Of(leaving);
        Assert.NotNull((await sessions.LoadAsync(leaving)).Reservation);

        // The guest start lands between the sign-out's read and its write.
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post);
        await sessions.EndAsync(leaving, WebSessions.SignedOut);
        jar.Apply(leaving.Response.Headers.SetCookie.OfType<string>());

        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.Equal([await MeAsync(jar.Header)], _notes);
    }

    [Fact]
    public async Task A_sign_out_retires_every_reservation_the_browser_sent_and_a_later_try_reserves_afresh()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        var signedOut = jar.Header;
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post));
        var first = jar.Header;
        // Another tab's form, sent before the first reservation arrived: a second reservation.
        jar.Apply(await SendAsync("/start", signedOut, method: HttpMethod.Post));

        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        using var stale = await SendAsync("/start", first, method: HttpMethod.Post);
        using var again = await SendAsync("/start", jar.Header, method: HttpMethod.Post);

        // Sent before the sign-out that retired its reservation: never sent round again into a guest after it.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, stale.StatusCode);
        Assert.Null(stale.Headers.Location);
        Assert.Empty(_notes);
        // No reservation left in the browser: this try reserves anew, and no guest was asked for.
        AssertSentAgain(again);
        Assert.Equal(0, GuestsAsked);
    }

    [Fact]
    public async Task A_reservation_whose_session_was_signed_out_again_since_is_retired_and_the_next_try_reserves_afresh()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        var signedOut = jar.Header;
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key));
        // A tab's sign-out sent with the old session alone moves its epoch on: the reservation was made against the one before.
        using var _ = await SendAsync("/leave", signedOut, method: HttpMethod.Post);

        // The same form throughout.
        using var lost = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(lost);
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(reserving);
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, lost.StatusCode);
        Assert.True(Cleared(lost));
        AssertSentAgain(reserving);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.Equal([await MeAsync(jar.Header)], _notes);
    }

    [Fact]
    public async Task A_callback_from_a_moved_session_takes_over_its_unpresented_successor_without_revoking_it_and_never_one_presented()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, _) = await MovedOnAsync();
        var first = jar.Header;
        // Two callbacks in a row whose answers are lost, each bound to the moved session as it then read.
        _ = await SignInFromAsync(first, await EpochAsync(first));
        _ = await SignInFromAsync(first, await EpochAsync(first));

        Assert.DoesNotContain(Asked, a => a.Contains("token_type_hint", StringComparison.Ordinal));

        // One the browser presented is the browser's: a callback from the session it moved on from loses.
        var presented = new Jar();
        presented.Put(first);
        presented.Apply(await SignInFromAsync(first, await EpochAsync(first)));
        Assert.Equal("Person", await CallerAsync(presented.Header));
        _ = await SignInFromAsync(first, await EpochAsync(first), begins: false);
    }

    [Fact]
    public async Task A_callback_interrupted_between_its_writes_leaves_the_next_sign_in_free_to_begin()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, _) = await MovedOnAsync();
        var writes = 0;
        // The callback writes its session, takes over the unpresented one, then dies before moving the browser's own on.
        _sessions!.BeforeWrite = () => Interlocked.Increment(ref writes) >= 3 ? throw new HttpRequestException("The store went away.") : Task.CompletedTask;
        _ = await SignInFromAsync(jar.Header, await EpochAsync(jar.Header), begins: false);
        _sessions.BeforeWrite = null;

        jar.Apply(await SignInFromAsync(jar.Header, await EpochAsync(jar.Header)));

        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_person_signs_in_from_a_credential_whose_record_was_swept()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        await using (var signing = _web!.Services.CreateAsyncScope())
        {
            var http = new DefaultHttpContext { RequestServices = signing.ServiceProvider };
            var properties = new AuthenticationProperties { ExpiresUtc = _time.GetUtcNow().AddHours(1) };
            properties.StoreTokens([new() { Name = "access_token", Value = "first-access" }]);
            await http.SignInAsync(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "ada")], "test", "sub", null)), properties);
            jar.Apply(http.Response.Headers.SetCookie.OfType<string>());
        }
        _time.Advance(TimeSpan.FromDays(2));

        jar.Apply(await SignInFromAsync(jar.Header, WebSessions.Absent));

        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_moved_sessions_record_is_kept_as_long_as_its_successors()
    {
        await WebAsync();
        var before = new Jar();
        await using (var signing = _web!.Services.CreateAsyncScope())
        {
            // A session an hour long, moved on by a sign-in that lasts its whole lifetime.
            var http = new DefaultHttpContext { RequestServices = signing.ServiceProvider };
            var properties = new AuthenticationProperties { ExpiresUtc = _time.GetUtcNow().AddHours(1) };
            properties.StoreTokens([new() { Name = "access_token", Value = "first-access" }]);
            await http.SignInAsync(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "ada")], "test", "sub", null)), properties);
            before.Apply(http.Response.Headers.SetCookie.OfType<string>());
        }
        _time.Advance(TimeSpan.FromSeconds(1));
        var successor = new Jar();
        successor.Apply(await SignInFromAsync(before.Header));
        // Past the old session's own end and the day its record would have been kept after it; its successor lives on.
        _time.Advance(TimeSpan.FromDays(2));

        await using var scope = _web!.Services.CreateAsyncScope();
        var read = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        read.Request.Headers.Cookie = before.Header;
        Assert.Equal(await IdAsync(successor.Header), (await WebSessions.Of(read).LoadAsync(read)).State?.MovedTo);
    }

    [Fact]
    public async Task A_form_sent_again_after_its_guests_answer_was_lost_gets_that_guests_credential_and_a_page_rendered_after_it_was_lost_makes_another()
    {
        _provider = Guests;
        await WebAsync(services: s => s.AddAntiforgery());
        var browser = $"{_web!.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name}=the-browsers";
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();

        using var made = await SendAsync("/start", browser, method: HttpMethod.Post, guestKey: key);
        using var again = await SendAsync("/start", browser, method: HttpMethod.Post, htmx: true, guestKey: key);
        using var andAgain = await SendAsync("/start", browser, method: HttpMethod.Post, htmx: true, guestKey: key);
        using var presented = await SendAsync("/start", $"{browser}; {Kept(andAgain)}", method: HttpMethod.Post, guestKey: key);
        using var presentedSince = await SendAsync("/start", browser, method: HttpMethod.Post, htmx: true, guestKey: key);
        // A page rendered after the browser presented its guest, later than any two replicas' clocks disagree by, sent with none:
        // the browser lost it.
        _time.Advance(WebSessions.ClockSkew + TimeSpan.FromSeconds(1));
        using var another = await SendAsync("/start", browser, method: HttpMethod.Post);
        using var keyless = await SendAsync("/start", browser, method: HttpMethod.Post, htmx: true, guestKey: "");
        using var notAKey = await SendAsync("/start", browser, method: HttpMethod.Post, htmx: true, guestKey: "same-for-everyone");

        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        // Its own credential given back, and the request run as it, its session holding as any does.
        Assert.All(new[] { again, andAgain }, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(Credential(made), Credential(again));
        Assert.Equal(Credential(made), Credential(andAgain));
        Assert.Equal("Guest:guest-access", await presented.Content.ReadAsStringAsync(Ct));
        // Once the browser presented it, a form rendered before gives it to no one.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, presentedSince.StatusCode);
        Assert.False(presentedSince.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.OK, another.StatusCode);
        Assert.NotEqual(Credential(made), Credential(another));
        Assert.Equal((HttpStatusCode.BadRequest, LeveeErrors.GuestKeyMissing), (keyless.StatusCode, Code(await keyless.Content.ReadAsStringAsync(Ct))));
        Assert.Equal(HttpStatusCode.BadRequest, notAKey.StatusCode);
        Assert.Equal(2, GuestsAsked);
        // Each try ran as the one guest, the endpoint's write keyed by the form as the example's is; the new form, another.
        Assert.Equal(["g1", "g1", "g1", "g1", "g2"], _notes.Order());
    }

    [Fact]
    public async Task A_browsers_guest_is_given_back_to_that_browser_alone()
    {
        _provider = Guests;
        await WebAsync(services: s => s.AddAntiforgery());
        var antiforgery = _web!.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name!;
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();

        using var made = await SendAsync("/start", $"{antiforgery}=browser-a", method: HttpMethod.Post, guestKey: key);
        using var elsewhere = await SendAsync("/start", $"{antiforgery}=browser-b", method: HttpMethod.Post, htmx: true, guestKey: key);
        using var unbound = await SendAsync("/start", cookie: null, method: HttpMethod.Post, htmx: true, guestKey: key, browser: null);
        using var back = await SendAsync("/start", $"{antiforgery}=browser-a", method: HttpMethod.Post, htmx: true, guestKey: key);
        // A browser with no antiforgery cookie can't be told from another: no guest is made under a key it couldn't give back.
        using var bare = await SendAsync("/start", cookie: null, method: HttpMethod.Post, htmx: true, guestKey: Guid.CreateVersion7(_time.GetUtcNow()).ToString(), browser: null);

        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        // Another browser, whatever key its form carries, is a visitor of its own: never given this one's guest.
        Assert.Equal(HttpStatusCode.OK, elsewhere.StatusCode);
        Assert.NotEqual(Credential(made), Credential(elsewhere));
        Assert.Equal(HttpStatusCode.BadRequest, unbound.StatusCode);
        Assert.Null(SessionCookie(unbound));
        Assert.Equal(Credential(made), Credential(back));
        Assert.Equal((HttpStatusCode.BadRequest, LeveeErrors.GuestKeyMissing), (bare.StatusCode, Code(await bare.Content.ReadAsStringAsync(Ct))));
        Assert.Null(SessionCookie(bare));
        Assert.Equal(2, GuestsAsked);
    }

    [Fact]
    public async Task Two_tries_under_one_form_key_whose_first_outlived_its_claim_make_one_guest()
    {
        var gate = new TaskCompletionSource();
        var grants = 0;
        _provider = async form =>
        {
            if (form.Contains("grant_type=urn", StringComparison.Ordinal) && Interlocked.Increment(ref grants) == 1)
            {
                await gate.Task;
            }
            return await Guests(form);
        };
        await WebAsync();
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();

        var first = SendAsync("/start", cookie: null, method: HttpMethod.Post, htmx: true, guestKey: key);
        await UntilAsync(() => Task.FromResult(GuestsAsked == 1));
        _time.Advance(TimeSpan.FromMinutes(3));
        using var second = await SendAsync("/start", cookie: null, method: HttpMethod.Post, guestKey: key);
        gate.SetResult();
        using var late = await first;

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, late.StatusCode);
        Assert.Null(SessionCookie(late));
        Assert.Single(_notes);
    }

    [Fact]
    public async Task A_guest_the_store_may_have_kept_is_never_revoked_and_its_form_sent_again_finds_it()
    {
        _provider = Guests;
        await WebAsync(services: s => s.AddAntiforgery());
        var browser = $"{_web!.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name}=the-browsers";
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();
        var writes = 0;
        // The guest's credential kept, its answer lost, and the store unable to say so when asked again.
        _sessions!.AfterWrite = () =>
        {
            if (Interlocked.Increment(ref writes) == 2)
            {
                _sessions.BeforeRead = () => throw new HttpRequestException("The store went away.");
                throw new HttpRequestException("The store's answer was lost.");
            }
        };

        using var unsure = await SendAsync("/start", browser, method: HttpMethod.Post, htmx: true, guestKey: key);
        (_sessions.AfterWrite, _sessions.BeforeRead) = (null, null);
        _time.Advance(TimeSpan.FromMinutes(3));
        using var again = await SendAsync("/start", browser, method: HttpMethod.Post, htmx: true, guestKey: key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, unsure.StatusCode);
        Assert.False(RevokedAny("guest-refresh"));
        Assert.Equal(1, GuestsAsked);
        Assert.Equal("g1", await MeAsync($"{browser}; {Kept(again)}"));
    }

    [Fact]
    public async Task A_reservation_a_newer_sign_in_from_the_same_session_overtook_makes_nothing_and_that_sign_in_is_the_browsers()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, _) = await MovedOnAsync();
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key));
        // A sign-in's callback from the same session, begun after the reservation, its answer late.
        var newer = await SignInFromAsync(jar.Header, await EpochAsync(jar.Header));

        using var consumed = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(consumed);
        jar.Apply(newer);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, consumed.StatusCode);
        Assert.Empty(_notes);
        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_callback_that_lost_its_sessions_epoch_takes_nothing_from_the_one_that_won_it()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, _) = await MovedOnAsync();
        var bound = await EpochAsync(jar.Header);

        var won = await SignInFromAsync(jar.Header, bound);
        _ = await SignInFromAsync(jar.Header, bound, begins: false);
        jar.Apply(won);

        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_sign_out_retires_a_reservation_the_browser_sent_beneath_the_session_it_reads()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post));
        var reserved = jar.Header;
        // A later credential the browser holds, moved on elsewhere: the one read, the reservation beneath it unread.
        _time.Advance(TimeSpan.FromSeconds(1));
        var later = await SessionAsync(TimeSpan.FromMinutes(15));
        await ChangeAsync(later, s => s with { MovedTo = "elsewhere", Ticket = null });
        jar.Put(later);
        var beforeLeave = jar.Header;

        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        using var stale = await SendAsync("/start", reserved, method: HttpMethod.Post);
        // The same, its retired reservation beneath the later credential.
        using var staleBeneath = await SendAsync("/start", beforeLeave, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, stale.StatusCode);
        Assert.Null(stale.Headers.Location);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, staleBeneath.StatusCode);
        Assert.Null(staleBeneath.Headers.Location);
        Assert.Equal(0, GuestsAsked);
        Assert.Empty(_notes);
    }

    [Fact]
    public async Task A_callback_paused_after_its_sessions_turn_takes_nothing_from_a_later_one_that_finished()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, _) = await MovedOnAsync();
        var writes = 0;
        var paused = new TaskCompletionSource();
        var resume = new TaskCompletionSource();
        // The first callback writes its session and takes the moved session's turn, then waits before taking anything over.
        _sessions!.BeforeWrite = async () =>
        {
            if (Interlocked.Increment(ref writes) == 3)
            {
                _sessions.BeforeWrite = null;
                paused.SetResult();
                await resume.Task;
            }
        };
        var first = SignInFromAsync(jar.Header, await EpochAsync(jar.Header), begins: false);
        await paused.Task.WaitAsync(Ct);
        // A later challenge, bound to the turn the first one took, finishes; only its answer reaches the browser.
        var later = await SignInFromAsync(jar.Header, await EpochAsync(jar.Header));
        resume.SetResult();
        _ = await first;
        jar.Apply(later);

        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_reservation_a_stale_tab_made_beside_a_live_session_is_retired_and_its_guest_start_makes_nothing()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        var signedOut = jar.Header;
        _time.Advance(TimeSpan.FromSeconds(1));
        jar.Apply(await SignInFromAsync(jar.Header, await EpochAsync(jar.Header)));
        // A tab's form, sent with the signed-out session alone, answered after the person signed in: a reservation beside them.
        _time.Advance(TimeSpan.FromSeconds(1));
        using var reserving = await SendAsync("/start", signedOut, method: HttpMethod.Post);
        jar.Apply(reserving);
        var stale = signedOut + "; " + Kept(reserving);

        using var signedIn = await SendAsync("/caller", jar.Header);
        using var late = await SendAsync("/start", stale, method: HttpMethod.Post);
        jar.Apply(late);

        Assert.Equal("Person", await signedIn.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, late.StatusCode);
        Assert.Equal(0, GuestsAsked);
        Assert.Empty(_notes);
        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_form_key_moves_to_a_reservation_only_once_the_credential_it_named_can_no_longer_be_written()
    {
        var gate = new TaskCompletionSource();
        var grants = 0;
        _provider = async form =>
        {
            if (form.Contains("grant_type=urn", StringComparison.Ordinal) && Interlocked.Increment(ref grants) == 1)
            {
                await gate.Task;
            }
            return await Guests(form);
        };
        await WebAsync();
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();
        // The form's first try, with no credential, slow at the provider.
        var slow = SendAsync("/start", cookie: null, method: HttpMethod.Post, htmx: true, guestKey: key);
        await UntilAsync(() => Task.FromResult(GuestsAsked == 1));
        // Meanwhile the browser holds a reservation, and the same form is sent again with it past the first try's claim.
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post));
        _time.Advance(TimeSpan.FromMinutes(3));
        using var made = await SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        gate.SetResult();
        using var late = await slow;

        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, late.StatusCode);
        Assert.Null(SessionCookie(late));
        Assert.Equal([await MeAsync(jar.Header)], _notes);
    }

    [Fact]
    public async Task A_guest_written_into_its_reservation_with_its_answer_lost_and_unread_is_never_revoked()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post));
        var writes = 0;
        // The guest start's third write is the reservation's own: kept, its answer lost, the store then unable to say so.
        _sessions!.AfterWrite = () =>
        {
            if (Interlocked.Increment(ref writes) == 3)
            {
                _sessions.BeforeRead = () => throw new HttpRequestException("The store went away.");
                throw new HttpRequestException("The store's answer was lost.");
            }
        };

        using var unsure = await SendAsync("/start", jar.Header, method: HttpMethod.Post);
        (_sessions.AfterWrite, _sessions.BeforeRead) = (null, null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, unsure.StatusCode);
        Assert.False(RevokedAny("guest-refresh"));
        Assert.Equal("g1", await MeAsync(jar.Header));
    }

    [Fact]
    public async Task A_recovery_never_follows_a_takeover_a_recovery_from_another_session_made()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, person) = await MovedOnAsync();
        var origin = jar.Header;
        var moved = new Jar();
        moved.Apply(person);
        // A first recovery from the old session takes the person's unpresented sign-in over; its own answer is lost.
        var takenOver = Base64UrlEncoderKey((await StateAsync(origin))!.MovedTo!);
        _ = await SignInFromAsync(origin, await EpochAsync(origin));
        // A second, from the same session, held as it follows the first's takeover, before it reads what the first wrote.
        var held = new TaskCompletionSource();
        var reached = new TaskCompletionSource();
        var following = false;
        _sessions!.OnRead = async key =>
        {
            if (key == takenOver)
            {
                following = true;
            }
            else if (following && !reached.Task.IsCompleted)
            {
                reached.SetResult();
                await held.Task;
            }
        };
        var second = SignInFromAsync(origin, await EpochAsync(origin), begins: false);
        await reached.Task.WaitAsync(Ct);
        _sessions.OnRead = null;
        // Meanwhile the browser presents the person's sign-in after all, and recovers from it.
        Assert.Equal("none", await CallerAsync(moved.Header));
        var fromMoved = await SignInFromAsync(moved.Header, await EpochAsync(moved.Header));
        held.SetResult();
        _ = await second;
        moved.Apply(fromMoved);

        Assert.Equal("Person", await CallerAsync(moved.Header));
    }

    private static string Base64UrlEncoderKey(string id) =>
        Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id)));

    [Fact]
    public async Task A_form_key_retires_the_unused_reservation_it_named_before_it_names_another()
    {
        var gate = new TaskCompletionSource();
        var grants = 0;
        _provider = async form =>
        {
            if (form.Contains("grant_type=urn", StringComparison.Ordinal) && Interlocked.Increment(ref grants) == 1)
            {
                await gate.Task;
            }
            return await Guests(form);
        };
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        var signedOut = jar.Header;
        using var first = await SendAsync("/start", signedOut, method: HttpMethod.Post);
        using var second = await SendAsync("/start", signedOut, method: HttpMethod.Post);
        var (withFirst, withSecond) = ($"{signedOut}; {Kept(first)}", $"{signedOut}; {Kept(second)}");
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();

        var slow = SendAsync("/start", withFirst, method: HttpMethod.Post, htmx: true, guestKey: key);
        await UntilAsync(() => Task.FromResult(GuestsAsked == 1));
        _time.Advance(TimeSpan.FromMinutes(3));
        using var made = await SendAsync("/start", withSecond, method: HttpMethod.Post, guestKey: key);
        BrowserSession firstRead;
        await using (var scope = _web!.Services.CreateAsyncScope())
        {
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers.Cookie = Kept(first);
            firstRead = await WebSessions.Of(http).LoadAsync(http);
        }
        gate.SetResult();
        using var late = await slow;

        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        // The reservation the key named first, retired before the key moved: no guest start can use it.
        Assert.Null(firstRead.Reservation);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, late.StatusCode);
        Assert.Single(_notes);
    }

    [Fact]
    public async Task A_write_whose_answer_was_lost_under_a_record_another_changed_since_is_reported_as_maybe_landed()
    {
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var sessions = WebSessions.Of(http);
        var credential = (await sessions.LoadAsync(http)).Selected!;
        _sessions!.AfterWrite = () =>
        {
            _sessions.AfterWrite = null;
            // Another request changes the record before this one reads it again.
            _sessions.BeforeRead = () =>
            {
                _sessions.BeforeRead = null;
                ChangeAsync(cookie, s => s with { Generation = s.Generation + 1 }).GetAwaiter().GetResult();
            };
            throw new HttpRequestException("The store's answer was lost.");
        };

        var updated = await sessions.UpdateAsync(credential, null, s => s.Generation != 0 ? null : s with { Uncertain = true }, Ct);

        Assert.False(updated.Written);
        Assert.True(updated.Ambiguous);
    }

    [Fact]
    public async Task A_guest_whose_credential_the_store_kept_but_whose_answer_it_lost_is_made_once_and_never_revoked()
    {
        _provider = Guests;
        await WebAsync();
        var writes = 0;
        // The second write, the guest's credential: kept, its answer lost.
        _sessions!.AfterWrite = () =>
        {
            if (Interlocked.Increment(ref writes) == 2)
            {
                throw new HttpRequestException("The store's answer was lost.");
            }
        };

        using var made = await SendAsync("/start", cookie: null, method: HttpMethod.Post);
        _sessions.AfterWrite = null;

        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.False(RevokedAny("guest-refresh"));
        Assert.Equal([await MeAsync(Kept(made))], _notes);
    }
}
