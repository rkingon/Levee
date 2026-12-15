using System.Net;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.Web.Tests;

/// <summary>
/// What a sign-out, a refresh and a guest's start hold to as another request writes meanwhile: a late successor token queued
/// before it's asked to be revoked, a merge's mark that doesn't drop a refresh, a claim a sign-out takes after a first form did,
/// and a form's own antiforgery proof.
/// </summary>
public sealed partial class SignInTests
{
    [Fact]
    public async Task A_refresh_answered_after_a_sign_out_queues_its_successor_before_it_asks_the_provider_and_another_replica_revokes_it()
    {
        var (gate, reachable) = (new TaskCompletionSource(), false);
        _provider = async form =>
        {
            if (form.Contains("grant_type=refresh_token", StringComparison.Ordinal))
            {
                await gate.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
                return Tokens("next-access", "next-refresh", 900);
            }
            return new HttpResponseMessage(form.Contains("token_type_hint", StringComparison.Ordinal) && !reachable ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(6));
        var refreshing = SendAsync("/anyone", cookie, htmx: true);
        await UntilAsync(() => Task.FromResult(RefreshesAsked == 1));
        // Signed out on another replica while the refresh waits on the provider.
        await using (var scope = _web!.Services.CreateAsyncScope())
        {
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers.Cookie = cookie;
            Assert.NotNull(await WebSessions.Of(http).EndAsync(http, WebSessions.SignedOut));
        }

        gate.SetResult();
        using (await refreshing)
        {
        }
        var kept = await StateAsync(cookie);
        var listed = await _sessions!.RevokingAsync(Ct);
        // The browser gone, another replica's worker asks again once the provider answers.
        reachable = true;
        await _web.Services.GetServices<IHostedService>().OfType<PendingRevocations>().Single().RevokeAsync(Ct);

        Assert.Contains("next-refresh", kept!.Unrevoked!);
        Assert.NotEmpty(listed);
        Assert.Contains(_asked, a => reachable && Revoked(a, "next-refresh"));
        Assert.Null((await StateAsync(cookie))!.Unrevoked);
        Assert.Empty(await _sessions.RevokingAsync(Ct));
    }

    [Fact]
    public async Task A_record_the_store_cant_read_keeps_no_other_waiting_on_the_revoker()
    {
        _provider = form => Task.FromResult(new HttpResponseMessage(form.Contains("token_type_hint", StringComparison.Ordinal) ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        await WebAsync();
        var first = await SessionAsync(TimeSpan.FromMinutes(15), refresh: "first-refresh");
        var second = await SessionAsync(TimeSpan.FromMinutes(15), refresh: "second-refresh");
        using (await SendAsync("/leave", first, method: HttpMethod.Post))
        using (await SendAsync("/leave", second, method: HttpMethod.Post))
        {
        }
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        var failing = (await _sessions!.RevokingAsync(Ct))[0];
        _sessions.OnRead = key => key == failing ? throw new InvalidOperationException("The store can't read this record just now.") : Task.CompletedTask;

        await _web!.Services.GetServices<IHostedService>().OfType<PendingRevocations>().Single().RevokeAsync(Ct);
        _sessions.OnRead = null;

        Assert.Equal([failing], await _sessions.RevokingAsync(Ct));
    }

    [Fact]
    public async Task A_refresh_begun_before_a_merges_mark_publishes_its_successor_and_the_next_refresh_presents_it()
    {
        var gate = new TaskCompletionSource();
        var next = 0;
        _provider = async form =>
        {
            if (form.Contains("grant_type=refresh_token", StringComparison.Ordinal))
            {
                var mine = Interlocked.Increment(ref next);
                if (mine == 1)
                {
                    await gate.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
                }
                return Tokens($"access-{mine}", $"refresh-{mine}", 900);
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(6));
        var refreshing = SendAsync("/anyone", cookie, htmx: true);
        await UntilAsync(() => Task.FromResult(RefreshesAsked == 1));
        // A sign-in carrying the session marks it as it asks for a merge, which the app then refuses: the session goes on.
        await MarkAsync(cookie);

        gate.SetResult();
        using var answered = await refreshing;
        _time.Advance(TimeSpan.FromMinutes(16));
        using (await SendAsync("/anyone", cookie, htmx: true))
        {
        }

        Assert.Equal("access-1", await answered.Content.ReadAsStringAsync(Ct));
        Assert.Contains(_asked, a => a.Contains("grant_type=refresh_token", StringComparison.Ordinal) && a.Contains("refresh_token=refresh-1", StringComparison.Ordinal));
    }

    /// <summary>
    /// Taken over first, the generation's token is queued to revoke, ending what it rotated into: the successor answered after
    /// is never published over it, and is queued too.
    /// </summary>
    [Fact]
    public async Task A_refresh_whose_claim_another_replica_took_over_publishes_nothing_and_both_its_tokens_are_revoked()
    {
        var gate = new TaskCompletionSource();
        _provider = async form =>
        {
            if (form.Contains("grant_type=refresh_token", StringComparison.Ordinal))
            {
                await gate.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
                return Tokens("next-access", "next-refresh", 900);
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        _time.Advance(TimeSpan.FromMinutes(6));
        var refreshing = SendAsync("/anyone", cookie, htmx: true);
        await UntilAsync(() => Task.FromResult(RefreshesAsked == 1));
        // Past the claim, another replica takes it over as abandoned before the answer is published.
        var credential = (await StateAsync(cookie))!;
        await TakeOverAsync(cookie);

        gate.SetResult();
        using (await refreshing)
        {
        }
        var held = await StateAsync(cookie);
        await _web!.Services.GetServices<IHostedService>().OfType<PendingRevocations>().Single().RevokeAsync(Ct);

        Assert.NotNull(credential.Refreshing);
        Assert.Equal((credential.Generation, true), (held!.Generation, held.Uncertain));
        Assert.Contains(_asked, a => Revoked(a, "first-refresh"));
        Assert.Contains(_asked, a => Revoked(a, "next-refresh"));
        Assert.Null((await StateAsync(cookie))!.Unrevoked);
        Assert.Empty(await _sessions!.RevokingAsync(Ct));
    }

    [Fact]
    public async Task A_browser_with_no_session_signing_out_as_a_first_form_takes_its_claim_ends_that_forms_guest()
    {
        _provider = Guests;
        await WebAsync();
        HttpResponseMessage? made = null;
        var first = true;
        _sessions!.BeforeWrite = async () =>
        {
            // The sign-out read no claim, and a first form takes it before the sign-out writes.
            if (first)
            {
                first = false;
                made = await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: RenderedNow);
            }
        };

        using (await SendAsync("/leave", Browser, method: HttpMethod.Post))
        {
        }
        _sessions.BeforeWrite = null;

        Assert.Equal(HttpStatusCode.OK, made!.StatusCode);
        Assert.Equal("none", await CallerAsync(Kept(made)));
    }

    [Fact]
    public async Task A_guest_starts_only_from_a_form_whose_token_its_browsers_cookie_holds()
    {
        _provider = Guests;
        await WebAsync();

        // The browser's own cookie, and a form posting no token it holds.
        using var client = _web!.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test/start") { Headers = { { "Cookie", Browsed(Browser).Header }, { "Idempotency-Key", RenderedNow } } };
        using var tokenless = await client.SendAsync(request, Ct);
        using var proved = await SendAsync("/start", Browser, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.BadRequest, tokenless.StatusCode);
        Assert.Equal(HttpStatusCode.OK, proved.StatusCode);
    }

    [Fact]
    public async Task A_form_key_whose_time_no_clock_reads_is_a_missing_key_never_an_exception()
    {
        _provider = Guests;
        await WebAsync();

        using var refused = await SendAsync("/start", Browser, method: HttpMethod.Post, guestKey: "ffffffff-ffff-7fff-bfff-ffffffffffff");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(0, GuestsAsked);
    }

    /// <summary>The session a cookie selects, marked as a merge's callback marks it before it asks the provider.</summary>
    private async Task MarkAsync(string cookie)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var sessions = WebSessions.Of(http);
        // Its epoch moved on, as a mark moves it, whatever transfer it's held to.
        Assert.NotNull(await sessions.UpdateAsync(http, (await sessions.LoadAsync(http)).Selected!, s => s with { Epoch = WebSessions.NewId() }));
    }

    /// <summary>A refresh's claim taken over as abandoned, as another replica past its deadline does.</summary>
    private async Task TakeOverAsync(string cookie)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var sessions = WebSessions.Of(http);
        var credential = (await sessions.LoadAsync(http)).Selected!;
        Assert.True((await sessions.UpdateAsync(credential, null, s => s.Refreshing is null ? null : WebSessions.Abandoned(s), Ct)).Written);
    }

    /// <summary>A sign-in's same-site step as the browser's refresh takes it: its address, and the cookies its page set.</summary>
    private static async Task<(string At, string Cookie)> StepAsync(HttpResponseMessage page)
    {
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var at = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(await page.Content.ReadAsStringAsync(Ct), "content=\"0;url=([^\"]+)\"").Groups[1].Value);
        return (at, string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
    }

    [Fact]
    public async Task A_sign_ins_same_site_step_is_its_own_carries_what_the_app_asked_and_another_entry_its_cookie_rides_with_takes_another()
    {
        await WebAsync();

        using var first = await SendAsync("/account/fresh", cookie: null, browser: null);
        var (at, cookie) = await StepAsync(first);
        // Another tab's entry from elsewhere while this one's step is on its way: its cookie rides along, its own state doesn't.
        using var other = await SendAsync("/account/checkout", cookie, browser: null);
        using var stranger = await SendAsync(at, cookie: null, browser: null);
        using var continued = await SendAsync(at, cookie, browser: null);

        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal(HttpStatusCode.OK, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, continued.StatusCode);
        var asked = System.Web.HttpUtility.ParseQueryString(continued.Headers.Location!.Query);
        Assert.Equal(("login", "60"), (asked["prompt"], asked["max_age"]));
        Assert.Contains("reports", asked["scope"]!.Split(' '));
    }

    [Fact]
    public async Task A_person_callback_whose_answer_was_lost_leaves_the_next_sign_in_free_to_take_the_browser()
    {
        _provider = Guests;
        await WebAsync();
        var (first, _) = await ChallengedAsync("/me", cookie: Browser);
        _ = await PersonCallbackAsync(first, Browser);

        var (again, _) = await ChallengedAsync("/me", cookie: Browser);
        var jar = new Jar();
        jar.Apply(await PersonCallbackAsync(again, Browser));

        Assert.Equal("Person", await CallerAsync(jar.Header));
    }

    [Fact]
    public async Task A_sign_out_with_no_session_retires_a_reservation_a_first_form_is_about_to_publish_into()
    {
        var (held, asked) = (new TaskCompletionSource(), new TaskCompletionSource());
        var (guests, holding) = (Guests, false);
        _provider = async form =>
        {
            if (holding && form.Contains("grant_type=urn", StringComparison.Ordinal))
            {
                asked.TrySetResult();
                await held.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            }
            return await guests(form);
        };
        await WebAsync();
        var signedOut = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await SendAsync("/leave", signedOut, method: HttpMethod.Post))
        {
        }
        var jar = new Jar();
        jar.Put(signedOut);
        // The browser holds a session that isn't live: its first form reserves a credential, and its retry waits on the provider.
        jar.Apply(await SendAsync("/start", jar.Header, method: HttpMethod.Post, htmx: true, guestKey: RenderedNow));
        holding = true;
        var making = SendAsync("/start", jar.Header, method: HttpMethod.Post, htmx: true, guestKey: RenderedNow);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Another tab, its cookies gone but the browser's own, signs out.
        using (await SendAsync("/leave", Browser, method: HttpMethod.Post))
        {
        }
        held.SetResult();
        using var made = await making;

        Assert.NotEqual(HttpStatusCode.OK, made.StatusCode);
        Assert.Empty(_notes);
    }

    [Fact]
    public async Task A_successor_whose_publication_the_store_couldnt_read_for_is_kept_for_a_sign_out_that_came_first()
    {
        var gate = new TaskCompletionSource();
        _provider = async form =>
        {
            if (form.Contains("grant_type=refresh_token", StringComparison.Ordinal))
            {
                await gate.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
                return Tokens("next-access", "next-refresh", 900);
            }
            return new HttpResponseMessage(form.Contains("token_type_hint", StringComparison.Ordinal) ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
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
        // The store fails the first read after the successor arrives, and answers the next.
        var failing = 1;
        _sessions!.BeforeRead = () =>
        {
            if (Interlocked.Exchange(ref failing, 0) == 1)
            {
                throw new InvalidOperationException("The store didn't answer.");
            }
        };

        gate.SetResult();
        using (await refreshing)
        {
        }
        _sessions.BeforeRead = null;

        Assert.Contains("next-refresh", (await StateAsync(cookie))!.Unrevoked!);
    }

    /// <summary>
    /// What of the store fails as a refresh's successor arrives: every read, every read after the first, every write, or the
    /// record read as nothing opens, from the first read or after it.
    /// </summary>
    public enum StoreFailing { Reads, ReadsAfterTheFirst, Writes, Unopenable, UnopenableAfterTheFirst }

    [Theory]
    [InlineData(StoreFailing.Reads, true)]
    [InlineData(StoreFailing.ReadsAfterTheFirst, true)]
    [InlineData(StoreFailing.Writes, true)]
    [InlineData(StoreFailing.Writes, false)]
    [InlineData(StoreFailing.Unopenable, true)]
    [InlineData(StoreFailing.Unopenable, false)]
    [InlineData(StoreFailing.UnopenableAfterTheFirst, true)]
    public async Task A_successor_the_store_doesnt_take_is_kept_until_it_does_then_queued_after_a_sign_out_or_published(StoreFailing failing, bool signedOut)
    {
        var (gate, reachable) = (new TaskCompletionSource(), false);
        _provider = async form =>
        {
            if (form.Contains("grant_type=refresh_token", StringComparison.Ordinal))
            {
                await gate.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
                return Tokens("next-access", "next-refresh", 900);
            }
            return new HttpResponseMessage(form.Contains("token_type_hint", StringComparison.Ordinal) && !Volatile.Read(ref reachable) ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        var generation = (await StateAsync(cookie))!.Generation;
        _time.Advance(TimeSpan.FromMinutes(6));
        var refreshing = SendAsync("/anyone", cookie, htmx: true);
        await UntilAsync(() => Task.FromResult(RefreshesAsked == 1));
        if (signedOut)
        {
            // Signed out on another replica while the refresh waits on the provider.
            await using var scope = _web!.Services.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers.Cookie = cookie;
            Assert.NotNull(await WebSessions.Of(http).EndAsync(http, WebSessions.SignedOut));
        }
        var (down, reads) = (true, 0);
        _sessions!.Garbled = failing == StoreFailing.Unopenable;
        if (failing == StoreFailing.Writes)
        {
            _sessions.BeforeWrite = () => Volatile.Read(ref down) ? throw new InvalidOperationException("The store didn't answer.") : Task.CompletedTask;
        }
        else if (failing == StoreFailing.UnopenableAfterTheFirst)
        {
            // The publication's read finds the sign-out, and the queue's own read finds a record nothing opens.
            _sessions.BeforeRead = () => _sessions.Garbled |= Volatile.Read(ref down) && Interlocked.Increment(ref reads) > 1;
        }
        else if (failing != StoreFailing.Unopenable)
        {
            // ReadsAfterTheFirst: the publication's read finds the sign-out, and the queue's own read fails.
            _sessions.BeforeRead = () =>
            {
                if (Volatile.Read(ref down) && Interlocked.Increment(ref reads) > (failing == StoreFailing.Reads ? 0 : 1))
                {
                    throw new InvalidOperationException("The store didn't answer.");
                }
            };
        }
        var revoker = _web!.Services.GetServices<IHostedService>().OfType<PendingRevocations>().Single();

        gate.SetResult();
        using (await refreshing)
        {
        }
        // The browser gone, its replica's revoker asks while the store still doesn't answer, once it does, and once the
        // provider does too.
        await revoker.RevokeAsync(Ct);
        Volatile.Write(ref down, false);
        (_sessions.Garbled, _sessions.BeforeRead) = (false, null);
        var held = await StateAsync(cookie);
        await revoker.RevokeAsync(Ct);
        var kept = await StateAsync(cookie);
        Volatile.Write(ref reachable, true);
        await revoker.RevokeAsync(Ct);

        Assert.DoesNotContain("next-refresh", held!.Unrevoked ?? []);
        Assert.Equal(generation, held.Generation);
        if (signedOut)
        {
            Assert.Contains("next-refresh", kept!.Unrevoked!);
            Assert.Contains(_asked, a => Revoked(a, "next-refresh"));
            Assert.Null((await StateAsync(cookie))!.Unrevoked);
            Assert.Empty(await _sessions.RevokingAsync(Ct));
        }
        else
        {
            Assert.Equal(generation + 1, kept!.Generation);
            _time.Advance(TimeSpan.FromMinutes(16));
            using (await SendAsync("/anyone", cookie, htmx: true))
            {
            }
            Assert.Contains(_asked, a => a.Contains("grant_type=refresh_token", StringComparison.Ordinal) && a.Contains("refresh_token=next-refresh", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_successor_held_by_a_replica_that_stopped_leaves_the_sign_outs_own_token_for_another_replica_to_revoke()
    {
        var (gate, reachable) = (new TaskCompletionSource(), false);
        _provider = async form =>
        {
            if (form.Contains("grant_type=refresh_token", StringComparison.Ordinal))
            {
                await gate.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
                return Tokens("next-access", "next-refresh", 900);
            }
            return new HttpResponseMessage(form.Contains("token_type_hint", StringComparison.Ordinal) && !Volatile.Read(ref reachable) ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15), refresh: "signed-out-refresh");
        _time.Advance(TimeSpan.FromMinutes(6));
        var refreshing = SendAsync("/anyone", cookie, htmx: true);
        await UntilAsync(() => Task.FromResult(RefreshesAsked == 1));
        await using (var scope = _web!.Services.CreateAsyncScope())
        {
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers.Cookie = cookie;
            Assert.NotNull(await WebSessions.Of(http).EndAsync(http, WebSessions.SignedOut));
        }
        _sessions!.BeforeWrite = () => throw new InvalidOperationException("The store didn't answer.");

        gate.SetResult();
        using (await refreshing)
        {
        }
        // The replica holding the successor stops before the store answers it: only what the store holds is left.
        _web.Services.GetRequiredService<WebSessions>().Unpublished.Clear();
        _sessions.BeforeWrite = null;
        Volatile.Write(ref reachable, true);
        await _web.Services.GetServices<IHostedService>().OfType<PendingRevocations>().Single().RevokeAsync(Ct);

        // The sign-out's own token, the successor's predecessor, is what a provider ends the successor's family by.
        Assert.Contains(_asked, a => Revoked(a, "signed-out-refresh"));
        Assert.DoesNotContain(_asked, a => Revoked(a, "next-refresh"));
        Assert.Null((await StateAsync(cookie))!.Unrevoked);
        Assert.Empty(await _sessions.RevokingAsync(Ct));
    }

    [Fact]
    public async Task A_guest_start_the_antiforgery_middleware_refused_is_answered_as_one_before_its_form_is_read()
    {
        await WebAsync(map: web =>
        {
            // The web's own check, which marks a form whose token didn't hold and leaves the endpoint to answer it.
            web.UseAntiforgery();
            web.MapPost("/forged", async (HttpContext http) =>
            {
                var started = await http.SignInAsGuestAsync();
                return started.IsSuccess ? Results.Text("started") : LeveeResults.Failure(started.Error!);
            }).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());
        });
        // The browser's antiforgery cookie, its form posted without the token it holds.
        var (header, _) = Browsed(null);
        using var client = _web!.GetTestClient();
        using var post = new HttpRequestMessage(HttpMethod.Post, "https://web.test/forged")
        {
            Content = new FormUrlEncodedContent([KeyValuePair.Create("idempotency-key", Guid.CreateVersion7(_time.GetUtcNow()).ToString())]),
        };
        post.Headers.Add("Cookie", header);

        using var answered = await client.SendAsync(post, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, answered.StatusCode);
        Assert.Empty(_sessions!.Kept());
        Assert.DoesNotContain(_asked, a => a.Contains("grant_type=urn", StringComparison.Ordinal));
    }
}
