using System.Net;
using System.Security.Cryptography;
using System.Text;
using Levee.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// A first-party helper answers what it can't hold as a failure, never an exception: a provider's number out of the clock's
/// range, a flow its key ring can't seal; and a sign-in whose request stops before its session is written revokes the tokens
/// it was issued, unless the session may hold them after all.
/// </summary>
public sealed partial class SignInTests
{
    private const string Sent = """{"auth_session":"flow-1","levee_address":"person@example.test","levee_channel":"email","expires_in":600,"levee_codes_per_hour":5}""";

    [Theory]
    [InlineData("""{"auth_session":"flow-1","levee_address":"person@example.test","levee_channel":"email","expires_in":253402300800,"levee_codes_per_hour":5}""")]
    [InlineData("""{"auth_session":"flow-1","levee_address":"person@example.test","levee_channel":"email","levee_codes_per_hour":5}""")]
    [InlineData("""{"auth_session":"flow-1","levee_address":"person@example.test","levee_channel":"email","expires_in":600,"levee_codes_per_hour":2147483648}""")]
    public async Task A_send_answered_with_what_the_web_cant_read_is_unavailable_and_keeps_no_flow(string answer)
    {
        _provider = _ => Task.FromResult(Json(answer));
        await FirstPartyWebAsync();

        using var sent = await SendAsync("/start/send", Browser, htmx: true, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, sent.StatusCode);
        Assert.Equal(LeveeErrors.SignInUnavailable, Code(await sent.Content.ReadAsStringAsync(Ct)));
        Assert.DoesNotContain(SetCookies(sent), c => c.Contains(".Levee.SignInFlow", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"verification":"v1","levee_verified_at":253402300800,"expires_in":600}""")]
    [InlineData("""{"verification":"v1","levee_verified_at":253402300799,"expires_in":1}""")]
    [InlineData("""{"verification":"v1","levee_verified_at":1797000000}""")]
    [InlineData("""{"verification":"v1","error":"invalid_code"}""")]
    public async Task A_verify_answered_with_what_the_web_cant_read_is_unavailable(string answer)
    {
        // The flow's cookie is sealed for its time on the machine's clock: the web's clock is that one here.
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = form => Task.FromResult(Json(form.Contains("login_hint=", StringComparison.Ordinal) ? Sent : answer));
        await FirstPartyWebAsync();
        using var sent = await SendAsync("/start/send", Browser, method: HttpMethod.Post);
        var jar = new Jar();
        jar.Put(Browser);
        jar.Apply(sent);

        using var verified = await SendAsync("/start/check", jar.Header, htmx: true, method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, verified.StatusCode);
        Assert.Equal(LeveeErrors.SignInUnavailable, Code(await verified.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    public async Task A_send_whose_flow_the_key_ring_cant_seal_is_unavailable_and_ends_none_of_the_browsers_flows()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        _provider = _ => Task.FromResult(Json(Sent));
        var keys = new KeysFailing(new EphemeralDataProtectionProvider());
        await FirstPartyWebAsync(services: s => s.AddSingleton<IDataProtectionProvider>(keys));
        // As many flows as a browser holds: a send past them ends the oldest.
        var jar = new Jar();
        jar.Put(Browser);
        for (var i = 0; i < 3; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(1));
            using var kept = await SendAsync("/start/send", jar.Header, method: HttpMethod.Post);
            jar.Apply(kept);
        }
        keys.Failing = "Levee.Web.FirstPartyFlow";

        using var sent = await SendAsync("/start/send", jar.Header, htmx: true, method: HttpMethod.Post);

        Assert.Equal(3, jar.Header.Split("; ").Count(c => c.StartsWith(".Levee.SignInFlow", StringComparison.Ordinal)));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, sent.StatusCode);
        Assert.Equal(LeveeErrors.SignInUnavailable, Code(await sent.Content.ReadAsStringAsync(Ct)));
        Assert.DoesNotContain(SetCookies(sent), c => c.Contains(".Levee.SignInFlow", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_first_party_sign_in_whose_request_stops_before_its_session_is_written_revokes_the_tokens_it_was_issued()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        var granted = false;
        _provider = FirstPartySteps(() => Volatile.Write(ref granted, true));
        await FirstPartyWebAsync();
        using var sent = await SendAsync("/start/send", Browser, method: HttpMethod.Post);
        var jar = new Jar();
        jar.Put(Browser);
        jar.Apply(sent);
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _sessions!.ObservesCancellation = true;
        // The person's tokens issued, the browser leaves before the session that holds them is written.
        _sessions.BeforeRead = () =>
        {
            if (Volatile.Read(ref granted))
            {
                gone.Cancel();
            }
        };

        var signing = PostCancellableAsync("/start/code", jar.Header, gone.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signing);
        var ended = await _handled.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.EndsWith("CanceledException", ended, StringComparison.Ordinal);
        Assert.Single(Asked, a => a.Contains("token=person-refresh", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_first_party_sign_in_passed_no_token_whose_request_stops_before_its_session_is_written_answers_unavailable_and_revokes()
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        var granted = false;
        var guests = Guests;
        var steps = FirstPartySteps(() => Volatile.Write(ref granted, true));
        _provider = form => form.Contains("grant_type=urn%3Alevee%3Aparams%3Aoauth%3Agrant-type%3Aguest", StringComparison.Ordinal) ? guests(form)
            : form.Contains("person_token=", StringComparison.Ordinal) ? Merged(() => { })
            : steps(form);
        await FirstPartyWebAsync();
        var (jar, guestToken) = await GuestCodeSentAsync();
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _sessions!.ObservesCancellation = true;
        // The person's tokens issued, the browser leaves as the guest it carries is read, before any session holds them.
        _sessions.BeforeRead = () =>
        {
            if (Volatile.Read(ref granted))
            {
                gone.Cancel();
            }
        };

        var signing = PostCancellableAsync("/start/code-untokened", jar.Header, gone.Token, guestToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signing);
        var ended = await _handled.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(LeveeErrors.SignInUnavailable, ended);
        Assert.Single(Asked, a => a.Contains("token=person-refresh", StringComparison.Ordinal));
    }

    /// <summary>
    /// Ended once the person's record is kept: the request stopped, the store's answer back (<c>stopped</c>) or lost on the way
    /// (<c>answer-lost</c>); the store's answer lost, then the request stopped as it's read back (<c>read-back-stopped</c>) or
    /// read back as nothing this web opens (<c>read-back-unreadable</c>); or the browser's cookie for it unsealed
    /// (<c>cookie-unsealed</c>), after the guest's record moved on to it.
    /// </summary>
    [Theory]
    [InlineData("stopped")]
    [InlineData("answer-lost")]
    [InlineData("read-back-stopped")]
    [InlineData("read-back-unreadable")]
    [InlineData("cookie-unsealed")]
    public async Task A_first_party_sign_in_that_ends_once_its_session_is_written_leaves_its_tokens_to_that_session(string ends)
    {
        _time.SetUtcNow(DateTimeOffset.UtcNow);
        var keys = new KeysFailing(new EphemeralDataProtectionProvider());
        var merged = false;
        var guests = Guests;
        var steps = FirstPartySteps(() => { });
        _provider = form => form.Contains("grant_type=urn%3Alevee%3Aparams%3Aoauth%3Agrant-type%3Aguest", StringComparison.Ordinal) ? guests(form)
            : form.Contains("person_token=", StringComparison.Ordinal) ? Merged(() => Volatile.Write(ref merged, true))
            : steps(form);
        await FirstPartyWebAsync(services: s => s.AddSingleton<IDataProtectionProvider>(keys));
        var (jar, guestToken) = await GuestCodeSentAsync();
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _sessions!.ObservesCancellation = true;
        var once = 0;
        _sessions.AfterWrite = () =>
        {
            if (Volatile.Read(ref merged) && Interlocked.Exchange(ref once, 1) == 0)
            {
                switch (ends)
                {
                    case "cookie-unsealed":
                        keys.Failing = "Levee.Web.Session.Credential";
                        return;
                    case "read-back-unreadable":
                        _sessions.Garbled = true;
                        throw new TimeoutException("The store's answer was lost.");
                    case "read-back-stopped":
                        gone.Cancel();
                        throw new TimeoutException("The store's answer was lost.");
                }
                // The guest merged and the person's record kept: the browser leaves before the guest's record moves on to it.
                gone.Cancel();
                if (ends == "answer-lost")
                {
                    throw new OperationCanceledException(gone.Token);
                }
            }
        };

        var signing = PostCancellableAsync("/start/code", jar.Header, gone.Token, guestToken);
        if (ends is "cookie-unsealed" or "read-back-unreadable")
        {
            using var answered = await signing;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answered.StatusCode);
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signing);
        }
        var ended = await _handled.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(1, once);
        if (ends is "cookie-unsealed" or "read-back-unreadable")
        {
            Assert.Equal(LeveeErrors.SignInUnavailable, ended);
        }
        else
        {
            Assert.EndsWith("CanceledException", ended, StringComparison.Ordinal);
        }
        Assert.False(RevokedAny("person-refresh"));
    }

    /// <summary>What the sign-in's endpoint answered, or the exception it ended with: set as it ends, however the client stopped waiting.</summary>
    private readonly TaskCompletionSource<string> _handled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task<WebApplication> FirstPartyWebAsync(Action<IServiceCollection>? services = null) => WebAsync(
        services: services,
        oidc: o => o.Configuration!.AdditionalData["levee_challenge_endpoint"] = "https://identity.test/connect/challenge",
        map: web =>
        {
            web.MapPost("/start/send", async (HttpContext http, CancellationToken ct) =>
                await http.SendSignInCodeAsync("person@example.test", ct) is { IsSuccess: false } failed ? LeveeResults.Failure(failed.Error!) : Results.Ok());
            web.MapPost("/start/check", async (HttpContext http, CancellationToken ct) =>
                await http.VerifySignInCodeAsync("123456", ct: ct) is { IsSuccess: false } failed ? LeveeResults.Failure(failed.Error!) : Results.Ok());
            web.MapPost("/start/code", (HttpContext http, CancellationToken ct) => SignInHandledAsync(http, ct));
            // An app's endpoint passing no token of its own: the request's end is the helper's to answer.
            web.MapPost("/start/code-untokened", (Delegate)((HttpContext http) => SignInHandledAsync(http, CancellationToken.None)));
        });

    /// <summary>The browser made a guest, then sent a code as that guest: its cookies, and the guest's antiforgery token its page holds.</summary>
    private async Task<(Jar Jar, string GuestToken)> GuestCodeSentAsync()
    {
        var jar = new Jar();
        jar.Put(Browser);
        string guestToken;
        using (var started = await SendAsync("/start", Browser, htmx: true, method: HttpMethod.Post))
        {
            jar.Apply(started);
            guestToken = System.Text.Json.JsonDocument.Parse(Assert.Single(started.Headers.GetValues("HX-Trigger"))).RootElement
                .GetProperty("levee:antiforgery").GetProperty("token").GetString()!;
        }
        using var sent = await PostCancellableAsync("/start/send", jar.Header, Ct, guestToken);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        jar.Apply(sent);
        return (jar, guestToken);
    }

    private async Task<IResult> SignInHandledAsync(HttpContext http, CancellationToken ct)
    {
        try
        {
            var signedIn = await http.SignInWithCodeAsync("123456", ct: ct);
            _handled.TrySetResult(signedIn.IsSuccess ? "signed-in" : signedIn.Error!.Code);
            return signedIn.IsSuccess ? Results.Ok() : LeveeResults.Failure(signedIn.Error!);
        }
        catch (Exception e)
        {
            _handled.TrySetResult(e.GetType().Name);
            throw;
        }
    }

    /// <summary>The provider's first-party steps: the code sent, then verified, the person signed in by its verification, and a revocation.</summary>
    private Func<string, Task<HttpResponseMessage>> FirstPartySteps(Action granted) => form =>
    {
        if (form.Contains("login_hint=", StringComparison.Ordinal))
        {
            return Task.FromResult(Json(Sent));
        }
        if (form.Contains("auth_session=", StringComparison.Ordinal))
        {
            return Task.FromResult(Json($$"""{"verification":"v1","levee_verified_at":{{_time.GetUtcNow().ToUnixTimeSeconds()}},"expires_in":600}"""));
        }
        if (form.Contains("levee_verification_token=", StringComparison.Ordinal))
        {
            granted();
            return Task.FromResult(GuestAnswer("person-access", "person-refresh", caller: "person", web: null, subject: "p1", firstParty: "web"));
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    };

    private static Task<HttpResponseMessage> Merged(Action merged)
    {
        merged();
        return Task.FromResult(Json("""{"merged":true}"""));
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static IEnumerable<string> SetCookies(HttpResponseMessage response) => response.Headers.TryGetValues("Set-Cookie", out var set) ? set : [];

    private async Task<HttpResponseMessage> PostCancellableAsync(string path, string cookie, CancellationToken ct, string? requestToken = null)
    {
        using var client = _web!.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.test" + path);
        var (header, token) = Browsed(cookie);
        request.Headers.Add("Cookie", header);
        request.Headers.Add("RequestVerificationToken", requestToken ?? token);
        return await client.SendAsync(request, ct);
    }

    /// <summary>A key ring that seals nothing for the purpose it's failing for, as one its repository can't be read for; every other as it was.</summary>
    private sealed class KeysFailing(IDataProtectionProvider inner) : IDataProtectionProvider
    {
        public volatile string? Failing;

        public IDataProtector CreateProtector(string purpose) => new Purpose(this, purpose, inner.CreateProtector(purpose));

        private sealed class Purpose(KeysFailing keys, string purpose, IDataProtector protector) : IDataProtector
        {
            public IDataProtector CreateProtector(string sub) => new Purpose(keys, purpose, protector.CreateProtector(sub));

            public byte[] Protect(byte[] plaintext) => keys.Failing == purpose ? throw new CryptographicException("The key ring couldn't be read.") : protector.Protect(plaintext);

            public byte[] Unprotect(byte[] protectedData) =>
                keys.Failing == purpose ? throw new CryptographicException("The key ring couldn't be read.") : protector.Unprotect(protectedData);
        }
    }
}
