using System.Net;
using Levee.Web;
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
                await gate.Task;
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
                    await gate.Task;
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

    [Fact]
    public async Task A_refresh_whose_claim_another_replica_took_over_still_publishes_its_successor()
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
        // Past the claim, another replica takes it over as abandoned before the answer is published.
        var credential = (await StateAsync(cookie))!;
        await TakeOverAsync(cookie);

        gate.SetResult();
        using (await refreshing)
        {
        }

        Assert.NotNull(credential.Refreshing);
        Assert.Equal(credential.Generation + 1, (await StateAsync(cookie))!.Generation);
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
        Assert.NotNull(await sessions.MarkAsync(http, (await sessions.LoadAsync(http)).State!.Epoch));
    }

    /// <summary>A refresh's claim taken over as abandoned, as another replica past its deadline does.</summary>
    private async Task TakeOverAsync(string cookie)
    {
        await using var scope = _web!.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = cookie;
        var sessions = WebSessions.Of(http);
        var credential = (await sessions.LoadAsync(http)).Selected!;
        Assert.True((await sessions.UpdateAsync(credential, null, s => s.Refreshing is null ? null : s with { Refreshing = null, Uncertain = true }, Ct)).Written);
    }
}
