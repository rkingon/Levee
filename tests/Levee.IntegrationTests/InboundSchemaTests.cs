using Levee.EntityFrameworkCore;
using Levee.Inbound;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A vendor's deliveries as the app's own role reaches them, through Levee's functions alone: kept once with the one job that
/// processes them, held to that job's attempt and the binding they were accepted under, settled once, and swept.
/// </summary>
public sealed class InboundSchemaTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Jobs = "public.oxbow_job";

    private sealed record Settings(bool Own = true, bool Platform = false, string? Scope = null, string? Subject = null, string? Parent = null,
        string? System = null);

    private async Task<T> AsAppAsync<T>(Settings settings, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> run)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        foreach (var (name, value) in new[]
                 {
                     ("levee.inbound", settings.Own ? InboundSchema.OwnInbound : null),
                     ("levee.platform", settings.Platform ? "on" : null),
                     ("levee.scope", settings.Scope),
                     ("levee.subject", settings.Subject),
                     ("levee.parent", settings.Parent is null ? null : LeveeSchema.PinnedParent + settings.Parent),
                     ("levee.system", settings.System),
                 })
        {
            if (value is not null)
            {
                await using var set = new NpgsqlCommand("select set_config($1, $2, true)", connection, transaction) { Parameters = { new() { Value = name }, new() { Value = value } } };
                await set.ExecuteNonQueryAsync(Ct);
            }
        }
        var result = await run(connection, transaction);
        await transaction.CommitAsync(Ct);
        return result;
    }

    private static async Task<string?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, params object?[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var p in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = p ?? DBNull.Value });
        }
        return (await command.ExecuteScalarAsync(Ct))?.ToString();
    }

    private Task<string?> AcceptAsync(Guid id, string ns, string key, string? scope = "t1", string? parent = null, string subject = "connection/c1",
        int maxAttempts = 5, string? partition = null) =>
        AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_accept($1::regclass, $2, 'acme', $3, 'vendor', $4, 'c1', $5, $6, $7, $8, 'sealed', 'default', $9)::text",
            Jobs, id, ns, key, subject, scope, parent, partition, maxAttempts));

    private Task<string> OwnerAsync(string sql, params object[] parameters) => postgres.TextAsync(sql, parameters);

    private async Task<(long Job, DateTimeOffset Attempted)> RunningAsync(Guid receipt)
    {
        var job = long.Parse(await OwnerAsync("select job_id::text from levee_inbound where id = $1", receipt), System.Globalization.CultureInfo.InvariantCulture);
        var attempted = DateTimeOffset.Parse(await OwnerAsync(
            "update oxbow_job set state = 'running', attempt = attempt + 1, attempted_at = clock_timestamp() where id = $1 returning to_char(attempted_at at time zone 'utc', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"')",
            job), System.Globalization.CultureInfo.InvariantCulture);
        return (job, attempted);
    }

    private static async Task<PostgresException> RefusedAsync(Func<Task> run) => await Assert.ThrowsAsync<PostgresException>(run);

    [Fact]
    public async Task A_delivery_is_kept_once_with_one_job_and_a_repeat_is_its_duplicate()
    {
        var id = Guid.CreateVersion7();
        var ns = $"ns{Guid.NewGuid():N}";

        var first = await AcceptAsync(id, ns, "evt_1");
        var again = await AcceptAsync(Guid.CreateVersion7(), ns, "evt_1");

        Assert.Contains("\"duplicate\": false", first, StringComparison.Ordinal);
        Assert.Contains($"\"id\": \"{id}\"", again, StringComparison.Ordinal);
        Assert.Contains("\"duplicate\": true", again, StringComparison.Ordinal);
        Assert.Equal("1", await OwnerAsync("select count(*)::text from oxbow_job where kind = 'levee_inbound' and args ->> 'receipt' = $1", id.ToString()));
        // Oxbow keeps a few attempts past the delivery's own, for runs that crash before Levee decides.
        Assert.Equal($"{5 + InboundSchema.InboundAttemptMargin}", await OwnerAsync("select j.max_attempts::text from oxbow_job j join levee_inbound i on i.job_id = j.id where i.id = $1", id));
        Assert.Equal("true", await OwnerAsync("select (last_received_at > received_at)::text from levee_inbound where id = $1", id));
    }

    /// <summary>
    /// A vendor-named delivery rejected as unreadable is taken over by the next copy, which is processed afresh under a job of its
    /// own; a copy while that one is pending is its duplicate, and a body-hash delivery's rejection is never taken over.
    /// </summary>
    [Fact]
    public async Task A_later_copy_takes_a_rejected_deliverys_place_once_and_a_copy_after_it_is_its_duplicate()
    {
        var id = Guid.CreateVersion7();
        var ns = $"ns{Guid.NewGuid():N}";
        await AcceptAsync(id, ns, "evt_1");
        await OwnerAsync("update levee_inbound set state = 'rejected', code = 'inbound.unreadable', reason = 'r', attempts = 2, settled_at = clock_timestamp() where id = $1 returning ''", id);

        var reopened = await AcceptAsync(Guid.CreateVersion7(), ns, "evt_1", scope: "t2", subject: "connection/c2");
        var again = await AcceptAsync(Guid.CreateVersion7(), ns, "evt_1");

        Assert.Contains($"\"id\": \"{id}\"", reopened, StringComparison.Ordinal);
        Assert.Contains("\"reopened\": true", reopened, StringComparison.Ordinal);
        Assert.Contains("\"duplicate\": false", reopened, StringComparison.Ordinal);
        Assert.Contains("\"duplicate\": true", again, StringComparison.Ordinal);
        // Its place taken as the copy came: bound where the copy was, fresh attempts, one job more.
        Assert.Equal("pending|0|1|t2|connection/c2|-", await OwnerAsync(
            "select state || '|' || attempts || '|' || reopened || '|' || bound_scope || '|' || subject || '|' || coalesce(reason, '-') from levee_inbound where id = $1", id));
        Assert.Equal("2", await OwnerAsync("select count(*)::text from oxbow_job where kind = 'levee_inbound' and args ->> 'receipt' = $1", id.ToString()));

        var hashed = Guid.CreateVersion7();
        await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_accept($1::regclass, $2, 'acme', $3, 'body_hash', 'h1', 'c1', 's', 't1', null, null, 'sealed', 'default', 5)::text", Jobs, hashed, ns));
        await OwnerAsync("update levee_inbound set state = 'rejected' where id = $1 returning ''", hashed);
        var copy = await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_accept($1::regclass, $2, 'acme', $3, 'body_hash', 'h1', 'c1', 's', 't1', null, null, 'sealed', 'default', 5)::text", Jobs, Guid.CreateVersion7(), ns));
        Assert.Contains("\"duplicate\": true", copy, StringComparison.Ordinal);
    }

    /// <summary>Two copies at once: the first takes the rejected delivery's place, and the second, waiting on its row, finds it pending.</summary>
    [Fact]
    public async Task Two_copies_at_once_reopen_a_rejected_delivery_once()
    {
        var id = Guid.CreateVersion7();
        var ns = $"ns{Guid.NewGuid():N}";
        await AcceptAsync(id, ns, "evt_1");
        await OwnerAsync("update levee_inbound set state = 'rejected', settled_at = clock_timestamp() where id = $1 returning ''", id);
        const string Accept = "select public.levee_inbound_accept($1::regclass, $2, 'acme', $3, 'vendor', 'evt_1', 'c1', 'connection/c1', 't1', null, null, 'sealed', 'default', 5)::text";

        await using var first = new NpgsqlConnection(postgres.App);
        await first.OpenAsync(Ct);
        await using var holding = await first.BeginTransactionAsync(Ct);
        await ScalarAsync(first, holding, "select set_config('levee.inbound', $1, true)", InboundSchema.OwnInbound);
        var reopened = await ScalarAsync(first, holding, Accept, Jobs, Guid.CreateVersion7(), ns);
        var second = AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t, Accept, Jobs, Guid.CreateVersion7(), ns));
        await Task.Delay(300, Ct);
        Assert.False(second.IsCompleted);
        await holding.CommitAsync(Ct);
        var duplicate = await second;

        Assert.Contains("\"reopened\": true", reopened, StringComparison.Ordinal);
        Assert.Contains($"\"id\": \"{id}\"", duplicate, StringComparison.Ordinal);
        Assert.Contains("\"duplicate\": true", duplicate, StringComparison.Ordinal);
        Assert.Equal("1|2", await OwnerAsync(
            "select i.reopened || '|' || (select count(*) from oxbow_job j where j.kind = 'levee_inbound' and j.args ->> 'receipt' = i.id::text) from levee_inbound i where i.id = $1", id));
    }

    [Fact]
    public async Task The_apps_role_reaches_no_keep_of_a_delivery_but_through_an_accept()
    {
        var refused = await RefusedAsync(() => AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_keep($1::regclass, $2, 'acme', 'ns', 'vendor', 'k', 'c1', 's', 't1', null, null, 'p', 'default', 5, 'webhook', null)::text",
            Jobs, Guid.CreateVersion7())));

        Assert.Equal("42501", refused.SqlState);
    }

    [Fact]
    public async Task A_sockets_claim_is_taken_only_in_a_transaction_Levee_marked_its_own_as_the_platform()
    {
        const string take = "select public.levee_inbound_socket_take('acme', $1, 'c1', null, '1 minute', '1 hour')::text";

        var unmarked = await RefusedAsync(() => AsAppAsync(new Settings(Own: false, Platform: true), (c, t) => ScalarAsync(c, t, take, $"ns{Guid.NewGuid():N}")));
        var tenants = await RefusedAsync(() => AsAppAsync(new Settings(Scope: "t1", Subject: "connection/c1"), (c, t) => ScalarAsync(c, t, take, $"ns{Guid.NewGuid():N}")));
        var taken = await AsAppAsync(new Settings(Platform: true), (c, t) => ScalarAsync(c, t, take, $"ns{Guid.NewGuid():N}"));

        Assert.Equal(("42501", "42501"), (unmarked.SqlState, tenants.SqlState));
        Assert.Contains("\"claim\"", taken, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_apps_role_reaches_a_sockets_claims_through_their_functions_alone()
    {
        var read = await RefusedAsync(() => AsAppAsync(new Settings(Platform: true), (c, t) => ScalarAsync(c, t, "select count(*) from public.levee_inbound_socket")));
        var guard = await RefusedAsync(() => AsAppAsync(new Settings(Platform: true), (c, t) => ScalarAsync(c, t, "select public.levee_inbound_socket_guard()::text")));

        Assert.Equal(("42501", "42501"), (read.SqlState, guard.SqlState));
    }

    [Fact]
    public async Task A_sockets_envelope_is_named_by_the_vendors_id()
    {
        var ns = $"ns{Guid.NewGuid():N}";
        var claim = await AsAppAsync(new Settings(Platform: true), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_socket_take('acme', $1, 'c1', null, '1 minute', '1 hour') ->> 'claim'", ns));

        var unnamed = await RefusedAsync(() => AsAppAsync(new Settings(Platform: true), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_socket_accept($1::regclass, 'acme', $2, $3::uuid, null, null, $4, '', 'sealed', 'c1', 'connection/c1', 't1', null, null, 'default', 5)::text",
            Jobs, ns, claim, Guid.CreateVersion7())));

        Assert.Equal("22023", unnamed.SqlState);
    }

    [Fact]
    public async Task The_same_key_in_another_namespace_is_another_delivery()
    {
        var ns = $"ns{Guid.NewGuid():N}";
        await AcceptAsync(Guid.CreateVersion7(), ns, "evt_1");

        var reassigned = await AcceptAsync(Guid.CreateVersion7(), ns + "-2", "evt_1");

        Assert.Contains("\"duplicate\": false", reassigned, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_delivery_is_kept_only_in_a_transaction_Levee_marked_its_own()
    {
        var refused = await RefusedAsync(() => AsAppAsync(new Settings(Own: false), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_accept($1::regclass, $2, 'acme', 'ns', 'vendor', 'k', 'c1', 's', 't1', null, null, 'p', 'default', 5)::text",
            Jobs, Guid.CreateVersion7())));

        Assert.Equal("42501", refused.SqlState);
    }

    [Fact]
    public async Task The_apps_role_queues_no_delivery_job_of_its_own()
    {
        var refused = await RefusedAsync(() => AsAppAsync(new Settings(Scope: "t1", Subject: "connection/c1"), (c, t) => ScalarAsync(c, t,
            """
            insert into oxbow_job (kind, args, metadata) values ('levee_inbound', jsonb_build_object('receipt', gen_random_uuid()),
              jsonb_build_object('levee:by', jsonb_build_object('subject', 'connection/c1', 'system', false, 'scope', 't1', 'unscoped', false)))
            returning id
            """)));

        Assert.Equal("42501", refused.SqlState);
    }

    [Fact]
    public async Task An_attempt_is_counted_once_however_often_it_loads_and_a_superseded_one_loads_nothing()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1");
        var (job, attempted) = await RunningAsync(id);

        Task<string?> Load(DateTimeOffset at) => AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_load($1::regclass, $2, $3) ->> 'attempts'", Jobs, job, at));

        Assert.Equal("1", await Load(attempted));
        Assert.Equal("1", await Load(attempted));
        Assert.Equal(OxbowSql.Superseded, (await RefusedAsync(() => Load(attempted.AddSeconds(-1)))).SqlState);
        var (_, next) = await RunningAsync(id);
        Assert.Equal("2", await Load(next));
    }

    [Fact]
    public async Task A_write_is_held_to_its_jobs_attempt_and_the_binding_its_delivery_was_accepted_under()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", scope: "t1");
        var (job, attempted) = await RunningAsync(id);

        Task Hold(Settings settings, DateTimeOffset at) => AsAppAsync(settings with { Own = false }, (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_hold($1, $2::regclass, $3, $4)::text", id, Jobs, job, at));

        await Hold(new Settings(Scope: "t1", Subject: "connection/c1"), attempted);
        Assert.Equal("42501", (await RefusedAsync(() => Hold(new Settings(Scope: "t2", Subject: "connection/c1"), attempted))).SqlState);
        Assert.Equal("42501", (await RefusedAsync(() => Hold(new Settings(Scope: "t1", Subject: "connection/c2"), attempted))).SqlState);
        Assert.Equal(OxbowSql.Superseded, (await RefusedAsync(() => Hold(new Settings(Scope: "t1", Subject: "connection/c1"), attempted.AddSeconds(-1)))).SqlState);
    }

    [Fact]
    public async Task A_partitions_delivery_writes_in_any_scope_of_its_partition_and_no_other()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, partition: "t1");
        var (job, attempted) = await RunningAsync(id);

        Task Hold(Settings settings) => AsAppAsync(settings with { Own = false, Subject = "connection/c1" }, (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_hold($1, $2::regclass, $3, $4)::text", id, Jobs, job, attempted));

        await Hold(new Settings(Scope: "t1"));
        await Hold(new Settings(Scope: "t1:live"));
        await Hold(new Settings(Scope: "t1:test", Parent: "org1"));
        foreach (var elsewhere in new[] { new Settings(Scope: "t2:live"), new Settings(Scope: "t10"), new Settings(), new Settings(Parent: "org1"),
                     new Settings(Platform: true), new Settings(System: "on") })
        {
            Assert.Equal("42501", (await RefusedAsync(() => Hold(elsewhere))).SqlState);
        }
    }

    [Fact]
    public async Task A_partitions_delivery_is_seen_and_replayed_in_any_scope_of_its_partition_and_no_other()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, partition: "t1");
        var (job, attempted) = await RunningAsync(id);
        await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_settle($1::regclass, $2, $3, 'failed', 'inbound.attempts_spent', null)::text", Jobs, job, attempted));

        Task<string?> Seen(Settings settings) => AsAppAsync(settings with { Own = false }, (c, t) => ScalarAsync(c, t,
            "select count(*)::text from public.levee_inbound_list('acme', '-infinity'::timestamptz, 1000000) r where r ->> 'id' = $1", id.ToString()));
        Task<string?> Replay(Settings settings) => AsAppAsync(settings with { Own = false }, (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_replay($1, $2::regclass, '{}'::jsonb)", id, Jobs));

        Assert.Equal(("1", "1", "0", "0", "0"), (await Seen(new Settings(Scope: "t1")), await Seen(new Settings(Scope: "t1:test")), await Seen(new Settings(Scope: "t10")),
            await Seen(new Settings(Scope: "t2:test")), await Seen(new Settings())));
        Assert.Equal(("not_found", "not_found"), (await Replay(new Settings(Scope: "t2:live")), await Replay(new Settings())));
        Assert.Equal("replayed", await Replay(new Settings(Scope: "t1:test")));
    }

    [Fact]
    public async Task A_delivery_bound_to_a_partition_is_bound_to_nothing_else()
    {
        foreach (var (scope, parent) in new[] { ("t1", (string?)null), (null, "org1") })
        {
            var refused = await RefusedAsync(() => AcceptAsync(Guid.CreateVersion7(), $"ns{Guid.NewGuid():N}", "evt_1", scope: scope, parent: parent, partition: "t1"));

            Assert.Equal("23514", refused.SqlState);
        }
    }

    [Fact]
    public async Task A_parents_delivery_writes_in_any_partition_its_parent_pins_and_no_other()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, parent: "org1");
        var (job, attempted) = await RunningAsync(id);

        Task Hold(string scope, string parent) => AsAppAsync(new Settings(Own: false, Scope: scope, Subject: "connection/c1", Parent: parent), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_hold($1, $2::regclass, $3, $4)::text", id, Jobs, job, attempted));

        await Hold("p1", "org1");
        await Hold("p2", "org1");
        Assert.Equal("42501", (await RefusedAsync(() => Hold("p3", "org2"))).SqlState);
    }

    [Fact]
    public async Task What_a_step_decided_first_is_what_every_rerun_reads()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1");

        var first = await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t, "select public.levee_inbound_decide($1, 'route', 'p1')", id));
        var second = await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t, "select public.levee_inbound_decide($1, 'route', 'p2')", id));
        var read = await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t, "select public.levee_inbound_decision($1, 'route')", id));

        Assert.Equal(("p1", "p1", "p1"), (first, second, read));
    }

    [Fact]
    public async Task A_processed_delivery_drops_its_payload_and_decisions_and_settles_once()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1");
        await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t, "select public.levee_inbound_decide($1, 'route', 'p1')", id));
        var (job, attempted) = await RunningAsync(id);

        Task Settle(DateTimeOffset at) => AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_settle($1::regclass, $2, $3, 'processed', null, null)::text", Jobs, job, at));

        Assert.Equal(OxbowSql.Superseded, (await RefusedAsync(() => Settle(attempted.AddSeconds(-1)))).SqlState);
        await Settle(attempted);
        Assert.Equal(OxbowSql.Superseded, (await RefusedAsync(() => Settle(attempted))).SqlState);
        Assert.Equal("processed||0", await OwnerAsync(
            "select i.state || '|' || coalesce(i.payload, '') || '|' || (select count(*) from levee_inbound_decision d where d.receipt = i.id) from levee_inbound i where i.id = $1", id));
    }

    [Fact]
    public async Task A_stranded_delivery_is_given_a_job_again_until_its_attempts_are_spent()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", maxAttempts: 2);
        var (job, attempted) = await RunningAsync(id);
        await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t, "select public.levee_inbound_load($1::regclass, $2, $3)::text", Jobs, job, attempted));

        Task<string?> Requeue(bool platform = true) => AsAppAsync(new Settings(Platform: platform), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_requeue($1, $2::regclass, 'default')", id, Jobs));
        async Task<bool> Stranded() => (await AsAppAsync(new Settings(Platform: true), (c, t) => ScalarAsync(c, t,
            "select bool_or(s = $2) from public.levee_inbound_stranded($1::regclass, 'acme') s", Jobs, id))) == "True";

        Assert.False(await Stranded());
        Assert.Equal("live", await Requeue());
        await OwnerAsync("update oxbow_job set state = 'discarded', finalized_at = now() where id = $1 returning id", job);
        Assert.True(await Stranded());
        Assert.Equal("42501", (await RefusedAsync(() => Requeue(platform: false))).SqlState);

        Assert.Equal("requeued", await Requeue());
        var (next, again) = await RunningAsync(id);
        Assert.NotEqual(job, next);
        Assert.Equal($"{1 + InboundSchema.InboundAttemptMargin}", await OwnerAsync("select max_attempts::text from oxbow_job where id = $1", next));
        await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t, "select public.levee_inbound_load($1::regclass, $2, $3)::text", Jobs, next, again));
        await OwnerAsync("delete from oxbow_job where id = $1 returning id", next);

        Assert.Equal("failed", await Requeue());
        Assert.Equal("failed|inbound.attempts_spent", await OwnerAsync("select state || '|' || code from levee_inbound where id = $1", id));
    }

    [Fact]
    public async Task A_replay_from_another_scope_finds_nothing_and_holds_nothing_of_the_delivery()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", scope: "t1");
        var (job, attempted) = await RunningAsync(id);
        await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_settle($1::regclass, $2, $3, 'failed', 'inbound.attempts_spent', null)::text", Jobs, job, attempted));

        // Another scope's replay, its transaction left open: it must hold no lock on the delivery.
        await using var stranger = new NpgsqlConnection(postgres.App);
        await stranger.OpenAsync(Ct);
        await using var open = await stranger.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', 't2', true)", stranger, open))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }
        var foreign = await ScalarAsync(stranger, open, "select public.levee_inbound_replay($1, $2::regclass, '{}'::jsonb)", id, Jobs);
        var own = await AsAppAsync(new Settings(Own: false, Scope: "t1"), async (c, t) =>
        {
            await using var wait = new NpgsqlCommand("set local lock_timeout = '2s'", c, t);
            await wait.ExecuteNonQueryAsync(Ct);
            return await ScalarAsync(c, t, "select public.levee_inbound_replay($1, $2::regclass, '{}'::jsonb)", id, Jobs);
        });
        await open.RollbackAsync(Ct);

        Assert.Equal(("not_found", "replayed"), (foreign, own));
    }

    [Fact]
    public async Task A_settled_deliverys_payload_keys_and_row_are_swept_as_its_source_keeps_them()
    {
        var source = $"s{Guid.NewGuid():N}";
        var id = Guid.CreateVersion7();
        await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_accept($1::regclass, $2, $3, 'ns', 'vendor', 'k', 'c1', 'connection/c1', 't1', null, null, 'sealed', 'default', 5)::text",
            Jobs, id, source));
        var (job, attempted) = await RunningAsync(id);
        await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_settle($1::regclass, $2, $3, 'failed', 'inbound.attempts_spent', null)::text", Jobs, job, attempted));
        await postgres.ExecuteAsync($"""
            insert into levee_idempotency (scope, subject, operation, key, input_hash, result, expires_at)
              values ('t1', 'connection/c1', 'texts.receive', 'inbound' || chr(31) || '{id}' || chr(31) || 'abc', '\x00', 'null', 'infinity')
            """);

        Task Sweep(string retain, string replay, bool platform = true) => AsAppAsync(new Settings(Platform: platform), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_sweep($1, $2::interval, $3::interval)::text", source, retain, replay));
        Task<string> Kept() => OwnerAsync(
            "select coalesce(max(coalesce(i.payload, '-')), 'gone') || '|' || (select count(*) from levee_idempotency k where starts_with(k.key, 'inbound' || chr(31) || $1 || chr(31))) from levee_inbound i where i.id = $1::uuid",
            id.ToString());

        Assert.Equal("42501", (await RefusedAsync(() => Sweep("0", "0", platform: false))).SqlState);
        await Sweep("1 day", "1 day");
        Assert.Equal("sealed|1", await Kept());
        await Sweep("1 day", "0");
        Assert.Equal("-|0", await Kept());
        await Sweep("0", "0");
        Assert.Equal("gone|0", await Kept());
    }

    [Fact]
    public async Task A_platforms_delivery_writes_as_the_system_at_no_tenants_level_and_nowhere_else()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, subject: "cms");
        var (job, attempted) = await RunningAsync(id);

        Task Hold(Settings settings) => AsAppAsync(settings with { Own = false, Subject = "cms" }, (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_hold($1, $2::regclass, $3, $4)::text", id, Jobs, job, attempted));

        await Hold(new Settings(Platform: true, System: "on"));
        await Hold(new Settings(System: "on")); // unscoped: no tenant's scope, the platform's flag off
        Assert.Equal("42501", (await RefusedAsync(() => Hold(new Settings(Scope: "t1", System: "on")))).SqlState);
        Assert.Equal("42501", (await RefusedAsync(() => Hold(new Settings(Parent: "org1", System: "on")))).SqlState);
        Assert.Equal("42501", (await RefusedAsync(() => Hold(new Settings(Platform: true, System: "off")))).SqlState);
        Assert.Equal("42501", (await RefusedAsync(() => Hold(new Settings(Platform: true)))).SqlState);
    }

    [Fact]
    public async Task A_delivery_is_bound_to_a_scope_a_parent_or_the_platform_never_a_scope_and_a_parent()
    {
        var refused = await RefusedAsync(() => AcceptAsync(Guid.CreateVersion7(), $"ns{Guid.NewGuid():N}", "evt_1", scope: "t1", parent: "org1"));

        Assert.Equal("23514", refused.SqlState);
    }

    [Fact]
    public async Task A_platforms_delivery_is_seen_and_replayed_by_the_platform_alone()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, subject: "cms");
        var (job, attempted) = await RunningAsync(id);
        await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_settle($1::regclass, $2, $3, 'failed', 'inbound.attempts_spent', null)::text", Jobs, job, attempted));

        Task<string?> Seen(Settings settings) => AsAppAsync(settings with { Own = false }, (c, t) => ScalarAsync(c, t,
            "select count(*)::text from public.levee_inbound_list('acme', '-infinity'::timestamptz, 1000000) r where r ->> 'id' = $1", id.ToString()));
        Task<string?> Replay(Settings settings) => AsAppAsync(settings with { Own = false }, (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_replay($1, $2::regclass, '{}'::jsonb)", id, Jobs));

        Assert.Equal(("0", "0", "0"), (await Seen(new Settings(Scope: "t1")), await Seen(new Settings()), await Seen(new Settings(Parent: "org1"))));
        Assert.Equal("1", await Seen(new Settings(Platform: true)));
        Assert.Equal(("not_found", "not_found", "not_found"),
            (await Replay(new Settings(Scope: "t1")), await Replay(new Settings()), await Replay(new Settings(Parent: "org1"))));
        Assert.Equal("replayed", await Replay(new Settings(Platform: true)));
    }

    private Task<string?> HandAsync(Guid receipt, long job, DateTimeOffset attempted, string partition) =>
        AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t, "select public.levee_inbound_hand($1, $2::regclass, $3, $4, $5)", receipt, Jobs, job, attempted, partition));

    private Task<string?> HoldAsync(Guid receipt, long job, DateTimeOffset attempted, Settings settings) =>
        AsAppAsync(settings with { Own = false }, (c, t) => ScalarAsync(c, t, "select public.levee_inbound_hold($1, $2::regclass, $3, $4)::text", receipt, Jobs, job, attempted));

    [Fact]
    public async Task A_platforms_delivery_handed_to_a_partition_writes_in_any_scope_of_it_and_nowhere_else()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, subject: "cms");
        var (job, attempted) = await RunningAsync(id);
        Task Hold(Settings settings) => HoldAsync(id, job, attempted, settings with { Subject = "cms", System = "on" });

        Assert.Equal("42501", (await RefusedAsync(() => Hold(new Settings(Scope: "t1")))).SqlState);
        Assert.Equal("t1", await HandAsync(id, job, attempted, "t1"));
        Assert.Equal("t1", await HandAsync(id, job, attempted, "t2"));

        await Hold(new Settings(Scope: "t1"));
        await Hold(new Settings(Scope: "t1:live"));
        await Hold(new Settings(Scope: "t1:test", Parent: "org1"));
        foreach (var elsewhere in new[] { new Settings(Scope: "t2:live"), new Settings(Scope: "t10"), new Settings(), new Settings(Platform: true),
                     new Settings(Parent: "org1"), new Settings(Scope: "t1", Platform: true) })
        {
            Assert.Equal("42501", (await RefusedAsync(() => Hold(elsewhere))).SqlState);
        }
        Assert.Equal("42501", (await RefusedAsync(() => HoldAsync(id, job, attempted, new Settings(Scope: "t1", Subject: "cms", System: "off")))).SqlState);
    }

    [Fact]
    public async Task A_platforms_delivery_that_wrote_at_the_platforms_level_is_handed_nowhere()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, subject: "cms");
        var (job, attempted) = await RunningAsync(id);

        await HoldAsync(id, job, attempted, new Settings(Platform: true, Subject: "cms", System: "on"));

        Assert.Equal("", await HandAsync(id, job, attempted, "t1"));
        Assert.Equal("", await OwnerAsync("select coalesce(handed_to, '') from levee_inbound where id = $1", id));
    }

    [Fact]
    public async Task A_platform_write_in_flight_holds_back_a_handoff_until_it_commits_and_then_refuses_it()
    {
        var id = Guid.CreateVersion7();
        await AcceptAsync(id, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, subject: "cms");
        var (job, attempted) = await RunningAsync(id);
        var held = new TaskCompletionSource();
        var commit = new TaskCompletionSource();

        var writing = AsAppAsync(new Settings(Own: false, Platform: true, Subject: "cms", System: "on"), async (c, t) =>
        {
            await ScalarAsync(c, t, "select public.levee_inbound_hold($1, $2::regclass, $3, $4)::text", id, Jobs, job, attempted);
            // A write its handler sends, in a transaction of its own, isn't held back by its parent's.
            await HoldAsync(id, job, attempted, new Settings(Platform: true, Subject: "cms", System: "on"));
            held.SetResult();
            await commit.Task;
            return true;
        });
        await held.Task;
        var handing = HandAsync(id, job, attempted, "t1");
        await Task.Delay(500, Ct);
        Assert.False(handing.IsCompleted);
        commit.SetResult();
        await writing;

        Assert.Equal("", await handing);
    }

    [Fact]
    public async Task A_handoff_is_by_the_running_attempt_of_a_platforms_delivery_alone()
    {
        var scoped = Guid.CreateVersion7();
        await AcceptAsync(scoped, $"ns{Guid.NewGuid():N}", "evt_1", scope: "t1");
        var (scopedJob, scopedAt) = await RunningAsync(scoped);
        var platform = Guid.CreateVersion7();
        await AcceptAsync(platform, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, subject: "cms");
        var (job, attempted) = await RunningAsync(platform);

        Assert.Equal("42501", (await RefusedAsync(() => HandAsync(scoped, scopedJob, scopedAt, "t1"))).SqlState);
        Assert.Equal(OxbowSql.Superseded, (await RefusedAsync(() => HandAsync(platform, job, attempted.AddSeconds(-1), "t1"))).SqlState);
        Assert.Equal("22023", (await RefusedAsync(() => HandAsync(platform, job, attempted, "t1:live"))).SqlState);
        Assert.Equal("42501", (await RefusedAsync(() => AsAppAsync(new Settings(Own: false), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_hand($1, $2::regclass, $3, $4, 't1')", platform, Jobs, job, attempted)))).SqlState);
        Assert.Equal("-", await OwnerAsync("select coalesce(handed_to, '-') from levee_inbound where id = $1", platform));
        Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync("update levee_inbound set handed_to = 't1' where id = $1 returning ''", scoped))).SqlState);
    }

    [Fact]
    public async Task A_handed_delivery_keeps_its_partition_through_a_replay_and_a_later_copy()
    {
        var id = Guid.CreateVersion7();
        var ns = $"ns{Guid.NewGuid():N}";
        await AcceptAsync(id, ns, "evt_1", scope: null, subject: "cms");
        var (job, attempted) = await RunningAsync(id);
        Assert.Equal("t1", await HandAsync(id, job, attempted, "t1"));
        await AsAppAsync(new Settings(), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_settle($1::regclass, $2, $3, 'failed', 'inbound.attempts_spent', null)::text", Jobs, job, attempted));

        Assert.Equal("replayed", await AsAppAsync(new Settings(Own: false, Platform: true), (c, t) => ScalarAsync(c, t,
            "select public.levee_inbound_replay($1, $2::regclass, '{}'::jsonb)", id, Jobs)));
        Assert.Equal("t1", await OwnerAsync("select handed_to from levee_inbound where id = $1", id));
        await OwnerAsync("update levee_inbound set state = 'rejected', code = 'inbound.unreadable' where id = $1 returning ''", id);

        // Bound otherwise, a copy is its duplicate; bound to the platform as the same system, it takes the delivery's place.
        Assert.Contains("\"duplicate\": true", await AcceptAsync(Guid.CreateVersion7(), ns, "evt_1", scope: "t2", subject: "connection/c2"), StringComparison.Ordinal);
        Assert.Contains("\"reopened\": true", await AcceptAsync(Guid.CreateVersion7(), ns, "evt_1", scope: null, subject: "cms"), StringComparison.Ordinal);
        Assert.Equal("pending|t1", await OwnerAsync("select state || '|' || handed_to from levee_inbound where id = $1", id));
    }

    [Fact]
    public async Task A_platforms_delivery_kept_before_its_writes_were_marked_is_handed_nowhere()
    {
        // A replay resets a delivery's attempts, not what its steps committed: one that reads as never tried may have written.
        var before = Guid.CreateVersion7();
        await AcceptAsync(before, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, subject: "cms");

        await OwnerAsync($"drop table levee_inbound_platform_write; {PostgresFixture.Modules} select ''");
        var after = Guid.CreateVersion7();
        await AcceptAsync(after, $"ns{Guid.NewGuid():N}", "evt_1", scope: null, subject: "cms");
        var (job, attempted) = await RunningAsync(before);
        var (afterJob, afterAt) = await RunningAsync(after);

        Assert.Equal("", await HandAsync(before, job, attempted, "t1"));
        Assert.Equal("t1", await HandAsync(after, afterJob, afterAt, "t1"));
    }
}
