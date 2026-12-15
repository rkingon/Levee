using System.Text;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using Levee.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.Web.Tests;

/// <summary>
/// A browser's first guest is one, however many of its forms start it at once; a sign-out sent while the browser still
/// presents a session that moved on ends what it moved to; a sign-out's revocation is asked again until the provider
/// acknowledges it, whether or not the browser comes back. A person's callback begun with no session writes only over the
/// browser's guest claim its challenge read.
/// </summary>
public sealed partial class SignInTests
{
    private string Browser => $"{_web!.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name}=the-browsers";

    private string RenderedNow => Guid.CreateVersion7(_time.GetUtcNow()).ToString();

    [Fact]
    public async Task Two_first_forms_from_one_browser_at_once_make_one_guest_the_second_told_to_try_again_before_any_write()
    {
        var held = new TaskCompletionSource();
        var guests = Guests;
        _provider = async form =>
        {
            if (form.Contains("grant_type=urn", StringComparison.Ordinal))
            {
                await held.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            }
            return await guests(form);
        };
        await WebAsync(services: s => s.AddAntiforgery());
        var (first, second) = (RenderedNow, RenderedNow);

        var making = SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: first);
        await UntilAsync(() => Task.FromResult(GuestsAsked == 1));
        using var meanwhile = await SendAsync("/start", Browser, method: HttpMethod.Post, htmx: true, guestKey: second);
        held.SetResult();
        using var made = await making;
        // The first's answer lost on its way: the second form, sent again, is that guest.
        using var again = await SendAsync("/start", Browser, method: HttpMethod.Post, htmx: true, guestKey: second);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, meanwhile.StatusCode);
        Assert.Equal(LeveeErrors.GuestUnavailable, Code(await meanwhile.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(Credential(made), Credential(again));
        Assert.Equal(1, GuestsAsked);
        Assert.Equal(["g1", "g1"], _notes.Order());
    }

    [Fact]
    public async Task A_form_sent_before_the_browser_had_its_guest_is_told_to_try_again_and_a_page_rendered_after_it_lost_it_starts_anew()
    {
        _provider = Guests;
        await WebAsync(services: s => s.AddAntiforgery());
        var stale = RenderedNow;
        _time.Advance(TimeSpan.FromSeconds(1));

        using var made = await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow);
        _time.Advance(TimeSpan.FromSeconds(1));
        using var presented = await SendAsync("/caller", $"{Browser}; {Kept(made)}");
        _time.Advance(TimeSpan.FromSeconds(1));
        using var late = await SendAsync("/start", Browser, method: HttpMethod.Post, htmx: true, guestKey: stale);
        // Rendered later than any two replicas' clocks can disagree by.
        _time.Advance(WebSessions.ClockSkew + TimeSpan.FromSeconds(1));
        using var anew = await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow);

        Assert.Equal("Guest", await presented.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, late.StatusCode);
        Assert.False(late.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.OK, anew.StatusCode);
        Assert.NotEqual(Credential(made), Credential(anew));
        Assert.Equal(["g1", "g2"], _notes.Order());
    }

    [Fact]
    public async Task A_sign_out_sent_while_the_browser_still_presents_a_session_that_moved_ends_its_unpresented_successor()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, person) = await MovedOnAsync();

        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        jar.Apply(person);

        Assert.Equal("none", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_stale_sign_out_presenting_a_moved_session_keeps_the_successor_the_browser_presented_first()
    {
        _provider = Guests;
        await WebAsync();
        var (jar, person) = await MovedOnAsync();
        var before = jar.Header;
        jar.Apply(person);
        Assert.Equal("Person", await CallerAsync(jar.Header));

        using (await SendAsync("/leave", before, method: HttpMethod.Post))
        {
        }

        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_sign_outs_token_the_provider_couldnt_revoke_is_revoked_by_the_store_with_the_browser_never_back()
    {
        var reachable = false;
        _provider = form => Task.FromResult(form.Contains("token_type_hint", StringComparison.Ordinal)
            ? new HttpResponseMessage(reachable ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await SendAsync("/anyone", cookie))
        {
        }

        using (await SendAsync("/leave", cookie, method: HttpMethod.Post))
        {
        }
        var kept = await StateAsync(cookie);
        reachable = true;
        await _web!.Services.GetServices<IHostedService>().OfType<PendingRevocations>().Single().RevokeAsync(Ct);

        Assert.Equal(["first-refresh"], kept!.Unrevoked);
        Assert.True(RevokesAsked("first-refresh") >= 2);
        Assert.Null((await StateAsync(cookie))!.Unrevoked);
        Assert.Empty(await _sessions!.RevokingAsync(Ct));
    }

    [Fact]
    public async Task A_form_rendered_on_a_replica_whose_clock_runs_ahead_after_the_guest_was_presented_is_told_to_try_again()
    {
        _provider = Guests;
        await WebAsync(services: s => s.AddAntiforgery());
        using var made = await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow);
        _time.Advance(TimeSpan.FromSeconds(1));
        using var presented = await SendAsync("/caller", $"{Browser}; {Kept(made)}");
        _time.Advance(TimeSpan.FromSeconds(1));
        var ahead = Guid.CreateVersion7(_time.GetUtcNow() + WebSessions.ClockSkew / 2).ToString();

        using var late = await SendAsync("/start", Browser, method: HttpMethod.Post, htmx: true, guestKey: ahead);

        Assert.Equal("Guest", await presented.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, late.StatusCode);
        Assert.False(late.Headers.Contains("Set-Cookie"));
        Assert.Equal(1, GuestsAsked);
        Assert.Equal(["g1"], _notes);
    }

    [Fact]
    public async Task A_try_under_a_reservation_the_browser_stopped_presenting_writes_no_second_guest()
    {
        var (held, holding) = (new TaskCompletionSource(), new TaskCompletionSource());
        var guests = Guests;
        var asked = 0;
        _provider = async form =>
        {
            // Held is the try asked first, decided as it's asked: the one answered first may be the try sent after it.
            var first = form.Contains("grant_type=urn", StringComparison.Ordinal) && Interlocked.Increment(ref asked) == 1;
            var answer = await guests(form);
            if (first)
            {
                holding.SetResult();
                await held.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            }
            return answer;
        };
        await WebAsync(services: s => s.AddAntiforgery());
        var (jar, _) = await MovedOnAsync();
        var key = RenderedNow;
        using var reserving = await SendAsync("/start", jar.Header, method: HttpMethod.Post, htmx: true, guestKey: key);
        jar.Apply(reserving);

        var making = SendAsync("/start", jar.Header, method: HttpMethod.Post, guestKey: key);
        await holding.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // The browser presenting none of it now: its claim moves on from the reservation the try above holds.
        _time.Advance(TimeSpan.FromSeconds(1));
        using var meanwhile = await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow);
        held.SetResult();
        using var late = await making;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, reserving.StatusCode);
        Assert.Equal(HttpStatusCode.OK, meanwhile.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, late.StatusCode);
        Assert.Equal(["g2"], _notes);
    }

    [Fact]
    public async Task A_person_callback_begun_with_no_session_writes_nothing_once_a_guest_took_the_browsers_claim_after_its_check()
    {
        _provider = Guests;
        await WebAsync(services: s => s.AddAntiforgery());
        var (state, _) = await ChallengedAsync("/me", cookie: Browser);

        var answered = await PersonCallbackAsync(state, Browser, checkedThen: async () =>
        {
            using var guest = await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow);
            Assert.Equal(HttpStatusCode.OK, guest.StatusCode);
        });

        Assert.DoesNotContain(".Levee.Session", Kept(answered), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_guest_a_first_form_made_and_never_answered_is_the_one_a_sign_in_begun_after_it_carries()
    {
        var guests = Guests;
        string? merging = null;
        _provider = form =>
        {
            if (form.Contains("transfer=", StringComparison.Ordinal))
            {
                merging = form;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"merged":true}""", Encoding.UTF8, "application/json") });
            }
            return guests(form);
        };
        await WebAsync();
        // The guest's note committed and its answer lost: the browser never had its cookie, and its claim names the guest.
        using (await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow))
        {
        }
        var (state, given) = await ChallengedAsync("/me", cookie: Browser);

        var jar = new Jar();
        jar.Apply(await PersonCallbackAsync(state, $"{Browser}; {given}"));

        Assert.Contains("guest=g1", merging, StringComparison.Ordinal);
        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_person_callback_whose_claim_a_first_form_took_before_its_challenge_and_published_after_writes_nothing()
    {
        var held = new TaskCompletionSource();
        var asked = new TaskCompletionSource();
        var guests = Guests;
        _provider = async form =>
        {
            if (form.Contains("grant_type=urn", StringComparison.Ordinal))
            {
                asked.TrySetResult();
                await held.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            }
            return await guests(form);
        };
        await WebAsync();
        // A first form claims the browser and waits on the provider; the challenge reads that claim, unpublished.
        var making = SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var (state, _) = await ChallengedAsync("/me", cookie: Browser);
        held.SetResult();
        using (await making)
        {
        }

        var answered = await PersonCallbackAsync(state, Browser);

        Assert.DoesNotContain(".Levee.Session", Kept(answered), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sign_out_from_a_browser_with_no_session_and_no_claim_refuses_a_person_callback_challenged_before_it()
    {
        _provider = Guests;
        await WebAsync(services: s => s.AddAntiforgery());
        var (state, _) = await ChallengedAsync("/me", cookie: Browser);

        using (await SendAsync("/leave", Browser, method: HttpMethod.Post))
        {
        }
        var answered = await PersonCallbackAsync(state, Browser);

        Assert.DoesNotContain(".Levee.Session", Kept(answered), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sign_out_presenting_a_session_recovered_from_many_times_ends_the_last_unpresented_successor()
    {
        _provider = Guests;
        await WebAsync();
        var origin = await SessionAsync(TimeSpan.FromMinutes(15));
        var last = await SignInFromAsync(origin);
        for (var recovery = 0; recovery < 10; recovery++)
        {
            last = await SignInFromAsync(origin, await EpochAsync(origin));
        }
        var jar = new Jar();
        jar.Put(origin);

        jar.Apply(await SendAsync("/leave", jar.Header, method: HttpMethod.Post));
        jar.Apply(last);

        Assert.Equal("none", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_sign_out_from_a_browser_with_no_session_keeps_its_unpresented_guests_token_for_the_store_to_revoke()
    {
        var reachable = false;
        var guests = Guests;
        _provider = form => form.Contains("token_type_hint", StringComparison.Ordinal)
            ? Task.FromResult(new HttpResponseMessage(reachable ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable))
            : guests(form);
        await WebAsync(services: s => s.AddAntiforgery());
        // Its answer lost: the browser never had the guest's cookie.
        using (await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow))
        {
        }

        using (await SendAsync("/leave", Browser, method: HttpMethod.Post))
        {
        }
        reachable = true;
        await _web!.Services.GetServices<IHostedService>().OfType<PendingRevocations>().Single().RevokeAsync(Ct);

        Assert.True(RevokesAsked("guest-refresh-1") >= 1);
        Assert.Empty(await _sessions!.RevokingAsync(Ct));
    }

    /// <summary>The cookies a callback's answer kept, as a browser applying it holds them.</summary>
    private static string Kept(IReadOnlyList<string> answered)
    {
        var jar = new Jar();
        jar.Apply(answered);
        return jar.Header;
    }

    /// <summary>
    /// A person's callback for the challenge whose state is <paramref name="state"/>, as the browser (<paramref name="cookie"/>)
    /// brings it back: the cookies it wrote. <paramref name="checkedThen"/> runs between its check of the browser and its write.
    /// </summary>
    private async Task<IReadOnlyList<string>> PersonCallbackAsync(string state, string cookie, Func<Task>? checkedThen = null)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("web.test");
        http.Request.Headers.Cookie = Browsed(cookie, browser: null).Header;
        http.Response.Body = new MemoryStream();
        var options = _web.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
        var properties = options.StateDataFormat.Unprotect(state)!;
        properties.StoreTokens([new() { Name = "access_token", Value = "person-access" }, new() { Name = "refresh_token", Value = "person-refresh" },
            new() { Name = "expires_at", Value = _time.GetUtcNow().AddMinutes(15).ToString("o", CultureInfo.InvariantCulture) }]);
        properties.ExpiresUtc = _time.GetUtcNow() + TimeSpan.FromDays(14);
        var person = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "pat"), new Claim("levee_caller", "person")], "test", "sub", null));
        var context = new TicketReceivedContext(http, new AuthenticationScheme(OpenIdConnectDefaults.AuthenticationScheme, null, typeof(OpenIdConnectHandler)),
            options, new AuthenticationTicket(person, properties, OpenIdConnectDefaults.AuthenticationScheme)) { ReturnUri = properties.RedirectUri };
        if (checkedThen is null)
        {
            await options.Events.TicketReceived(context);
        }
        else
        {
            // The event's own steps, the browser's claim taken between its check and its write.
            Assert.True(await GuestMerge.StillAsync(context));
            await checkedThen();
            Assert.True(await GuestMerge.MergeAsync(context));
            GuestMerge.Unbind(properties);
            GuestMerge.Unstart(properties);
            LeveeSignIn.Begin(properties, _time.GetUtcNow(), scope.ServiceProvider.GetRequiredService<LeveeSignInOptions>());
            await GuestMerge.SignInAsync(context);
        }
        return [.. http.Response.Headers.SetCookie.OfType<string>()];
    }
}
