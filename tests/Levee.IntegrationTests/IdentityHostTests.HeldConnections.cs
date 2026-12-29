using System.Net.Http.Json;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The identity login's work that holds a connection while it takes another (a web's refresh in its turn, the sweep, a
/// consent's turn), admitted at most one fewer at once than the pool holds, so at the ceiling's least they wait on each other
/// and never all on the pool.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static void NoHostedSweep(IServiceCollection services) =>
        services.Remove(services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(IdentitySweep)));

    private static string SessionKey(string browser) =>
        Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(browser)));

    private static async Task<JsonElement> WebRefreshAsync(WebApplication app, string refresh, string session, CancellationToken ct)
    {
        using var http = Client(app);
        using var response = await http.PostAsync("connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = "web", ["client_secret"] = "web-secret", ["levee_session"] = session,
        }), ct);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private static async Task<long> AdvisoryWaitersAsync(NpgsqlConnection watcher)
    {
        await using var command = new NpgsqlCommand("select count(*) from pg_locks where locktype = 'advisory' and not granted and database = (select oid from pg_database where datname = current_database())", watcher);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>
    /// At the least a ceiling holds the identity login to (three: two for sign-in), webs' refreshes at once, each in its turn
    /// while its checks take another connection, and the sweep beside them, all finish: one is admitted at a time, and one
    /// canceled while it waits on its turn or its connection gives its admission back.
    /// </summary>
    [Fact]
    public async Task Webs_refreshes_at_once_and_the_sweep_finish_at_the_identity_logins_least()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes, settings: IdentityCeiling(3), services: NoHostedSweep);
        var held = app.Services.GetRequiredService<HeldConnections>();
        Assert.Equal(1, held.Capacity);
        var sessions = new List<(string Refresh, string Key)>();
        for (var i = 0; i < 6; i++)
        {
            using var browser = Client(app);
            var tokens = await CodeSignInAsync(browser, Address());
            sessions.Add((tokens.GetProperty("refresh_token").GetString()!, SessionKey($"browser {i}")));
        }
        await using var locker = new NpgsqlConnection(db.Owner);
        await locker.OpenAsync(Ct);
        await using var watcher = new NpgsqlConnection(db.Owner);
        await watcher.OpenAsync(Ct);
        // Each refresh, once admitted, holds its turn's connection and waits on its turn until the test lets go.
        foreach (var (_, key) in sessions)
        {
            await using var turn = new NpgsqlCommand("select pg_advisory_lock(hashtextextended($1, 4))", locker) { Parameters = { new() { Value = "web\n" + key } } };
            await turn.ExecuteNonQueryAsync(Ct);
        }

        // Canceled waiting on its turn, its transaction begun.
        using (var canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct))
        {
            var waiting = WebRefreshAsync(app, sessions[0].Refresh, sessions[0].Key, canceled.Token);
            await UntilAsync(async () => await AdvisoryWaitersAsync(watcher) == 1, "a refresh waiting on its turn");
            await canceled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }
        await (await held.AdmitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct)).DisposeAsync();
        // Canceled admitted, before or as it takes its connection, the pool's two held here.
        var source = app.Services.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login);
        using (var canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct))
        {
            var mine = await held.AdmitAsync(Ct);
            var waiting = WebRefreshAsync(app, sessions[0].Refresh, sessions[0].Key, canceled.Token);
            await UntilAsync(() => Task.FromResult(held.Waiting == 1), "a refresh waiting to be admitted");
            var both = new[] { await source.OpenConnectionAsync(Ct), await source.OpenConnectionAsync(Ct) };
            try
            {
                await mine.DisposeAsync();
                // Admitted, its next step is its turn's connection, which only these two could give it.
                await UntilAsync(() => Task.FromResult(held.Waiting == 0), "the refresh admitted");
                await canceled.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
                await (await held.AdmitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct)).DisposeAsync();
            }
            finally
            {
                foreach (var connection in both)
                {
                    await connection.DisposeAsync();
                }
            }
        }

        var refreshes = sessions.Select(s => WebRefreshAsync(app, s.Refresh, s.Key, Ct)).ToArray();
        await UntilAsync(async () => await AdvisoryWaitersAsync(watcher) == 1 && held.Waiting == 5, "one refresh in its turn and five waiting to be admitted");
        var swept = ActivatorUtilities.CreateInstance<IdentitySweep>(app.Services).SweepAsync(Ct);
        await UntilAsync(() => Task.FromResult(held.Waiting == 6), "the sweep waiting to be admitted beside them");
        await using (var unlock = new NpgsqlCommand("select pg_advisory_unlock_all()", locker))
        {
            await unlock.ExecuteNonQueryAsync(Ct);
        }
        var answered = await Task.WhenAll(refreshes).WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.All(answered, a => Assert.True(a.TryGetProperty("access_token", out _), a.ToString()));
        Assert.True(await swept.WaitAsync(TimeSpan.FromSeconds(60), Ct));
    }

    /// <summary>
    /// At its least with third-party clients and guests (four: three for sign-in), a consent's turn held while the sweep settles
    /// a guest's move left under way: no connection held across its send, its tokens ended once it's done.
    /// </summary>
    [Fact]
    public async Task The_sweep_settles_a_guests_move_beside_a_consents_turn_at_the_identity_logins_least()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: Guests, settings: IdentityCeiling(4), services: NoHostedSweep);
        using var http = Client(app);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(await GuestAsync(http)))).Body.GetProperty("subject").GetString()!;
        string member;
        using (var scope = app.Services.CreateScope())
        {
            member = (await scope.ServiceProvider.GetRequiredService<Accounts>().CreateAsync())!.Id;
        }
        await BegunMoveAsync(app, subject, member);
        await OwnerAsync(db, $"update identity.levee_guest_moves set created_at = now() - interval '10 minutes' where guest = '{subject}'");

        bool finished;
        await using (var scope = app.Services.CreateAsyncScope())
        await using (await scope.ServiceProvider.GetRequiredService<ThirdPartyStore>().TurnAsync("a consent", Ct))
        {
            finished = await ActivatorUtilities.CreateInstance<IdentitySweep>(app.Services).SweepAsync(Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        }

        Assert.True(finished);
        Assert.Equal(1, Outbox.Promotions[$"{subject}->{member}"]);
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictTokens\" where \"Subject\" = '{subject}' and \"Status\" <> 'revoked'"));
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictAuthorizations\" where \"Subject\" = '{subject}' and \"Status\" <> 'revoked'"));
        Assert.True((long)(await OwnerScalarAsync(db, $"select count(*) from identity.\"OpenIddictTokens\" where \"Subject\" = '{subject}'"))! > 0);
    }

    /// <summary>
    /// A consent's bounded turn, with an identity pool of two: its wait covers its admission, its connection and its lock
    /// together. Uncontended, a zero wait takes it; where any of them runs out it's null, the admission and the connection given back;
    /// the caller's own cancellation stays a cancellation.
    /// </summary>
    [Fact]
    public async Task A_bounded_consent_turn_waits_its_bound_across_admission_connection_and_lock_and_holds_nothing_once_out()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await ThirdPartyHostAsync(db, services: s =>
        {
            PoolOfTwo(s);
            NoHostedSweep(s);
            s.AddSingleton<TimeProvider>(clock);
        });
        var held = app.Services.GetRequiredService<HeldConnections>();
        var identity = app.Services.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login);
        await using var scope = app.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ThirdPartyStore>();
        async Task GivenBackAsync()
        {
            await (await held.AdmitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct)).DisposeAsync();
            await using var first = await identity.OpenConnectionAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
            await using var second = await identity.OpenConnectionAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        }

        // A zero wait takes an idle connection: a new one is waited for.
        await (await identity.OpenConnectionAsync(Ct)).DisposeAsync();
        var uncontended = await store.TryTurnAsync("a consent", TimeSpan.Zero, Ct);
        Assert.NotNull(uncontended);
        await uncontended.DisposeAsync();

        await using (await held.AdmitAsync(Ct))
        {
            Assert.Null(await store.TryTurnAsync("a consent", TimeSpan.Zero, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct));
            var bounded = store.TryTurnAsync("a consent", TimeSpan.FromSeconds(1), Ct);
            await UntilAsync(() => Task.FromResult(held.Waiting == 1), "the turn waiting to be admitted");
            clock.Advance(TimeSpan.FromMilliseconds(999));
            Assert.False(bounded.IsCompleted);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Null(await bounded.WaitAsync(TimeSpan.FromSeconds(5), Ct));
            Assert.Equal(0, held.Waiting);
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var waiting = store.TryTurnAsync("a consent", TimeSpan.FromSeconds(30), canceled.Token);
            await UntilAsync(() => Task.FromResult(held.Waiting == 1), "the turn waiting to be admitted");
            await canceled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            Assert.Equal(0, held.Waiting);
        }
        await GivenBackAsync();

        // Admitted, the pool's two taken.
        var both = new[] { await identity.OpenConnectionAsync(Ct), await identity.OpenConnectionAsync(Ct) };
        try
        {
            Assert.Null(await store.TryTurnAsync("a consent", TimeSpan.Zero, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct));
            var bounded = store.TryTurnAsync("a consent", TimeSpan.FromSeconds(1), Ct);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Null(await bounded.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        }
        finally
        {
            foreach (var connection in both)
            {
                await connection.DisposeAsync();
            }
        }
        await GivenBackAsync();

        // The key's lock held elsewhere: admitted and connected, it runs out on the lock.
        await using var locker = new NpgsqlConnection(db.Owner);
        await locker.OpenAsync(Ct);
        await using (var take = new NpgsqlCommand("select pg_advisory_lock(hashtextextended('levee_consents:' || $1, 0))", locker))
        {
            take.Parameters.Add(new() { Value = "a consent" });
            await take.ExecuteNonQueryAsync(Ct);
        }
        Assert.Null(await store.TryTurnAsync("a consent", TimeSpan.Zero, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct));
        var locked = store.TryTurnAsync("a consent", TimeSpan.FromSeconds(1), Ct);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await locked.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        await GivenBackAsync();

        // What its admission took comes out of what's left for the lock.
        var admission = await held.AdmitAsync(Ct);
        var shared = store.TryTurnAsync("a consent", TimeSpan.FromSeconds(1), Ct);
        await UntilAsync(() => Task.FromResult(held.Waiting == 1), "the turn waiting to be admitted");
        clock.Advance(TimeSpan.FromMilliseconds(600));
        await admission.DisposeAsync();
        await UntilAsync(() => Task.FromResult(held.Waiting == 0), "the turn admitted");
        clock.Advance(TimeSpan.FromMilliseconds(400));
        Assert.Null(await shared.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        await GivenBackAsync();
    }

    /// <summary>
    /// A way in removed under its account's lock asks the address router, which a platform read may answer from who holds the
    /// address, on another connection: admitted as the rest are, so at the least it waits for a refresh's turn to end.
    /// </summary>
    [Fact]
    public async Task A_way_in_removed_under_its_lock_is_admitted_beside_the_rest_at_the_identity_logins_least()
    {
        var db = await DatabaseAsync();
        var (key, address) = (Guid.NewGuid().ToString("N"), Address());
        await using var app = await HostAsync(db, m => Routed(m.Passwords(secondFactor: true)), settings: IdentityCeiling(3),
            services: s => { TestProviderAdded(s); NoHostedSweep(s); });
        var held = app.Services.GetRequiredService<HeldConnections>();
        using var http = ExternalClient(app, key, "Ada");
        await SendCodeAsync(http, address);
        await VerifyAsync(http, address);
        using var added = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", "Test"));
        using var back = await http.GetAsync(added.Headers.Location!.ToString().TrimStart('/'), Ct);
        var account = (await HolderOfAsync(app, key))!;
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await users.AddPasswordAsync((await users.FindByIdAsync(account))!, "Correct-horse-7");
        }
        await SendCodeAsync(http, address);
        await VerifyAsync(http, address);
        var token = await FormTokenAsync(http, "Identity/Account/Login");

        Task<HttpResponseMessage> removing;
        await using (await held.AdmitAsync(Ct))
        {
            removing = PostTokenAsync(http, token, "Identity/Account/Logins", "Remove", ("Provider", "Test"), ("Key", key));
            await UntilAsync(() => Task.FromResult(held.Waiting == 1), "the removal waiting to be admitted");
            Assert.False(removing.IsCompleted);
        }
        using var removed = await removing.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.Equal(System.Net.HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Null(await HolderOfAsync(app, key));
    }
}
