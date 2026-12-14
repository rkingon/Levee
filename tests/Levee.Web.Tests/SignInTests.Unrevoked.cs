using System.Net;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.Web.Tests;

/// <summary>
/// A sign-out's refresh token kept with the end that cleared it until the provider acknowledges its revocation: revoked under
/// a bound of its own however the request goes, and asked again as the browser comes back where the provider didn't take it.
/// </summary>
public sealed partial class SignInTests
{
    private int RevokesAsked(string token) => _asked.Count(a => Revoked(a, token));

    /// <summary>The cookies a response deleted, by name.</summary>
    private static IEnumerable<string> Deleted(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var set)
            ? Microsoft.Net.Http.Headers.SetCookieHeaderValue.ParseList([.. set])
                .Where(c => c.Value.Length == 0 || c.Expires is { } expires && expires < DateTimeOffset.UnixEpoch.AddYears(1)).Select(c => c.Name.Value!)
            : [];

    /// <summary>Stopped once the end is kept: its answer back from the store, or lost on the way (<paramref name="answerLost"/>).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sign_out_whose_request_stops_just_as_its_end_is_kept_still_revokes_the_token_it_cleared(bool answerLost)
    {
        var gate = new TaskCompletionSource();
        _provider = async form =>
        {
            if (form.Contains("token_type_hint", StringComparison.Ordinal))
            {
                await gate.Task;
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        // Presented once, so the sign-out's first write is its end.
        using (await SendAsync("/anyone", cookie))
        {
        }
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _sessions!.ObservesCancellation = true;
        var once = 0;
        _sessions.AfterWrite = () =>
        {
            if (Interlocked.Exchange(ref once, 1) == 0)
            {
                gone.Cancel();
                if (answerLost)
                {
                    throw new OperationCanceledException(gone.Token);
                }
            }
        };

        using var client = _web!.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test/leave") { Headers = { { "Cookie", cookie } } };
        var leaving = client.SendAsync(request, gone.Token);
        await UntilAsync(() => Task.FromResult(RevokesAsked("first-refresh") == 1));
        _sessions.AfterWrite = null;
        var ended = await StateAsync(cookie);
        gate.SetResult();
        await UntilAsync(async () => await StateAsync(cookie) is { Unrevoked: null });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
        Assert.True(gone.IsCancellationRequested);

        Assert.Equal((null, WebSessions.SignedOut), (ended!.Ticket, ended.Ended));
        Assert.Equal(["first-refresh"], ended.Unrevoked);
    }

    [Fact]
    public async Task A_sign_outs_token_the_provider_couldnt_revoke_is_kept_and_revoked_as_the_browser_comes_back()
    {
        var revoking = 0;
        _provider = form => Task.FromResult(form.Contains("token_type_hint", StringComparison.Ordinal) && Interlocked.Increment(ref revoking) == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using var left = await SendAsync("/leave", cookie, method: HttpMethod.Post);
        var kept = await StateAsync(cookie);
        using var back = await SendAsync("/anyone", cookie);
        await UntilAsync(async () => await StateAsync(cookie) is { Unrevoked: null });

        Assert.Equal(HttpStatusCode.Redirect, left.StatusCode);
        Assert.Equal(["first-refresh"], kept!.Unrevoked);
        Assert.Equal("no one", await back.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, RevokesAsked("first-refresh"));
    }

    [Fact]
    public async Task A_sign_outs_unrevoked_token_goes_with_the_browser_to_the_session_it_signs_in_to_next()
    {
        var down = true;
        _provider = form => Task.FromResult(form.Contains("token_type_hint", StringComparison.Ordinal) && Volatile.Read(ref down)
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        var signedOut = jar.Header;

        using (var left = await SendAsync("/leave", jar.Header, method: HttpMethod.Post))
        {
            jar.Apply(left);
        }
        _time.Advance(TimeSpan.FromSeconds(1));
        jar.Apply(await SignInFromAsync(jar.Header));
        var carried = await StateAsync(jar.Header);
        Volatile.Write(ref down, false);
        using var back = await SendAsync("/anyone", jar.Header);
        await UntilAsync(async () => await StateAsync(jar.Header) is { Unrevoked: null });

        Assert.NotEqual(signedOut, jar.Header);
        Assert.Equal(["first-refresh"], carried!.Unrevoked);
        Assert.Equal("person-access", await back.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, RevokesAsked("first-refresh"));
    }

    [Fact]
    public async Task A_sign_outs_token_is_kept_while_the_revocation_endpoint_named_isnt_one_the_webs_credentials_may_go_to()
    {
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync(provider: "http://identity.test/");
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using (await SendAsync("/leave", cookie, method: HttpMethod.Post))
        {
        }
        var kept = await StateAsync(cookie);
        _web!.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme)
            .Configuration!.RevocationEndpoint = "https://identity.test/connect/revoke";
        using (await SendAsync("/anyone", cookie))
        {
        }
        await UntilAsync(async () => await StateAsync(cookie) is { Unrevoked: null });

        Assert.Equal(["first-refresh"], kept!.Unrevoked);
        Assert.Equal(1, RevokesAsked("first-refresh"));
    }

    [Fact]
    public async Task A_sign_outs_unrevoked_token_goes_with_the_browser_to_a_later_credential_it_presents_beside_it()
    {
        var down = true;
        _provider = form => Task.FromResult(form.Contains("token_type_hint", StringComparison.Ordinal) && Volatile.Read(ref down)
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var signedOut = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await SendAsync("/leave", signedOut, method: HttpMethod.Post))
        {
        }
        _time.Advance(TimeSpan.FromSeconds(1));
        // Another tab's sign-in, begun from no session of this browser's.
        var later = await SessionAsync(TimeSpan.FromMinutes(15), refresh: "later-refresh");

        using (var both = await SendAsync("/anyone", $"{signedOut}; {later}"))
        {
            Assert.Equal("first-access", await both.Content.ReadAsStringAsync(Ct));
        }
        var carriedLater = await StateAsync(later);
        Volatile.Write(ref down, false);
        using (await SendAsync("/anyone", later))
        {
        }
        await UntilAsync(async () => await StateAsync(later) is { Unrevoked: null });

        Assert.Equal(["first-refresh"], carriedLater!.Unrevoked);
        Assert.Equal(0, RevokesAsked("later-refresh"));
    }

    /// <summary>The store gone before the older's retirement (<paramref name="from"/> 1) or before the winner's write after it (2).</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task An_older_credential_whose_unrevoked_token_couldnt_be_carried_is_kept_and_retired_once_it_is(int from)
    {
        var down = true;
        _provider = form => Task.FromResult(form.Contains("token_type_hint", StringComparison.Ordinal) && Volatile.Read(ref down)
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var signedOut = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await SendAsync("/leave", signedOut, method: HttpMethod.Post))
        {
        }
        _time.Advance(TimeSpan.FromSeconds(1));
        var later = await SessionAsync(TimeSpan.FromMinutes(15), refresh: "later-refresh");
        using (await SendAsync("/anyone", later))
        {
        }
        var writes = 0;
        _sessions!.BeforeWrite = () => Interlocked.Increment(ref writes) >= from ? throw new IOException("The store went away.") : Task.CompletedTask;

        using var failed = await SendAsync("/anyone", $"{signedOut}; {later}");
        _sessions.BeforeWrite = null;
        using var retired = await SendAsync("/anyone", $"{signedOut}; {later}");
        Volatile.Write(ref down, false);
        using (await SendAsync("/anyone", later))
        {
        }
        await UntilAsync(async () => await StateAsync(later) is { Unrevoked: null } && RevokesAsked("first-refresh") >= 2);

        var older = signedOut[..signedOut.IndexOf('=', StringComparison.Ordinal)];
        Assert.DoesNotContain(Deleted(failed), c => c == older);
        Assert.Contains(Deleted(retired), c => c == older);
        Assert.Equal(0, RevokesAsked("later-refresh"));
    }

    [Fact]
    public async Task A_sign_in_from_a_credential_given_an_unrevoked_token_as_it_moves_on_carries_it_to_the_new_one()
    {
        var down = true;
        _provider = form => Task.FromResult(form.Contains("token_type_hint", StringComparison.Ordinal) && Volatile.Read(ref down)
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var signedOut = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await SendAsync("/leave", signedOut, method: HttpMethod.Post))
        {
        }
        _time.Advance(TimeSpan.FromSeconds(1));
        var later = await SessionAsync(TimeSpan.FromMinutes(15), refresh: "later-refresh");
        using (await SendAsync("/anyone", later))
        {
        }
        _time.Advance(TimeSpan.FromSeconds(1));
        // As the sign-in from the later credential writes its new one, another request retires the older into the later.
        var once = 0;
        _sessions!.BeforeWrite = async () =>
        {
            if (Interlocked.Exchange(ref once, 1) == 0)
            {
                using var both = await SendAsync("/anyone", $"{signedOut}; {later}");
            }
        };
        var jar = new Jar();
        jar.Put(later);
        jar.Apply(await SignInFromAsync(later));
        _sessions.BeforeWrite = null;
        Volatile.Write(ref down, false);
        using (await SendAsync("/anyone", jar.Header))
        {
        }
        await UntilAsync(async () => await StateAsync(jar.Header) is { Unrevoked: null } && RevokesAsked("first-refresh") >= 2);

        Assert.DoesNotContain(later[..later.IndexOf('=', StringComparison.Ordinal)] + "=", jar.Header, StringComparison.Ordinal);
        Assert.Equal(0, RevokesAsked("later-refresh"));
    }

    [Fact]
    public async Task A_sign_out_whose_ends_answer_was_lost_while_another_sign_out_followed_it_still_revokes_the_token_it_kept()
    {
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        using (await SendAsync("/anyone", cookie))
        {
        }
        // The end lands, another tab's sign-out of the same credential follows it, then the first end's answer is lost.
        var once = 0;
        _sessions!.AfterWrite = () =>
        {
            if (Interlocked.Exchange(ref once, 1) == 0)
            {
                using var scope = _web!.Services.CreateScope();
                var other = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
                other.Request.Headers.Cookie = cookie;
                Assert.Null(WebSessions.Of(other).EndAsync(other, WebSessions.SignedOut).GetAwaiter().GetResult());
                throw new IOException("The store's answer was lost.");
            }
        };

        using var left = await SendAsync("/leave", cookie, method: HttpMethod.Post);
        _sessions.AfterWrite = null;
        await UntilAsync(async () => await StateAsync(cookie) is { Unrevoked: null });

        Assert.Equal(1, RevokesAsked("first-refresh"));
    }

    [Fact]
    public async Task A_revocation_the_provider_never_answers_holds_up_neither_the_sign_outs_own_nor_its_forgetting()
    {
        var revokes = 0;
        _cancellableProvider = async (form, ct) =>
        {
            if (!form.Contains("token_type_hint", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (Interlocked.Increment(ref revokes) == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            if (Revoked(form, "first-refresh"))
            {
                // Never answered: only its own bound ends it.
                await Task.Delay(Timeout.Infinite, ct);
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        await WebAsync();
        _sessions!.ObservesCancellation = true;
        var jar = new Jar();
        jar.Put(await SessionAsync(TimeSpan.FromMinutes(15)));
        using (var left = await SendAsync("/leave", jar.Header, method: HttpMethod.Post))
        {
            jar.Apply(left);
        }
        _time.Advance(TimeSpan.FromSeconds(1));
        jar.Apply(await SignInFromAsync(jar.Header));

        using var leftAgain = await SendAsync("/leave", jar.Header, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.Redirect, leftAgain.StatusCode);
        Assert.Equal(1, RevokesAsked("person-refresh"));
        Assert.Equal(["first-refresh"], (await StateAsync(jar.Header))!.Unrevoked);
    }

    [Fact]
    public async Task A_revocation_answered_by_a_page_its_endpoint_redirected_to_isnt_one()
    {
        var redirected = true;
        _provider = form => Task.FromResult(form.Contains("token_type_hint", StringComparison.Ordinal) && Volatile.Read(ref redirected)
            ? new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://identity.test/maintenance") }
            : new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync();
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));

        using (await SendAsync("/leave", cookie, method: HttpMethod.Post))
        {
        }
        var kept = await StateAsync(cookie);
        Volatile.Write(ref redirected, false);
        using (await SendAsync("/anyone", cookie))
        {
        }
        await UntilAsync(async () => await StateAsync(cookie) is { Unrevoked: null });

        Assert.Equal(["first-refresh"], kept!.Unrevoked);
        Assert.Equal(2, RevokesAsked("first-refresh"));
    }

    [Fact]
    public async Task A_revocation_waiting_on_a_first_discovery_the_provider_doesnt_answer_gives_up_at_its_bound_and_keeps_the_token()
    {
        _discoveryHeld = new TaskCompletionSource();
        _provider = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        await WebAsync("Development", discovery: true);
        var cookie = await SessionAsync(TimeSpan.FromMinutes(15));
        await using (var scope = _web!.Services.CreateAsyncScope())
        {
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers.Cookie = cookie;
            Assert.NotNull(await WebSessions.Of(http).EndAsync(http, WebSessions.SignedOut));
        }
        var sessions = _web.Services.GetRequiredService<WebSessions>();

        using (var back = await SendAsync("/anyone", cookie))
        {
            Assert.Equal("no one", await back.Content.ReadAsStringAsync(Ct));
        }
        Assert.False(sessions.Revoking.IsEmpty);
        // Unbounded, it would wait on the discovery held here for good: it gives up, the discovery still held.
        for (var tries = 0; !sessions.Revoking.IsEmpty; tries++)
        {
            Assert.True(tries < 600, "The revocation never gave up on the discovery.");
            await Task.Delay(100, Ct);
        }
        var kept = await StateAsync(cookie);
        _discoveryHeld.SetResult();

        Assert.Equal(["first-refresh"], kept!.Unrevoked);
    }
}
