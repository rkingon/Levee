using System.Globalization;
using Levee.EntityFrameworkCore;
using Levee.Inbound;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Background work of a partition as it's ended, as the runtime role: a webhook delivery and a vendor's delivery in each state
/// ends unsent or unprocessed with its reason recorded; one claimed opens nothing after; one on the wire finishes and nothing
/// follows it; a replay is refused; and a delivery kept, loaded or handed after the ending is never processed.
/// </summary>
public sealed partial class PartitionEndingTests
{
    private const string Endpoint = "00000000-0000-0000-0000-0000000000a1";
    private const string Unsubscribed = "00000000-0000-0000-0000-0000000000a2";
    private const string Pending = "00000000-0000-0000-0000-0000000000d1";
    private const string Claimed = "00000000-0000-0000-0000-0000000000d2";
    private const string Sent = "00000000-0000-0000-0000-0000000000d3";
    private const string Elsewhere = "00000000-0000-0000-0000-0000000000d4";
    private const string Claim = "00000000-0000-0000-0000-0000000000c2";
    private const string AsStaffAdmin = $"select set_config('levee.platform', 'on', true), set_config('{StaffAdmin.Setting}', '{StaffAdmin.Mark}', true)";
    private const string Jobs = "public.oxbow_job";

    private static string Delivery(string id, string endpoint, string scope, string state = "pending", string? claim = null) => $"""
        insert into levee_webhook_delivery (id, endpoint, scope, message, event, body, recorded_at, state, claim, claimed_until, ended_at)
          values ('{id}', '{endpoint}', '{scope}', '{id}', 'ending.note', '{None}', now(), '{state}', {(claim is null ? "null" : "'" + claim + "'")},
            {(claim is null ? "null" : "now() + interval '5 minutes'")}, {(state == "pending" ? "null" : "now()")});
        """;

    private static async Task<object?> RuntimeScalarAsync(string app, string settings, string sql)
    {
        await using var runtime = await BeginAsync(app, settings);
        var value = await runtime.RunAsync(sql);
        await runtime.CommitAsync();
        return value;
    }

    [Fact]
    public async Task A_webhook_delivery_in_each_state_ends_unsent_opens_nothing_and_is_never_replayed()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            insert into levee_webhook_endpoint (id, scope, endpoint, secret_a, names, subscribed_by) values
              ('{Endpoint}', '{Acme}:test', 'https://example.test', '\x01', array['ending.note'], 'ada'),
              ('{Unsubscribed}', '{Globex}', 'https://example.test', '\x01', array['ending.note'], 'cy'),
              ('00000000-0000-0000-0000-0000000000a3', '{Globex}', 'https://example.test', '\x01', array['ending.note'], 'cy');
            update levee_webhook_endpoint set retired_at = now() where id = '{Unsubscribed}';
            {Delivery(Pending, Endpoint, $"{Acme}:test")}
            {Delivery(Claimed, Endpoint, $"{Acme}:test", claim: Claim)}
            {Delivery(Sent, Endpoint, $"{Acme}:test", state: "sent")}
            {Delivery(Elsewhere, "00000000-0000-0000-0000-0000000000a3", Globex)}
            {Delivery("00000000-0000-0000-0000-0000000000d5", Unsubscribed, Globex, state: "sent")}
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("d1:failed:scope.ended:false,d2:failed:scope.ended:false,d3:sent:ok:false,d4:pending::false", await ScalarAsync(db, """
            select string_agg(right(id::text, 2) || ':' || state || ':' || coalesce(last_outcome, case when state = 'sent' then 'ok' else '' end) || ':' || (claim is not null or replay_pending), ',' order by id)
              from levee_webhook_delivery where id::text like '%d1' or id::text like '%d2' or id::text like '%d3' or id::text like '%d4'
            """));
        // Claimed before the ending: its operation opens nothing, and its attempt is recorded nowhere.
        Assert.Equal(0L, await RuntimeScalarAsync(db.App, $"{AsSender}; select set_config('levee.scope', '{Acme}:test', true)",
            $"select count(*) from levee_webhook_open('{Claimed}', '{Claim}')"));
        Assert.Equal(false, await RuntimeScalarAsync(db.App, $"{AsSender}; select set_config('levee.platform', 'on', true)",
            $"select levee_webhook_attempted('{Claimed}', '{Claim}', 'ok', true, false, 5, interval '1 minute', 5)"));
        Assert.Equal(Elsewhere, (await RuntimeScalarAsync(db.App, $"{AsSender}; select set_config('levee.platform', 'on', true)",
            "select string_agg(o_id::text, ',') from levee_webhook_due(10, interval '5 minutes')"))?.ToString());
        var replayed = await Assert.ThrowsAsync<PostgresException>(() => RuntimeScalarAsync(db.App, AsStaffAdmin, $"select levee_webhook_admin_replay('{Acme}:test', '{Sent}')"));
        Assert.Equal(LeveeSchema.PartitionEndedState, replayed.SqlState);
        // An unsubscribed endpoint's in a live partition is answered as it was.
        Assert.Equal("retired", await RuntimeScalarAsync(db.App, AsStaffAdmin, $"select levee_webhook_admin_replay('{Globex}', '00000000-0000-0000-0000-0000000000d5')"));
    }

    /// <summary>
    /// A delivery on the wire as the ending begins, its operation's unit holding the partition: the ending waits for it; its
    /// attempt recorded before the ending ends it stays sent, and one recorded after finds nothing to record; a replay asked
    /// while it was on the wire starts nothing. Nothing of it is due after.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task A_webhook_delivery_on_the_wire_finishes_and_nothing_follows_it(bool recordedFirst, bool replayPending)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            insert into levee_webhook_endpoint (id, scope, endpoint, secret_a, names, subscribed_by) values ('{Endpoint}', '{Acme}', 'https://example.test', '\x01', array['ending.note'], 'ada');
            {Delivery(Pending, Endpoint, Acme)}
            """);
        using var host = Build(db);
        var claim = (await RuntimeScalarAsync(db.App, $"{AsSender}; select set_config('levee.platform', 'on', true)",
            "select o_claim from levee_webhook_due(1, interval '5 minutes')"))!.ToString();
        if (replayPending)
        {
            await OwnerAsync(db.Owner, $"update levee_webhook_delivery set replay_pending = true where id = '{Pending}'");
        }
        var attempted = $"select levee_webhook_attempted('{Pending}', '{claim}', 'ok', true, false, 5, interval '1 minute', 5)";
        await using var wire = await BeginAsync(db.App, $"{AsSender}; {AsScope(Acme, WebhookSender.Subject)}; select set_config('levee.platform', 'off', true)");
        Assert.Equal(1L, await wire.RunAsync($"select count(*) from levee_webhook_open('{Pending}', '{claim}')"));
        var closing = Task.Run(() => DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
        await PollingAsync(db);

        if (recordedFirst)
        {
            Assert.Equal(true, await RuntimeScalarAsync(db.App, $"{AsSender}; select set_config('levee.platform', 'on', true)", attempted));
        }
        await wire.CommitAsync();
        Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
        if (!recordedFirst)
        {
            Assert.Equal(false, await RuntimeScalarAsync(db.App, $"{AsSender}; select set_config('levee.platform', 'on', true)", attempted));
        }

        Assert.Equal(recordedFirst && !replayPending ? "sent:false" : "failed:false", await ScalarAsync(db,
            $"select state || ':' || replay_pending from levee_webhook_delivery where id = '{Pending}'"));
        Assert.Equal(0L, await RuntimeScalarAsync(db.App, $"{AsSender}; select set_config('levee.platform', 'on', true)",
            "select count(*) from levee_webhook_due(10, interval '5 minutes')"));
    }

    private async Task<string?> InboxAsync(string settings, string sql, params object?[] parameters)
    {
        await using var runtime = await BeginAsync(postgres.App, $"select set_config('levee.inbound', '{InboundSchema.OwnInbound}', true); {settings}");
        await using var command = new NpgsqlCommand(sql, runtime.Connection, runtime.Transaction);
        foreach (var p in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = p ?? DBNull.Value });
        }
        var value = (await command.ExecuteScalarAsync(Ct))?.ToString();
        await runtime.CommitAsync();
        return value;
    }

    private Task<string?> AcceptedAsync(Guid id, string? scope, string key, string subject = "connection/c1") => InboxAsync("select 1",
        "select public.levee_inbound_accept($1::regclass, $2, 'acme', $3, 'vendor', $4, 'c1', $5, $6, null, null, 'sealed', 'default', 5)::text",
        Jobs, id, $"ns{Guid.NewGuid():N}", key, subject, scope);

    private async Task<(long Job, DateTimeOffset Attempted)> StartedAsync(Guid receipt)
    {
        var job = long.Parse(await postgres.TextAsync("select job_id::text from levee_inbound where id = $1", receipt), CultureInfo.InvariantCulture);
        var attempted = DateTimeOffset.Parse(await postgres.TextAsync(
            "update oxbow_job set state = 'running', attempt = attempt + 1, attempted_at = clock_timestamp() where id = $1 returning to_char(attempted_at at time zone 'utc', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"')",
            job), CultureInfo.InvariantCulture);
        return (job, attempted);
    }

    private Task<string?> LoadedAsync(long job, DateTimeOffset attempted) =>
        InboxAsync("select 1", "select public.levee_inbound_load($1::regclass, $2, $3) ->> 'state'", Jobs, job, attempted);

    [Fact]
    public async Task A_vendor_delivery_in_each_state_ends_unprocessed_and_a_replay_or_a_later_one_is_never_processed()
    {
        var partition = $"inb{Guid.NewGuid():N}";
        Guid queued = Guid.CreateVersion7(), running = Guid.CreateVersion7(), platform = Guid.CreateVersion7(), failed = Guid.CreateVersion7(), later = Guid.CreateVersion7();
        await AcceptedAsync(queued, partition, "queued");
        await AcceptedAsync(running, $"{partition}:test", "running");
        await AcceptedAsync(platform, null, "platform", subject: "system");
        await AcceptedAsync(failed, partition, "failed");
        var (runningJob, runningAt) = await StartedAsync(running);
        Assert.Equal("pending", await LoadedAsync(runningJob, runningAt));
        var (platformJob, platformAt) = await StartedAsync(platform);
        var (failedJob, failedAt) = await StartedAsync(failed);
        await InboxAsync("select 1", "select public.levee_inbound_settle($1::regclass, $2, $3, 'failed', 'inbound.attempts_spent', null)::text", Jobs, failedJob, failedAt);

        Assert.Null(await EndBySqlAsync(postgres.App, partition));
        await AcceptedAsync(later, partition, "later");

        Assert.Equal($"queued:refused:scope.ended,running:refused:scope.ended,failed:failed:inbound.attempts_spent,later:pending:", await postgres.TextAsync($"""
            select string_agg(event_key || ':' || state || ':' || coalesce(code, ''), ',' order by received_at) from levee_inbound
              where bound_scope = '{partition}' or bound_scope like '{partition}:%'
            """));
        // Its job not yet run, or kept after the ending: loaded, it's settled, never processed.
        var (queuedJob, queuedAt) = await StartedAsync(queued);
        Assert.Equal("refused", await LoadedAsync(queuedJob, queuedAt));
        var (laterJob, laterAt) = await StartedAsync(later);
        Assert.Equal("refused", await LoadedAsync(laterJob, laterAt));
        // Running: its write refused as the partition's, its settle answered quietly; a superseded attempt is told so.
        Assert.Equal(LeveeSchema.PartitionEndedState, (await Assert.ThrowsAsync<PostgresException>(() => InboxAsync(
            $"select set_config('levee.inbound', '', true); select set_config('levee.scope', '{partition}:test', true), set_config('levee.subject', 'connection/c1', true)",
            "select public.levee_inbound_hold($1, $2::regclass, $3, $4)::text", running, Jobs, runningJob, runningAt))).SqlState);
        Assert.Equal(OxbowSql.Superseded, (await Assert.ThrowsAsync<PostgresException>(() => InboxAsync(
            $"select set_config('levee.inbound', '', true); select set_config('levee.scope', '{partition}:test', true), set_config('levee.subject', 'connection/c1', true)",
            "select public.levee_inbound_hold($1, $2::regclass, $3, $4)::text", running, Jobs, runningJob, runningAt.AddSeconds(-1)))).SqlState);
        await InboxAsync("select 1", "select public.levee_inbound_settle($1::regclass, $2, $3, 'processed', null, null)::text", Jobs, runningJob, runningAt);
        Assert.Equal(OxbowSql.Superseded, (await Assert.ThrowsAsync<PostgresException>(() => InboxAsync("select 1",
            "select public.levee_inbound_settle($1::regclass, $2, $3, 'processed', null, null)::text", Jobs, runningJob, runningAt.AddSeconds(-1)))).SqlState);
        // A platform's handed to the ended partition: recorded, and ended with it.
        Assert.Equal(partition, await InboxAsync("select 1", "select public.levee_inbound_hand($1, $2::regclass, $3, $4, $5)", platform, Jobs, platformJob, platformAt, partition));
        Assert.Equal($"refused:scope.ended:{partition}", await postgres.TextAsync("select state || ':' || code || ':' || handed_to from levee_inbound where id = $1", platform));
        // A replay, the platform's or staff's, is refused; another scope's sees nothing of it, and holds nothing.
        Assert.Equal(LeveeSchema.PartitionEndedState, (await Assert.ThrowsAsync<PostgresException>(() => InboxAsync("select set_config('levee.platform', 'on', true)",
            "select public.levee_inbound_replay($1, $2::regclass, '{}'::jsonb)", failed, Jobs))).SqlState);
        Assert.Equal(LeveeSchema.PartitionEndedState, (await Assert.ThrowsAsync<PostgresException>(() => InboxAsync(AsStaffAdmin,
            "select public.levee_inbound_admin_replay($1, 'acme', '{\"acme\": 86400}'::jsonb, $2::regclass, '{\"acme\": \"default\"}'::jsonb)", failed, Jobs))).SqlState);
        Assert.Equal("not_found", await InboxAsync("select set_config('levee.scope', 'elsewhere', true)",
            "select public.levee_inbound_replay($1, $2::regclass, '{}'::jsonb)", failed, Jobs));
        Assert.Equal("false", await InboxAsync("select set_config('levee.platform', 'on', true)",
            "select l ->> 'replayable' from public.levee_inbound_list('acme', now() - interval '1 hour', 1000) l where l ->> 'id' = $1", failed.ToString()));
        Assert.Equal("false:true", await InboxAsync("select 1",
            "select public.levee_inbound_binding_live($1, null)::text || ':' || public.levee_inbound_binding_live('live:test', null)::text", partition));
    }

    /// <summary>A delivery kept after the ending looked, and loaded while it's still under way: the load waits for it, then settles it.</summary>
    [Fact]
    public async Task A_vendor_delivery_kept_as_the_ending_finishes_is_loaded_after_it_and_settled()
    {
        var partition = $"inb{Guid.NewGuid():N}";
        var db = new Database(postgres.Owner, postgres.App);
        await using var ending = await BeginAsync(postgres.App, $"""
            select set_config('levee.scope', '{partition}', true), set_config('levee.subject', 'ada', true), set_config('levee.ends', 'on', true),
              levee_partition_fence('{partition}', 'exclusive')
            """);
        Assert.IsType<DBNull>(await ending.RunAsync("select o_refused from levee_partition_end()"));
        var kept = Guid.CreateVersion7();
        await AcceptedAsync(kept, partition, "kept");
        var (job, attempted) = await StartedAsync(kept);

        var loading = Task.Run(() => LoadedAsync(job, attempted), Ct);
        await WaitingAsync(db);
        await ending.RunAsync("select count(*) from levee_partition_end_finish()");
        await ending.CommitAsync();

        Assert.Equal("refused", await loading);
    }
}
