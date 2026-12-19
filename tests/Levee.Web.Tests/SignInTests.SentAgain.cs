using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Levee.Web.Tests;

/// <summary>
/// A guest start that reserves its guest's credential (the browser holding a session that isn't live) answered by the browser
/// sending its form again: a 307 to the address it posted to, the reservation's cookie with it, nothing else, sent round once
/// at most; an app's own answer to the failure is left as it is.
/// </summary>
public sealed partial class SignInTests
{
    [Fact]
    public async Task A_guest_start_that_reserved_its_guests_credential_is_sent_again_by_the_browser_to_the_address_it_posted_to()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();

        using var sent = await SendAsync("/start?step=first&say=x%20y&say=z", jar.Header, method: HttpMethod.Post, guestKey: key);
        jar.Apply(sent);
        using var again = await SendAsync("/start" + sent.Headers.Location!.OriginalString, jar.Header, method: HttpMethod.Post, guestKey: key);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, sent.StatusCode);
        Assert.Equal("?step=first&say=x%20y&say=z&levee_reserved=1", sent.Headers.Location!.OriginalString);
        Assert.Empty(await sent.Content.ReadAsByteArrayAsync(Ct));
        Assert.NotNull(SessionCookie(sent));
        Assert.Contains("no-store", sent.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.Equal("Guest:guest-access", await again.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, GuestsAsked);
        Assert.Equal([await MeAsync(jar.Header)], _notes);
    }

    [Fact]
    public async Task A_guest_start_htmx_sends_is_sent_again_with_nothing_in_its_body()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));

        using var sent = await SendAsync("/start", jar.Header, htmx: true, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, sent.StatusCode);
        Assert.Equal("?levee_reserved=1", sent.Headers.Location!.OriginalString);
        Assert.Empty(await sent.Content.ReadAsByteArrayAsync(Ct));
        Assert.Null(sent.Content.Headers.ContentType);
    }

    [Fact]
    public async Task A_guest_start_sent_again_that_still_presents_no_reservation_is_answered_unavailable_and_never_sent_round_again()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        using var sent = await SendAsync("/start", jar.Header, method: HttpMethod.Post);

        // A client that kept the reservation's cookie from nothing: its session's and its antiforgery cookie alone.
        using var again = await SendAsync("/start" + sent.Headers.Location!.OriginalString, jar.Header, htmx: true, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, sent.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, again.StatusCode);
        Assert.Equal(LeveeErrors.GuestUnavailable, Code(await again.Content.ReadAsStringAsync(Ct)));
        Assert.Null(again.Headers.Location);
        Assert.Equal(0, GuestsAsked);
        Assert.Empty(_notes);
    }

    [Fact]
    public async Task A_guest_start_sent_again_after_someone_signed_in_meanwhile_never_goes_on_as_them()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        using var sent = await SendAsync("/start", jar.Header, method: HttpMethod.Post);
        jar.Apply(sent);
        // Another tab's sign-in lands before the browser sends the form again.
        _time.Advance(TimeSpan.FromSeconds(1));
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));

        using var again = await SendAsync("/start" + sent.Headers.Location!.OriginalString, jar.Header, htmx: true, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, sent.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal(LeveeErrors.AntiforgeryInvalid, Code(await again.Content.ReadAsStringAsync(Ct)));
        Assert.Empty(_notes);
        Assert.Equal(0, GuestsAsked);
    }

    [Fact]
    public async Task A_guest_start_sent_again_under_the_webs_own_antiforgery_check_after_someone_signed_in_is_refused_never_an_error()
    {
        _provider = Guests;
        await WebAsync(map: web =>
        {
            web.UseAntiforgery();
            web.MapPost("/checked-start", async (HttpContext http) =>
            {
                var started = await http.SignInAsGuestAsync();
                return started.IsSuccess ? Results.Text("started") : LeveeResults.Failure(started.Error!);
            }).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());
        });
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        var (header, token) = Browsed(jar.Header);
        var key = Guid.CreateVersion7(_time.GetUtcNow()).ToString();
        using var client = _web!.GetTestClient();
        HttpRequestMessage Form(string at, string cookies)
        {
            var post = new HttpRequestMessage(HttpMethod.Post, "https://web.test" + at)
            {
                Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token!), KeyValuePair.Create("idempotency-key", key)]),
            };
            post.Headers.Add("Cookie", cookies);
            return post;
        }
        using var sent = await client.SendAsync(Form("/checked-start", header!), Ct);
        jar.Apply(sent);
        _time.Advance(TimeSpan.FromSeconds(1));
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));

        using var again = await client.SendAsync(Form("/checked-start" + sent.Headers.Location!.OriginalString, Browsed(jar.Header).Header!), Ct);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, sent.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal(0, GuestsAsked);
    }

    [Fact]
    public async Task A_guest_start_sent_again_presenting_neither_its_reservation_nor_its_session_begins_no_guest()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        using var sent = await SendAsync("/start", jar.Header, method: HttpMethod.Post);

        // Its antiforgery cookie alone.
        using var again = await SendAsync("/start" + sent.Headers.Location!.OriginalString, cookie: null, htmx: true, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, sent.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, again.StatusCode);
        Assert.Equal(LeveeErrors.GuestUnavailable, Code(await again.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(0, GuestsAsked);
        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_guest_start_whose_check_of_what_else_the_browser_sent_cant_be_answered_is_never_sent_again(bool unopened)
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        var older = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromSeconds(1));
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        // An earlier session's credential the browser still sends beneath the one it signed out of.
        jar.Put(older);
        var before = _sessions!.Keys.ToHashSet();
        // Once the guest start has written its reservation (its credential and its slot), what it reads of what the browser sent
        // before can't be answered, or can't be opened here.
        bool Reserved() => _sessions.Keys.Count(k => !before.Contains(k)) >= 2;
        if (unopened)
        {
            _sessions.GarbledKey = key => Reserved() && before.Contains(key);
        }
        else
        {
            _sessions.BeforeRead = () =>
            {
                if (Reserved())
                {
                    throw new HttpRequestException("The store went away.");
                }
            };
        }

        using var sent = await SendAsync("/start", jar.Header, htmx: true, method: HttpMethod.Post);
        (_sessions.GarbledKey, _sessions.BeforeRead) = (null, null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, sent.StatusCode);
        Assert.Equal(LeveeErrors.GuestUnavailable, Code(await sent.Content.ReadAsStringAsync(Ct)));
        Assert.Null(sent.Headers.Location);
        Assert.Equal(0, GuestsAsked);
    }

    [Fact]
    public async Task A_guest_start_sent_before_a_sign_out_presenting_a_reservation_this_replica_cant_open_is_never_sent_again()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        var before = _sessions!.Keys.ToHashSet();
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post);
        AssertSentAgain(reserving);
        jar.Apply(reserving);
        var first = jar.Header;
        var reserved = _sessions.Keys.Where(k => !before.Contains(k)).ToHashSet();
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        // Sent before the sign-out retired its reservation, and read where no key ring opens that reservation's record.
        _sessions.GarbledKey = reserved.Contains;

        using var stale = await SendAsync("/start", first, method: HttpMethod.Post);
        _sessions.GarbledKey = null;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, stale.StatusCode);
        Assert.Null(stale.Headers.Location);
        Assert.Equal(0, GuestsAsked);
    }

    [Fact]
    public async Task Another_unavailable_failure_the_same_request_answers_is_never_sent_again()
    {
        _provider = Guests;
        await WebAsync(map: web => web.MapPost("/start-then", async (HttpContext http) =>
        {
            await http.SignInAsGuestAsync();
            return LeveeResults.Failure(Error.Unavailable(LeveeErrors.GuestUnavailable, "Something else couldn't be done."));
        }));
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));

        using var other = await SendAsync("/start-then", jar.Header, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, other.StatusCode);
        Assert.Null(other.Headers.Location);
    }

    [Fact]
    public async Task A_guest_start_whose_app_answers_the_failure_itself_keeps_that_answer()
    {
        _provider = Guests;
        await WebAsync(map: web => web.MapPost("/start-own", async (HttpContext http) =>
            await http.SignInAsGuestAsync() is { IsSuccess: false } refused ? Results.Text(refused.Error!.Code, statusCode: 503) : Results.Text("started")));
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));

        using var own = await SendAsync("/start-own", jar.Header, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, own.StatusCode);
        Assert.Equal(LeveeErrors.GuestUnavailable, await own.Content.ReadAsStringAsync(Ct));
        Assert.Null(own.Headers.Location);
    }
}

public sealed partial class SignInTests
{
    /// <summary>
    /// The stated limit: a sign-out presenting the session but not the reservation (sent before the browser held it), landing
    /// between a guest's move into the reservation and its first write there, frees the session and leaves that guest signed in.
    /// </summary>
    [Fact]
    public async Task A_sign_out_sent_before_the_browser_held_its_reservation_landing_mid_start_leaves_that_guest_signed_in()
    {
        _provider = Guests;
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        var origin = jar.Header;
        using var sent = await SendAsync("/start", jar.Header, method: HttpMethod.Post);
        jar.Apply(sent);
        // The guest's write reads its reservation once the session moved into it: the sign-out sent with the session alone lands then.
        var (checking, landed) = (false, false);
        _sessions!.OnRead = async key =>
        {
            if (checking || landed)
            {
                return;
            }
            checking = true;
            var moved = (await StateAsync(origin))?.MovedTo;
            checking = false;
            if (moved is { Length: > 0 } && key == Base64UrlEncoderKey(moved))
            {
                landed = true;
                using var _ = await SendAsync("/leave", origin, method: HttpMethod.Post);
            }
        };

        using var made = await SendAsync("/start" + sent.Headers.Location!.OriginalString, jar.Header, method: HttpMethod.Post);
        _sessions.OnRead = null;
        jar.Apply(made);

        Assert.True(landed);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.Equal("Guest", await CallerAsync(jar.Header));
        Assert.Equal((WebSessions.SignedOut, null), ((await StateAsync(origin))!.Ended, (await StateAsync(origin))!.MovedTo));
    }
}
