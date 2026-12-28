using System.Net;
using System.Text.Json;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A provider sign-in (<c>sid</c>) ended for every client it reached: by its web's revocation or its person's sign-out, each
/// token carrying it refused as it's used (a request, a stream, introspection, a refresh), its cookie signing no one in, and
/// the app told once of a confirmed sign-out. Another sign-in of the same person goes on.
/// </summary>
public sealed partial class IdentityHostTests
{
    private const string Other = "other";

    private static async Task<Database> TwoWebsAsync(IdentityHostTests tests)
    {
        var db = await tests.DatabaseAsync();
        await using var source = NpgsqlDataSource.Create(db.Owner);
        await LeveeIdentitySetup.WebClientAsync(source, Other, Other + "-secret", new Uri(Web), new Uri(OtherSignedOut), Ct);
        return db;
    }

    private static async Task RevokedAsync(HttpClient http, string client, JsonElement tokens)
    {
        using var revoked = await http.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = client, ["client_secret"] = client + "-secret", ["token"] = tokens.GetProperty("refresh_token").GetString()!,
            ["token_type_hint"] = "refresh_token",
        }), Ct);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
    }

    private static string Sid(JsonElement tokens) => IdClaims(tokens).GetProperty("sid").GetString()!;

    private static async Task<HttpStatusCode> WhoStatusAsync(HttpClient http, JsonElement tokens) =>
        (await SendAsync(http, "identity.whoami", new { }, tokens.GetProperty("access_token").GetString())).Status;

    private async Task<string> ResourceServerAsync(Database db)
    {
        var resource = $"rs-{Guid.CreateVersion7():N}";
        await using var source = NpgsqlDataSource.Create(db.Owner);
        await LeveeIdentitySetup.ResourceServerAsync(source, resource, "rs-secret", Ct);
        return resource;
    }

    /// <summary>A signed-in stream opened with <paramref name="tokens"/>, <paramref name="end"/> run once its first item is read: what it said until it closed.</summary>
    private static async Task<List<string>> StreamedAsync(WebApplication app, HttpClient http, JsonElement tokens, Func<Task> end)
    {
        var options = app.Services.GetRequiredService<LeveeOptions>();
        options.SubscriptionKeepAlive = TimeSpan.FromMilliseconds(40);
        options.SubscriptionRecheck = TimeSpan.FromMilliseconds(150);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Get, "ops/identity.watch_signed_in/events?input=" + Uri.EscapeDataString("{}"));
        request.Headers.Authorization = new("Bearer", tokens.GetProperty("access_token").GetString());
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var said = new List<string>();
        var ended = false;
        string? line;
        while ((line = await reader.ReadLineAsync(timeout.Token)) is not null)
        {
            said.Add(line);
            if (line.StartsWith("data: 1", StringComparison.Ordinal) && !ended)
            {
                ended = true;
                await end();
            }
        }
        return said;
    }

    private static void EndedUnauthenticated(List<string> said)
    {
        Assert.Contains(said, l => l.StartsWith("data: 1", StringComparison.Ordinal));
        Assert.Contains(said, l => l.Contains("\"code\":\"unauthenticated\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_web_revoking_its_session_ends_it_for_every_client_it_reached_and_another_sign_in_of_the_same_person_goes_on()
    {
        var db = await TwoWebsAsync(this);
        var resource = await ResourceServerAsync(db);
        await using var app = await HostAsync(db, m => Decided(m.Passwords()));
        await UserAsync(app, "max.sessions@example.test", "Correct-horse-61");
        using var browser = Client(app);
        using var phone = Client(app);
        await PasswordAsync(browser, "max.sessions@example.test", "Correct-horse-61");
        await PasswordAsync(phone, "max.sessions@example.test", "Correct-horse-61");
        var web = await AuthorizedAsync(browser, "web");
        var other = await AuthorizedAsync(browser, Other);
        var second = await AuthorizedAsync(phone, "web");

        await RevokedAsync(browser, "web", web);

        Assert.Equal(Sid(web), Sid(other));
        Assert.NotEqual(Sid(web), Sid(second));
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (await WhoStatusAsync(browser, web), await WhoStatusAsync(browser, other)));
        var refused = await RefreshedAsync(browser, other, Other);
        Assert.Equal(("invalid_grant", "The sign-in this token carries no longer holds."), (Error(refused), refused.GetProperty("error_description").GetString()));
        Assert.False(refused.TryGetProperty("error_uri", out _));
        Inactive(await IntrospectAsync(browser, resource, "rs-secret", other.GetProperty("access_token").GetString()!));
        // Its cookie signs no one in: the browser is asked to sign in again.
        using (var again = await browser.GetAsync("connect/authorize?client_id=web&response_type=code&scope=openid&redirect_uri="
                   + Uri.EscapeDataString(Web) + "&code_challenge=x&code_challenge_method=S256", Ct))
        {
            Assert.Equal("/Identity/Account/Login", new Uri(new Uri("https://localhost/"), again.Headers.Location!).AbsolutePath);
        }
        Assert.Equal(HttpStatusCode.OK, await WhoStatusAsync(phone, second));
        Assert.True((await RefreshedAsync(phone, second, "web")).TryGetProperty("access_token", out _));
    }

    [Fact]
    public async Task A_confirmed_sign_out_tells_the_app_once_and_one_asked_about_ends_only_the_browsers_own_session()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Decided(m.Passwords().SignsOut(ended => new ForgetSession(ended.Subject, ended.Session))));
        var nia = await UserAsync(app, "nia.sessions@example.test", "Correct-horse-62");
        using var a = Client(app);
        using var b = Client(app);
        using var c = Client(app);
        var atA = await SignInAsync(a, "nia.sessions@example.test", "Correct-horse-62");
        var atB = await SignInAsync(b, "nia.sessions@example.test", "Correct-horse-62");
        var atC = await SignInAsync(c, "nia.sessions@example.test", "Correct-horse-62");

        // A web's sign-out: its revocation first, then the provider's, with the ID token it was given.
        await RevokedAsync(a, "web", atA);
        using var signedOut = await EndSessionAsync(a, atA.GetProperty("id_token").GetString(), WebSignedOut);
        using var twice = await EndSessionAsync(a, atA.GetProperty("id_token").GetString(), WebSignedOut);
        // On b, a hint naming c's sign-in is asked about, and confirming it signs b's own out.
        using var asked = await EndSessionAsync(b, atC.GetProperty("id_token").GetString(), WebSignedOut);
        var returnUrl = System.Web.HttpUtility.ParseQueryString(new Uri(new Uri("https://localhost/"), asked.Headers.Location!).Query)["returnUrl"]!;
        var page = await b.GetStringAsync("Identity/Account/Logout?returnUrl=" + Uri.EscapeDataString(returnUrl), Ct);
        using var confirmed = await b.PostAsync("Identity/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ReturnUrl"] = returnUrl, ["__RequestVerificationToken"] = Antiforgery().Match(page).Groups[1].Value,
        }), Ct);
        using var returned = await b.GetAsync(confirmed.Headers.Location!.ToString().TrimStart('/'), Ct);

        Assert.StartsWith(WebSignedOut, signedOut.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith(WebSignedOut, twice.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.True(AsksFirst(asked));
        Assert.Equal(HttpStatusCode.Redirect, returned.StatusCode);
        Assert.Single(SignedOut.Told, t => t == (nia, Sid(atA)));
        Assert.Single(SignedOut.Told, t => t == (nia, Sid(atB)));
        Assert.DoesNotContain(SignedOut.Told, t => t.Session == Sid(atC));
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), (await WhoStatusAsync(b, atB), await WhoStatusAsync(c, atC)));
    }

    [Fact]
    public async Task A_sign_out_the_app_failed_to_hear_is_told_by_the_last_sweep_that_could_come_under_the_shortest_lifetime_and_one_shorter_refuses_the_start_but_guests_alone_dont()
    {
        var db = await DatabaseAsync();
        var shorter = SignInCaller.ShortestLifetime - TimeSpan.FromSeconds(1);
        var signsOut = (Action<SignInMethods>)(m => Decided(m.Passwords().SignsOut(ended => new ForgetSession(ended.Subject, ended.Session))));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, signsOut, levee: o => o.IdempotencyKeyLifetime = shorter));
        // A guest's move keeps its answer for good, under its own claim: no lifetime of the dispatcher's is too short for it.
        await (await HostAsync(db, Guests, levee: o => o.IdempotencyKeyLifetime = shorter)).DisposeAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, signsOut, services: s => s.AddSingleton<TimeProvider>(clock),
            levee: o => o.IdempotencyKeyLifetime = SignInCaller.ShortestLifetime);
        var pia = await UserAsync(app, "pia.sessions@example.test", "Correct-horse-66");
        using var a = Client(app);
        var atA = await SignInAsync(a, "pia.sessions@example.test", "Correct-horse-66");
        SignedOut.FailingOnce[Sid(atA)] = true;

        using (await EndSessionAsync(a, atA.GetProperty("id_token").GetString(), WebSignedOut))
        {
        }
        // A sweep just before it settles leaves it to the request, so the next, a whole interval on, is the last that could come.
        clock.Advance(SignInCaller.Settle - TimeSpan.FromSeconds(1));
        await SweepAsync(app);
        var settling = SignedOut.Told.Count(t => t.Session == Sid(atA));
        clock.Advance(IdentitySweep.Every);
        await SweepAsync(app);

        Assert.Equal(SignInChecks.LifetimeTooShort.Format(shorter, "o.SignIn.SignsOut", SignInCaller.ShortestLifetime), refused.Message);
        Assert.Equal(0, settling);
        Assert.Single(SignedOut.Told, t => t == (pia, Sid(atA)));
    }

    [Fact]
    public async Task A_sweep_tells_every_untold_sign_out_past_its_page_each_once_so_none_but_a_failed_send_is_stranded_by_the_next()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        // The test's sweeps alone, so none of the Host's comes between.
        await using var app = await HostAsync(db, m => Decided(m.Passwords().SignsOut(ended => new ForgetSession(ended.Subject, ended.Session))),
            services: s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.Remove(s.Single(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) && d.ImplementationType == typeof(IdentitySweep)));
            },
            levee: o => o.IdempotencyKeyLifetime = SignInCaller.ShortestLifetime);
        var batch = Guid.CreateVersion7().ToString("N");
        var sessions = Enumerable.Range(0, 5).Select(i => $"paged-{batch}-{i}").ToList();
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            foreach (var (session, i) in sessions.Select((s, i) => (s, i)))
            {
                await using var insert = source.CreateCommand("""
                    insert into identity.levee_ended_sessions (session, subject, ended_at, signed_out_at) values ($1, 'paged', $2, $2)
                    """);
                insert.Parameters.AddWithValue(session);
                insert.Parameters.AddWithValue(clock.GetUtcNow() - TimeSpan.FromMinutes(6) - TimeSpan.FromSeconds(sessions.Count - i));
                await insert.ExecuteNonQueryAsync(Ct);
            }
        }
        var (failing, rest) = (sessions[0], sessions[1..]);
        SignedOut.FailingOnce[failing] = true;

        await RetryAsync(app);
        var toldFirst = SignedOut.Told.Where(t => sessions.Contains(t.Session)).Select(t => t.Session).ToList();
        clock.Advance(IdentitySweep.Every);
        await RetryAsync(app);
        List<string> stranded = [];
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        await using (var read = source.CreateCommand("select session from identity.levee_ended_sessions where stranded_at is not null and session like 'paged-%'"))
        await using (var reader = await read.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                stranded.Add(reader.GetString(0));
            }
        }

        Assert.Equal(rest, toldFirst.Order());
        Assert.Equal(rest, SignedOut.Told.Where(t => sessions.Contains(t.Session)).Select(t => t.Session).Order());
        Assert.Equal([failing], stranded);

        static async Task RetryAsync(WebApplication app)
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SessionEnds>().RetryAsync(Ct, page: 2);
        }
    }

    [Fact]
    public async Task A_sign_out_the_app_failed_to_hear_is_told_by_the_sweep_and_one_past_the_replay_window_never()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => Decided(m.Passwords().SignsOut(ended => new ForgetSession(ended.Subject, ended.Session))));
        var ola = await UserAsync(app, "ola.sessions@example.test", "Correct-horse-63");
        using var a = Client(app);
        using var b = Client(app);
        var atA = await SignInAsync(a, "ola.sessions@example.test", "Correct-horse-63");
        var atB = await SignInAsync(b, "ola.sessions@example.test", "Correct-horse-63");
        SignedOut.FailingOnce[Sid(atA)] = true;
        SignedOut.FailingOnce[Sid(atB)] = true;

        using (await EndSessionAsync(a, atA.GetProperty("id_token").GetString(), WebSignedOut))
        using (await EndSessionAsync(b, atB.GetProperty("id_token").GetString(), WebSignedOut))
        {
        }
        var untold = SignedOut.Told.Count(t => t.Subject == ola);
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        await using (var aged = source.CreateCommand($"""
            update identity.levee_ended_sessions set signed_out_at = now() - interval '6 minutes' where session = '{Sid(atA)}';
            update identity.levee_ended_sessions set signed_out_at = now() - interval '25 hours' where session = '{Sid(atB)}';
            """))
        {
            await aged.ExecuteNonQueryAsync(Ct);
        }
        await SweepAsync(app);
        await SweepAsync(app);
        // Confirmed again past the window (another path, a race with the sweep), it's still never sent.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SessionEnds>().SignedOutAsync(ola, Sid(atB), Ct);
        }

        Assert.Equal(0, untold);
        Assert.Single(SignedOut.Told, t => t == (ola, Sid(atA)));
        Assert.DoesNotContain(SignedOut.Told, t => t.Session == Sid(atB));
    }

    [Fact]
    public async Task A_sign_out_operation_that_isnt_an_unscoped_idempotent_write_refuses_the_start()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => m.Passwords().SignsOut(ended => new ReadSession(ended.Session))));
        await using var held = await HostAsync(db, m => m.Passwords().SignsOut(ended => new ForgetSession(ended.Subject, ended.Session)));

        Assert.Equal(SignInChecks.OperationMisdeclared.Format("ReadSession", "o.SignIn.SignsOut",
            "an internal, idempotent write of no one's scope, Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent"), refused.Message);
    }

    [Fact]
    public async Task An_ended_browser_session_approves_no_device_and_a_device_it_approved_before_keeps_its_own()
    {
        var db = await DatabaseAsync();
        var cli = $"cli-{Guid.CreateVersion7():N}";
        await using (var source = NpgsqlDataSource.Create(db.Owner))
        {
            await LeveeIdentitySetup.DeviceClientAsync(source, cli, "Acme CLI", Ct);
        }
        await using var app = await HostAsync(db);
        await UserAsync(app, "pia.sessions@example.test", "Correct-horse-64");
        using var browser = Client(app);
        using var device = Client(app);
        var tokens = await SignInAsync(browser, "pia.sessions@example.test", "Correct-horse-64");
        var before = await DeviceAsync(device, cli);
        using (await AnswerAsync(browser, before.GetProperty("user_code").GetString()!, allow: true))
        {
        }
        var approved = await PollAsync(device, cli, before);

        await RevokedAsync(browser, "web", tokens);
        var after = await DeviceAsync(device, cli);
        using var asked = await browser.GetAsync($"Identity/Account/Device?user_code={after.GetProperty("user_code").GetString()}", Ct);

        Assert.Equal("/Identity/Account/Login", new Uri(new Uri("https://localhost/"), asked.Headers.Location!).AbsolutePath);
        Assert.NotEqual(Sid(tokens), (await WhoAsync(device, approved)).Session);
        Assert.Equal(HttpStatusCode.OK, await WhoStatusAsync(device, approved));
    }

    [Fact]
    public async Task A_staff_stream_and_introspection_end_with_its_grant_alone_and_with_its_session_alone()
    {
        var db = await DatabaseAsync();
        var resource = await ResourceServerAsync(db);
        await using var app = await HostAsync(db, m => Decided(m.Passwords()), staff: true);
        foreach (var name in new[] { "quinn", "rae" })
        {
            var subject = await UserAsync(app, $"{name}.staff@example.test", "Correct-horse-65");
            await ConfirmedAsync(app, subject, $"{name}.staff@example.test");
        }
        var quinnsGrant = await StaffGrantAsync(app, "quinn.staff@example.test");
        await StaffGrantAsync(app, "rae.staff@example.test");
        using var quinn = Client(app);
        using var rae = Client(app);
        await PasswordAsync(quinn, "quinn.staff@example.test", "Correct-horse-65");
        await PasswordAsync(rae, "rae.staff@example.test", "Correct-horse-65");
        var byGrant = await AuthorizedAsync(quinn, "admin");
        var bySession = await AuthorizedAsync(rae, "admin");

        var grantRevoked = await StreamedAsync(app, quinn, byGrant, () => StaffRevokedAsync(app, quinnsGrant.Id));
        var sessionEnded = await StreamedAsync(app, rae, bySession, () => RevokedAsync(rae, "admin", bySession));

        EndedUnauthenticated(grantRevoked);
        EndedUnauthenticated(sessionEnded);
        Inactive(await IntrospectAsync(quinn, resource, "rs-secret", byGrant.GetProperty("access_token").GetString()!));
        Inactive(await IntrospectAsync(rae, resource, "rs-secret", bySession.GetProperty("access_token").GetString()!));
    }

    [Fact]
    public async Task A_stream_whose_token_expired_is_opened_again_with_a_refreshed_one_and_ends_for_good_where_its_sign_in_ended_too()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, m => Decided(m.Passwords()), services: s => s.AddSingleton<TimeProvider>(clock));
        await UserAsync(app, "sol.sessions@example.test", "Correct-horse-66");
        using var http = Client(app);
        var tokens = await SignInAsync(http, "sol.sessions@example.test", "Correct-horse-66");

        var expired = await StreamedAsync(app, http, tokens, () =>
        {
            clock.Advance(TimeSpan.FromMinutes(16));
            return Task.CompletedTask;
        });
        var refreshed = await RefreshedAsync(http, tokens, "web");
        var ended = await StreamedAsync(app, http, refreshed, async () =>
        {
            await RevokedAsync(http, "web", refreshed);
            clock.Advance(TimeSpan.FromMinutes(16));
        });

        Assert.Contains(expired, l => l.Contains($"\"code\":\"{LeveeErrors.CredentialExpired}\"", StringComparison.Ordinal));
        Assert.DoesNotContain(expired, l => l.Contains("\"code\":\"unauthenticated\"", StringComparison.Ordinal));
        EndedUnauthenticated(ended);
    }
}
