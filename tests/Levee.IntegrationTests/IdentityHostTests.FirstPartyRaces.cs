using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A first-party sign-in's steps raced on connections of their own: each request held at the lock its step takes until every one
/// waits there, so none gets ahead, and a step that took no lock never waits and fails the test.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>A lock the owner takes and holds in a transaction of its own, until it's released or let go.</summary>
    private sealed class Held : IAsyncDisposable
    {
        private readonly NpgsqlConnection _owner;
        private readonly NpgsqlTransaction _transaction;
        private readonly NpgsqlConnection _observer;

        private Held(NpgsqlConnection owner, NpgsqlTransaction transaction, NpgsqlConnection observer) =>
            (_owner, _transaction, _observer) = (owner, transaction, observer);

        public static async Task<Held> TakeAsync(Database db, string sql)
        {
            var owner = new NpgsqlConnection(db.Owner);
            await owner.OpenAsync(Ct);
            var transaction = await owner.BeginTransactionAsync(Ct);
            await using (var take = new NpgsqlCommand(sql, owner, transaction))
            {
                await take.ExecuteNonQueryAsync(Ct);
            }
            var observer = new NpgsqlConnection(db.Owner);
            await observer.OpenAsync(Ct);
            return new(owner, transaction, observer);
        }

        /// <summary>
        /// Until <paramref name="count"/> of the Host's connections wait behind this lock, directly or queued behind one that does;
        /// failed if they don't within the test's patience. Read from a connection of its own, outside any transaction, whose
        /// view of the server's activity is never one read before.
        /// </summary>
        public async Task WaitedOnByAsync(int count)
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            for (var waiting = 0L; waiting < count;)
            {
                Assert.True(DateTimeOffset.UtcNow < deadline, $"{waiting} of {count} requests waited behind the lock held.");
                await Task.Delay(50, Ct);
                await using var read = new NpgsqlCommand("""
                    with recursive behind (pid) as (
                      select a.pid from pg_stat_activity a where $1 = any (pg_blocking_pids(a.pid))
                      union
                      select a.pid from pg_stat_activity a join behind b on b.pid = any (pg_blocking_pids(a.pid))
                    )
                    select count(*) from behind join pg_stat_activity a using (pid) where a.usename = 'identity'
                    """, _observer);
                read.Parameters.Add(new() { Value = _owner.ProcessID });
                waiting = (long)(await read.ExecuteScalarAsync(Ct))!;
            }
        }

        public Task ReleaseAsync() => _transaction.CommitAsync(Ct);

        public async ValueTask DisposeAsync()
        {
            await _observer.DisposeAsync();
            await _transaction.DisposeAsync();
            await _owner.DisposeAsync();
        }
    }

    /// <summary><paramref name="requests"/> sent while <paramref name="hold"/> is held, let go once each waits on it.</summary>
    private static async Task<T[]> AtOnceAsync<T>(Database db, string hold, params Func<Task<T>>[] requests)
    {
        Task<T>[] sent;
        await using (var held = await Held.TakeAsync(db, hold))
        {
            sent = [.. requests.Select(r => Task.Run(r))];
            await held.WaitedOnByAsync(requests.Length);
            await held.ReleaseAsync();
        }
        return await Task.WhenAll(sent);
    }

    private const string ChallengeRows = "select 1 from identity.levee_sign_in_challenges for update";

    [Fact]
    public async Task Two_sends_at_once_from_a_visitor_with_one_challenge_left_this_hour_start_one()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, m => { Codes(m); m.CodesPerClientPerHour = 1; });

        var answers = await AtOnceAsync(db, "select pg_advisory_xact_lock(hashtextextended('levee_sign_in_challenges:first' || chr(10) || '203.0.113.40', 0))",
            () => FirstSendAsync(Client(app), Address()), () => FirstSendAsync(Client(app), Address()));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.TooManyRequests], answers.Select(a => a.Status).Order());
        Assert.Equal("slow_down", Error(answers.Single(a => a.Status == HttpStatusCode.TooManyRequests).Body));
    }

    [Fact]
    public async Task Two_right_codes_at_once_verify_one_challenge_once()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        var address = Address();
        var session = (await FirstSendAsync(Client(app), address)).Body.GetProperty("auth_session").GetString()!;
        var code = Outbox.Last(address);

        var answers = await AtOnceAsync(db, ChallengeRows, () => FirstVerifyAsync(Client(app), session, code), () => FirstVerifyAsync(Client(app), session, code));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(a => a.Status).Order());
        Assert.Equal("expired_code", Error(answers.Single(a => a.Status == HttpStatusCode.BadRequest).Body));
    }

    [Fact]
    public async Task One_verification_redeemed_twice_at_once_signs_in_once()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Codes);
        var (session, verification) = await FirstVerifiedAsync(Client(app), Address());

        var answers = await AtOnceAsync(db, ChallengeRows,
            () => FirstGrantAsync(Client(app), verification, session), () => FirstGrantAsync(Client(app), verification, session));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(a => a.Status).Order());
        Assert.Equal("invalid_grant", Error(answers.Single(a => a.Status == HttpStatusCode.BadRequest).Body));
    }

    [Fact]
    public async Task The_code_issued_last_for_an_address_is_its_one_live_code_whatever_the_clock_read_while_it_waited()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, Codes, services: s => s.AddSingleton<TimeProvider>(clock));
        var address = Address();

        // The later issue waits for its visitor's turn while an earlier visitor's issue for the same address goes ahead, the
        // clock moving on between: it's issued last, at the time the other was.
        Task<(HttpStatusCode Status, JsonElement Body)> late;
        (HttpStatusCode Status, JsonElement Body) early;
        await using (var held = await Held.TakeAsync(db, "select pg_advisory_xact_lock(hashtextextended('levee_sign_in_codes:client:203.0.113.50', 0))"))
        {
            late = Task.Run(() => ChallengeAsync(Client(app), ("client_id", "first"), ("client_secret", "first-secret"), ("login_hint", address),
                ("levee_address", "203.0.113.50")));
            await held.WaitedOnByAsync(1);
            clock.Advance(TimeSpan.FromSeconds(1));
            early = await FirstSendAsync(Client(app), address);
            await held.ReleaseAsync();
        }
        var lateSession = (await late).Body.GetProperty("auth_session").GetString()!;
        var codes = Outbox.Codes[address].ToArray();

        var (earlyCode, _) = await FirstVerifyAsync(Client(app), early.Body.GetProperty("auth_session").GetString()!, codes[0]);
        var (lateCode, _) = await FirstVerifyAsync(Client(app), lateSession, codes[1]);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.OK), (earlyCode, lateCode));
    }

    [Fact]
    public async Task Of_two_replicas_codes_for_an_address_the_last_issued_is_the_one_live_on_both_though_its_clock_runs_behind()
    {
        var db = await DatabaseAsync();
        var (ahead, behind) = (new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(1)), new FakeTimeProvider(DateTimeOffset.UtcNow));
        await using var first = await HostAsync(db, Codes, services: s => s.AddSingleton<TimeProvider>(ahead));
        await using var second = await HostAsync(db, Codes, services: s => s.AddSingleton<TimeProvider>(behind));
        var address = Address();

        var earlier = (await FirstSendAsync(Client(first), address)).Body.GetProperty("auth_session").GetString()!;
        var later = (await FirstSendAsync(Client(second), address)).Body.GetProperty("auth_session").GetString()!;
        var codes = Outbox.Codes[address].ToArray();
        var tries = new List<HttpStatusCode>();
        foreach (var host in new[] { first, second })
        {
            tries.Add((await FirstVerifyAsync(Client(host), earlier, codes[0])).Status);
        }
        // Verified on the other Host: the two open each other's codes, so the earlier one's refusal is its own.
        var (verified, _) = await FirstVerifyAsync(Client(first), later, codes[1]);

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest], tries);
        Assert.Equal(HttpStatusCode.OK, verified);
    }

    [Fact]
    public async Task A_send_that_waited_for_its_turn_past_the_hour_counts_the_hour_as_of_its_turn()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await HostAsync(db, m => { Codes(m); m.CodesPerClientPerHour = 1; }, services: s => s.AddSingleton<TimeProvider>(clock));
        var (first, _) = await FirstSendAsync(Client(app), Address());
        clock.Advance(TimeSpan.FromHours(1) - TimeSpan.FromSeconds(1));

        // The visitor's turn at the client taken while the hour since its first challenge runs out.
        Task<(HttpStatusCode Status, JsonElement Body)> waited;
        await using (var held = await Held.TakeAsync(db, "select pg_advisory_xact_lock(hashtextextended('levee_sign_in_challenges:first' || chr(10) || '203.0.113.40', 0))"))
        {
            waited = Task.Run(() => FirstSendAsync(Client(app), Address()));
            await held.WaitedOnByAsync(1);
            clock.Advance(TimeSpan.FromSeconds(2));
            await held.ReleaseAsync();
        }

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first, (await waited).Status));
    }

    [Fact]
    public async Task A_code_that_waited_for_its_turn_past_the_hour_counts_the_hour_as_of_its_turn()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        // No sweep, which would take the hour's code at the clock's next reading, whenever the count read.
        await using var app = await HostAsync(db, m => { Codes(m); m.CodesPerAddressPerHour = 1; }, services: s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            NoHostedSweep(s);
        });
        var address = Address();
        // The address's code for the hour, a second short of an hour old.
        await using (var owner = NpgsqlDataSource.Create(db.Owner))
        await using (var issued = owner.CreateCommand("""
            insert into identity.levee_sign_in_codes (id, address, purpose, key, hash, created_at, expires_at)
            values (gen_random_uuid(), $1, 'email:sign-in', '\x00', '\x00', $2, $2)
            """))
        {
            issued.Parameters.Add(new() { Value = address });
            issued.Parameters.Add(new() { Value = clock.GetUtcNow() - TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1) });
            await issued.ExecuteNonQueryAsync(Ct);
        }

        // The address's turn taken while that hour runs out.
        Task<(HttpStatusCode Status, JsonElement Body)> waited;
        await using (var held = await Held.TakeAsync(db, $"select pg_advisory_xact_lock(hashtextextended('levee_sign_in_codes:' || '{address}', 0))"))
        {
            waited = Task.Run(() => FirstSendAsync(Client(app), address));
            await held.WaitedOnByAsync(1);
            clock.Advance(TimeSpan.FromSeconds(2));
            await held.ReleaseAsync();
        }
        await waited;

        Assert.NotEqual("", Outbox.Last(address));
    }
}
