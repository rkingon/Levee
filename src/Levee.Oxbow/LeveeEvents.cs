using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;

namespace Levee.Oxbow;

/// <summary>How one drain reads the audit and its share of what's observed.</summary>
public sealed class LeveeEventOptions
{
    /// <summary>
    /// The drain role's connection string, verified TLS outside Development as every data source is; <see cref="DataSource"/>
    /// is the shape, from the app's settings. A role of its own, granted <c>LeveeSchema.DrainGrants(role)</c>, which reads every
    /// scope's audit, its cursor and its rejections; it revokes nothing, so the role is a fresh one. Never the app's runtime
    /// role, which reads one scope at a time.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// The drain role's data source, where it's built rather than given as a string (<c>LeveeDataSource.Create(configuration,
    /// environment, "drain")</c>, or with callbacks a connection string can't carry): made once per process, and disposed with
    /// it. Set this or <see cref="ConnectionString"/>, never both.
    /// </summary>
    public Func<IServiceProvider, NpgsqlDataSource>? DataSource { get; set; }

    /// <summary>The schema Levee's objects are in.</summary>
    public string Schema { get; set; } = "public";

    /// <summary>How many audit records one read takes.</summary>
    public int BatchSize { get; set; } = 500;

    /// <summary>How often the drain's job runs: at least a second, as Oxbow's periodic schedule allows.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long one run of the job delivers before it ends and leaves the rest to the next, inside Oxbow's job timeout.</summary>
    public TimeSpan RunFor { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The queue the drain's job is enqueued on: one some process works.</summary>
    public string? Queue { get; set; }

    /// <summary>
    /// How long observed events gather in each process before they're sent, unless a batch fills first: with
    /// <see cref="Interval"/> and <see cref="BatchSize"/>, the latency what's downstream of the drain sees.
    /// </summary>
    public TimeSpan ObservedFlush { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How many observed events wait for this drain in each process before the newest are dropped and counted.</summary>
    public int ObservedCapacity { get; set; } = 10_000;

    /// <summary>What this drain takes: everything, unless narrowed.</summary>
    public DrainFilter Filter { get; } = new();
}

/// <summary>A drain as registered: its name, where it starts, how it's made and what it takes.</summary>
internal sealed record DrainRegistration(string Name, EventsFrom From, Func<IServiceProvider, IEventDrain> Create, LeveeEventOptions Options)
{
}

/// <summary>One run of a drain's committed side: what Oxbow's leader enqueues on the drain's schedule.</summary>
[JobKind("levee_events")]
internal sealed record DrainEvents([property: UniqueKey] string Drain) : IJobArgs;

[Brief("A drain whose receiver acts on what it's sent (a workflow), or a second destination beside a warehouse",
    Shape = "Another AddLeveeEvents(name, EventsFrom.Now, ...) with a filter of its own (o.Filter.Committed().On<CreateInvoice>()): each drain has its own cursor, buffer and losses, starts where told, and takes what its filter selects.",
    Index = "`AddLeveeEvents(name, EventsFrom.Now, ...)` with `o.Filter.On<T>()`",
    Doc = "docs/events.md#Several drains")]
public static class LeveeEventsOxbowBuilderExtensions
{
    private static readonly IReadOnlyList<JobState> LiveStates =
        [JobState.Available, JobState.Pending, JobState.Running, JobState.Scheduled, JobState.Retryable];

    /// <summary>
    /// A product-event drain, <paramref name="drain"/> by name: its committed side an Oxbow periodic job that reads the audit
    /// past the drain's own cursor, one run at a time across every process, retried with Oxbow's backoff; its observed side a
    /// buffer of its own in each process. Drains are independent: each has its own cursor, buffer, filter and losses, so one
    /// that's slow or failing holds back no other. On Oxbow, since a loop of its own would run on every node at once.
    /// </summary>
    /// <param name="from">Where it starts the first time it runs: the audit's beginning (a warehouse's backfill), or now
    /// (a receiver that acts on what it's sent). Its cursor decides after that.</param>
    public static IOxbowBuilder AddLeveeEvents(this IOxbowBuilder oxbow, string drain, EventsFrom from, Func<IServiceProvider, IEventDrain> create,
        Action<LeveeEventOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(oxbow);
        ArgumentException.ThrowIfNullOrWhiteSpace(drain);
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new LeveeEventOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString) && options.DataSource is null)
        {
            throw new ArgumentException(EventChecks.NoConnection.Format(drain), nameof(configure));
        }
        if (!string.IsNullOrWhiteSpace(options.ConnectionString) && options.DataSource is not null)
        {
            throw new ArgumentException(EventChecks.TwoConnections.Format(drain), nameof(configure));
        }
        if (options.Interval < TimeSpan.FromSeconds(1))
        {
            throw new ArgumentException(EventChecks.IntervalUnderASecond.Format(drain, options.Interval), nameof(configure));
        }
        var registration = new DrainRegistration(drain, from, create, options);
        var services = oxbow.Services;
        if (services.Any(s => s.ServiceType == typeof(DrainRegistration) && s.ImplementationInstance is DrainRegistration { Name: var name } && name == drain))
        {
            throw new ArgumentException(EventChecks.NameTaken.Format(drain), nameof(drain));
        }
        if (!services.Any(s => s.ServiceType == typeof(DrainEventsWorker)))
        {
            oxbow.AddWorker<DrainEvents, DrainEventsWorker>();
            services.AddSingleton<DrainEventsWorker>();
            services.AddSingleton<Drains>();
            services.AddSingleton<DrainSources>();
            // Each drain that takes observed events has a buffer of its own; with none, nothing is observed for them at all.
            services.AddSingleton(sp => new ObservedEvents(
                [.. sp.GetServices<DrainRegistration>().Where(r => r.Options.Filter.TakesObserved).Select(r => new ObservedBuffer(r.Name, r.Options.ObservedCapacity, r.Options.Filter.Takes))],
                sp.GetRequiredService<LeveeOptions>().AppVersion));
        }
        services.AddSingleton(registration);
        HeldConnection.Add(services, new HeldConnection($"drain:{drain}", $"the drain {drain}'s data source",
            sp => sp.GetRequiredService<DrainSources>()[drain] is var source ? new HeldDatabase(source, source.ConnectionString) : null));
        services.AddSingleton<IHostedService>(sp => new ObservedDelivery(registration, sp.GetRequiredService<Drains>(), sp.GetRequiredService<ObservedEvents>(),
            sp.GetRequiredService<ILogger<ObservedDelivery>>()));
        // A process that works no queue holds no jobs role, so it schedules nothing: its observed events still go out on the
        // drain's own role, and the committed side is drained wherever a process works the queues.
        if (Works(services))
        {
            services.Configure<OxbowOptions>(o => o.AddPeriodicJob($"levee-events:{drain}", PeriodicSchedule.Every(options.Interval), () => new DrainEvents(drain),
                new InsertOptions { Queue = options.Queue, Unique = new UniqueOptions { ByArgs = true, ByState = LiveStates } }, true));
        }
        return oxbow;
    }

    /// <summary>Whether this process works Oxbow's queues, as <c>AddLeveeOxbow</c> was told; Oxbow on its own always does.</summary>
    private static bool Works(IServiceCollection services) =>
        services.LastOrDefault(s => s.ServiceType == typeof(LeveeOxbowRoles))?.ImplementationInstance is not LeveeOxbowRoles { Works: false };
}

/// <summary>Every drain, made once, with its own connection to the audit: what the job and the observed side share.</summary>
internal sealed class Drains(IServiceProvider services, OperationCatalog catalog, DrainSources sources)
{
    private readonly Lazy<IReadOnlyDictionary<string, Drain>> _drains = new(() =>
    {
        var registrations = services.GetServices<DrainRegistration>().ToList();
        var problems = registrations.SelectMany(r => r.Options.Filter.Problems(r.Name, catalog)).ToList();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }
        return registrations.ToDictionary(r => r.Name, r => new Drain(r, r.Create(services), sources[r.Name]), StringComparer.Ordinal);
    });

    public Drain this[string name] => _drains.Value.TryGetValue(name, out var drain)
        ? drain
        : throw new InvalidOperationException(EventChecks.NotRegisteredHere.Format(name));

    public OperationCatalog Catalog => catalog;

    private readonly Lazy<IReadOnlySet<string>> _declared = new(() =>
        catalog.All.Select(d => d.InputType.Assembly)
            .Concat(services.GetServices<DrainRegistration>().SelectMany(r => r.Options.Filter.Types).Select(t => t.Assembly))
            .Distinct()
            .SelectMany(a => a.GetCustomAttributes(typeof(LeveeEventAttribute), inherit: false).OfType<LeveeEventAttribute>())
            .Select(e => EventFacts.EventOf(e.Event))
            .ToHashSet(StringComparer.Ordinal));

    /// <summary>The names of the events the app declares, as the catalog lists them: what a declared event is known by.</summary>
    public IReadOnlySet<string> Declared => _declared.Value;
}

/// <summary>Each drain's data source, made once, as the drain first runs or the Host's start checks its TLS, and disposed with the process.</summary>
internal sealed class DrainSources(IServiceProvider services) : IAsyncDisposable
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<NpgsqlDataSource>> _sources = new(StringComparer.Ordinal);

    public NpgsqlDataSource this[string drain] => _sources.GetOrAdd(drain, name => new(() =>
    {
        var options = services.GetServices<DrainRegistration>().Single(r => r.Name == name).Options;
        return options.DataSource is { } made ? made(services) : NpgsqlDataSource.Create(options.ConnectionString!);
    })).Value;

    public async ValueTask DisposeAsync()
    {
        foreach (var source in _sources.Values.Where(s => s.IsValueCreated))
        {
            await source.Value.DisposeAsync();
        }
    }
}

internal sealed record Drain(DrainRegistration Registration, IEventDrain Sink, NpgsqlDataSource Source)
{
    public string Name => Registration.Name;

    public LeveeEventOptions Options => Registration.Options;
}

/// <summary>
/// The SQL a drain runs as its own role: its place in the audit, the records past it, and what it rejected for good. The
/// audit is read in the order its records' transactions took their ids, and only below the oldest transaction still running
/// (its snapshot's xmin): a transaction that took a lower id commits after a higher one, and is then read late, never skipped.
/// </summary>
internal static class DrainSql
{
    /// <summary>
    /// The drain's cursor the first time. From the beginning: the audit's first record, those from before records carried
    /// their transaction first. From now: just below the oldest
    /// transaction running, with the snapshot taken then, so a record that had committed (its transaction visible in it) is
    /// skipped, and one still running then is read once it commits.
    /// </summary>
    public static async Task StartAsync(NpgsqlConnection connection, string schema, string drain, EventsFrom from, CancellationToken ct)
    {
        await using var start = new NpgsqlCommand(from == EventsFrom.Beginning
            ? $"insert into {schema}.levee_event_cursor (drain, phase) values ($1, 'before') on conflict do nothing"
            : $"""
                insert into {schema}.levee_event_cursor (drain, txid, id, since)
                  select $1, ((pg_snapshot_xmin(s)::text::numeric - 1)::text)::xid8, 'ffffffff-ffff-ffff-ffff-ffffffffffff', s
                  from pg_current_snapshot() s
                  on conflict do nothing
                """, connection);
        start.Parameters.AddWithValue(drain);
        await start.ExecuteNonQueryAsync(ct);
    }

    private static string Key(string drain) => $"hashtextextended('levee_event_cursor:' || {Literal(drain)}, 0)";

    private static string Literal(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>
    /// Whether this run holds the drain, for as long as its connection does: one run at a time, whatever Oxbow's uniqueness
    /// lets through (a rescue, a manual run), across the transactions a run commits in.
    /// </summary>
    public static async Task<bool> HoldAsync(NpgsqlConnection connection, string drain, CancellationToken ct)
    {
        await using var hold = new NpgsqlCommand($"select pg_try_advisory_lock({Key(drain)})", connection);
        return (bool)(await hold.ExecuteScalarAsync(ct))!;
    }

    public static async Task ReleaseAsync(NpgsqlConnection connection, string drain)
    {
        await using var release = new NpgsqlCommand($"select pg_advisory_unlock({Key(drain)})", connection);
        await release.ExecuteScalarAsync(CancellationToken.None);
    }

    public static async Task<Cursor?> CursorAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string drain, CancellationToken ct)
    {
        await using var read = new NpgsqlCommand($"""
            select txid::text, id, since::text, pending_txid::text, pending_id, phase = 'before', before_at, pending_at
            from {schema}.levee_event_cursor where drain = $1
            """, connection, transaction);
        read.Parameters.AddWithValue(drain);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new Cursor(reader.GetString(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : (reader.GetString(3), reader.GetGuid(4)), reader.GetBoolean(5), reader.GetFieldValue<DateTimeOffset>(6),
                reader.IsDBNull(7) ? null : (reader.GetFieldValue<DateTimeOffset>(7), reader.GetGuid(4)))
            : null;
    }

    /// <summary>
    /// The records past the cursor: the batch in flight, exactly, when one is (whatever the batch size is now), or a new batch
    /// below the oldest running transaction. Neither includes what had committed before a drain from now started.
    /// </summary>
    public static async Task<List<AuditRow>> BatchAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, Cursor cursor, int size,
        CancellationToken ct)
    {
        if (cursor.Before)
        {
            return await BeforeAsync(connection, transaction, schema, cursor, size, ct);
        }
        await using var read = new NpgsqlCommand($"""
            {await ColumnsAsync(connection, transaction, schema, ct)}
            where (a.txid, a.id) > ($1::xid8, $2)
              and ($3::text is null or not pg_visible_in_snapshot(a.txid, $3::text::pg_snapshot))
              and ({(cursor.Pending is null ? "a.txid < pg_snapshot_xmin(pg_current_snapshot())" : "(a.txid, a.id) <= ($4::xid8, $5)")})
            order by a.txid, a.id
            {(cursor.Pending is null ? "limit $4" : "")}
            """, connection, transaction);
        read.Parameters.AddWithValue(cursor.Txid);
        read.Parameters.AddWithValue(cursor.Id);
        read.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)cursor.Since ?? DBNull.Value });
        if (cursor.Pending is var (pendingTxid, pendingId))
        {
            read.Parameters.AddWithValue(pendingTxid);
            read.Parameters.AddWithValue(pendingId);
        }
        else
        {
            read.Parameters.AddWithValue(size);
        }
        return await RowsAsync(read, ct);
    }

    // Where the audit has its ui column (0.0.1-alpha.6), by connection and schema: once it has, it keeps it.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> WithUi = new(StringComparer.Ordinal);

    /// <summary>
    /// What a batch reads of each record. An installation whose owner hasn't upgraded it yet has no <c>ui</c> column: it's
    /// drained as before, every <c>ui</c> null, rather than not at all.
    /// </summary>
    private static async Task<string> ColumnsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, CancellationToken ct)
    {
        var installation = $"{connection.ConnectionString}|{schema}";
        if (!WithUi.ContainsKey(installation))
        {
            await using var has = new NpgsqlCommand($"""
                select exists (select 1 from pg_catalog.pg_attribute
                  where attrelid = to_regclass('{schema}.levee_audit') and attname = 'ui' and not attisdropped)
                """, connection, transaction);
            if (!(bool)(await has.ExecuteScalarAsync(ct))!)
            {
                return Columns(schema, "null");
            }
            WithUi.TryAdd(installation, true);
        }
        return Columns(schema, "a.ui::text");
    }

    private static string Columns(string schema, string ui) => $"""
        select a.id, a.txid::text, a.at, a.scope, a.subject, a.operation, a.input::text, a.result::text, a.subject_kind, a.entry, a.credential,
          a.trace_id, a.app_version, a.events::text,
          (select jsonb_agg(jsonb_build_object('schema', g.root_schema, 'table', g.root_table, 'id', g.root_id,
             'version_from', g.version_from, 'version_to', g.version_to) order by g.root_schema, g.root_table, g.root_id)
           from {schema}.levee_audit_aggregate g where g.audit_id = a.id)::text,
          a.http::text, {ui}
        from {schema}.levee_audit a
        """;

    /// <summary>
    /// The records from before the audit kept each one's transaction, by time and id: every one committed before the upgrade
    /// that began keeping it, so none is still to come, and none is held back. The batch in flight, exactly, when one is.
    /// </summary>
    private static async Task<List<AuditRow>> BeforeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, Cursor cursor, int size,
        CancellationToken ct)
    {
        await using var read = new NpgsqlCommand($"""
            {await ColumnsAsync(connection, transaction, schema, ct)}
            where a.txid is null and (a.at, a.id) > ($1, $2)
              {(cursor.PendingBefore is null ? "" : "and (a.at, a.id) <= ($3, $4)")}
            order by a.at, a.id
            {(cursor.PendingBefore is null ? "limit $3" : "")}
            """, connection, transaction);
        read.Parameters.AddWithValue(cursor.BeforeAt);
        read.Parameters.AddWithValue(cursor.Id);
        if (cursor.PendingBefore is var (at, id))
        {
            read.Parameters.AddWithValue(at);
            read.Parameters.AddWithValue(id);
        }
        else
        {
            read.Parameters.AddWithValue(size);
        }
        return await RowsAsync(read, ct);
    }

    private static async Task<List<AuditRow>> RowsAsync(NpgsqlCommand read, CancellationToken ct)
    {
        var rows = new List<AuditRow>();
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            rows.Add(new AuditRow(reader.GetGuid(0), Text(1), reader.GetFieldValue<DateTimeOffset>(2), Text(3), reader.GetString(4), reader.GetString(5),
                reader.GetString(6), Text(7), Text(8), Text(9), Text(10), Text(11), Text(12), Text(13), Text(14), Text(15), Text(16)));
        }
        return rows;
    }

    /// <summary>The records from before are all read: from here, the cursor reads by transaction, from the first.</summary>
    public static async Task ToTransactionsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string drain, CancellationToken ct)
    {
        await using var next = new NpgsqlCommand($"""
            update {schema}.levee_event_cursor set phase = 'txid', txid = '0', id = '00000000-0000-0000-0000-000000000000' where drain = $1
            """, connection, transaction);
        next.Parameters.AddWithValue(drain);
        await next.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The batch about to be delivered, kept before it is: a retry after a lost answer delivers that range again, exactly.</summary>
    public static async Task PendAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string drain, AuditRow last, CancellationToken ct)
    {
        await using var pend = new NpgsqlCommand(last.Txid is null
            ? $"update {schema}.levee_event_cursor set pending_at = $2, pending_id = $3 where drain = $1"
            : $"update {schema}.levee_event_cursor set pending_txid = $2::xid8, pending_id = $3 where drain = $1", connection, transaction);
        pend.Parameters.AddWithValue(drain);
        pend.Parameters.AddWithValue(last.Txid is null ? last.At : last.Txid);
        pend.Parameters.AddWithValue(last.Id);
        await pend.ExecuteNonQueryAsync(ct);
    }

    public static async Task AdvanceAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string drain, AuditRow last, CancellationToken ct)
    {
        await using var advance = new NpgsqlCommand(last.Txid is null
            ? $"""
                update {schema}.levee_event_cursor set before_at = $2, id = $3, pending_at = null, pending_id = null where drain = $1
                """
            : $"""
                update {schema}.levee_event_cursor set txid = $2::xid8, id = $3, pending_txid = null, pending_id = null where drain = $1
                """, connection, transaction);
        advance.Parameters.AddWithValue(drain);
        advance.Parameters.AddWithValue(last.Txid is null ? last.At : last.Txid);
        advance.Parameters.AddWithValue(last.Id);
        await advance.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Of <paramref name="ids"/>, those the drain rejected for good already: a range delivered again doesn't send them again.</summary>
    public static async Task<HashSet<string>> RejectedAsync(NpgsqlConnection connection, string schema, string drain, IEnumerable<string> ids, CancellationToken ct)
    {
        await using var read = new NpgsqlCommand($"select event_id from {schema}.levee_event_rejected where drain = $1 and event_id = any($2)", connection);
        read.Parameters.AddWithValue(drain);
        read.Parameters.AddWithValue(ids.ToArray());
        var rejected = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rejected.Add(reader.GetString(0));
        }
        return rejected;
    }

    /// <summary>Events the drain rejected for good, or that it can't tell apart, kept where they can be read and sent again by hand: each as it was built.</summary>
    public static async Task RejectAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string schema, string drain, IEnumerable<ProductEvent> rejected,
        string reason, CancellationToken ct)
    {
        foreach (var each in rejected)
        {
            await using var keep = new NpgsqlCommand($"""
                insert into {schema}.levee_event_rejected (drain, event_id, source, reason, event) values ($1, $2, $3, $4, $5::jsonb)
                  on conflict (drain, event_id) do nothing
                """, connection, transaction);
            keep.Parameters.AddWithValue(drain);
            keep.Parameters.AddWithValue(each.EventId);
            keep.Parameters.AddWithValue(each.Source);
            keep.Parameters.AddWithValue(reason);
            keep.Parameters.AddWithValue(JsonSerializer.Serialize(each, JsonLinesEventDrain.Options));
            await keep.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>
    /// Whether the drain can replay what the owner asked: null where the installation has no replay yet (its owner hasn't
    /// upgraded it), false where its role isn't granted it. Asked every run, since a grant can be revoked while it runs.
    /// </summary>
    public static async Task<bool?> ReplayableAsync(NpgsqlConnection connection, string schema, CancellationToken ct)
    {
        await using var read = new NpgsqlCommand($"""
            select t is not null, coalesce(has_function_privilege(t, 'execute') and has_function_privilege(s, 'execute'), false)
            from (select to_regprocedure('{schema}.levee_event_replay_take(text, text, integer)') t,
                         to_regprocedure('{schema}.levee_event_replay_settle(text, text[], text)') s) f
            """, connection);
        await using var reader = await read.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return reader.GetBoolean(0) ? reader.GetBoolean(1) : null;
    }

    /// <summary>Whether a batch read past the cursor is in flight: a replay waits until it's delivered, so it never settles what that retry still skips.</summary>
    public static async Task<bool> InFlightAsync(NpgsqlConnection connection, string schema, string drain, CancellationToken ct)
    {
        await using var read = new NpgsqlCommand($"""
            select exists (select 1 from {schema}.levee_event_cursor where drain = $1 and (pending_txid is not null or pending_at is not null))
            """, connection);
        read.Parameters.AddWithValue(drain);
        return (bool)(await read.ExecuteScalarAsync(ct))!;
    }

    /// <summary>The replay's batch for the source: the one pending, exactly, or the next asked, marked pending (fresh).</summary>
    public static async Task<List<(string Event, bool Fresh)>> TakeReplayAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema,
        string drain, string source, int size, CancellationToken ct)
    {
        await using var take = new NpgsqlCommand($"select event::text, fresh from {schema}.levee_event_replay_take($1, $2, $3)", connection, transaction);
        take.Parameters.AddWithValue(drain);
        take.Parameters.AddWithValue(source);
        take.Parameters.AddWithValue(size);
        var taken = new List<(string, bool)>();
        await using var reader = await take.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            taken.Add((reader.GetString(0), reader.GetBoolean(1)));
        }
        return taken;
    }

    /// <summary>What was asked, settled: delivered or no longer the drain's (no reason), or rejected again (its reason).</summary>
    public static async Task SettleReplayAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string schema, string drain,
        IEnumerable<ProductEvent> events, string? reason, CancellationToken ct)
    {
        await using var settle = new NpgsqlCommand($"select {schema}.levee_event_replay_settle($1, $2, $3)", connection, transaction);
        settle.Parameters.AddWithValue(drain);
        settle.Parameters.AddWithValue(events.Select(e => e.EventId).ToArray());
        settle.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)reason ?? DBNull.Value });
        await settle.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// How far behind the drain is: the age of the next record past its cursor (zero when there's none), and whether it's held
    /// back by a transaction still running rather than waiting to be read. Sampled before each delivery, so a drain whose
    /// receiver fails shows the backlog it's failing on.
    /// </summary>
    public static async Task<(double Seconds, bool Held)> LagAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, Cursor cursor,
        CancellationToken ct)
    {
        if (cursor.Before)
        {
            await using var before = new NpgsqlCommand($"""
                select extract(epoch from clock_timestamp() - a.at)::float8 from {schema}.levee_audit a
                where a.txid is null and (a.at, a.id) > ($1, $2) order by a.at, a.id limit 1
                """, connection, transaction);
            before.Parameters.AddWithValue(cursor.BeforeAt);
            before.Parameters.AddWithValue(cursor.Id);
            return await before.ExecuteScalarAsync(ct) is double age ? (Math.Max(0, age), false) : (0, false);
        }
        await using var read = new NpgsqlCommand($"""
            select extract(epoch from clock_timestamp() - a.at)::float8, a.txid >= pg_snapshot_xmin(pg_current_snapshot())
            from {schema}.levee_audit a
            where (a.txid, a.id) > ($1::xid8, $2) and ($3::text is null or not pg_visible_in_snapshot(a.txid, $3::text::pg_snapshot))
            order by a.txid, a.id limit 1
            """, connection, transaction);
        read.Parameters.AddWithValue(cursor.Txid);
        read.Parameters.AddWithValue(cursor.Id);
        read.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)cursor.Since ?? DBNull.Value });
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (Math.Max(0, reader.GetDouble(0)), reader.GetBoolean(1)) : (0, false);
    }
}

/// <summary>
/// A drain's place in the audit: the last record it delivered (by its transaction, or by its time for one from before
/// transactions were kept), the snapshot it started from (a drain from now), and the last record of the batch in flight, if
/// one is.
/// </summary>
/// <param name="Before">Whether it's still reading the records from before the audit kept each one's transaction, by time.</param>
internal sealed record Cursor(string Txid, Guid Id, string? Since, (string Txid, Guid Id)? Pending, bool Before, DateTimeOffset BeforeAt,
    (DateTimeOffset At, Guid Id)? PendingBefore)
{
    /// <summary>Whether a batch is in flight in the phase it's reading.</summary>
    public bool InFlight => Before ? PendingBefore is not null : Pending is not null;
}

internal sealed record AuditRow(Guid Id, string? Txid, DateTimeOffset At, string? Scope, string Subject, string Operation, string Input, string? Result,
    string? SubjectKind, string? Entry, string? Credential, string? TraceId, string? AppVersion, string? Events, string? Aggregates, string? Http,
    string? Ui)
{
    /// <summary>
    /// The record's events: the operation's, unless it declares it's none, then each it tracked, in order. A record from before
    /// this release has no stamps, and an operation no longer in the catalog keeps the name it was written under. A declared
    /// event is known by its declared name alone.
    /// </summary>
    public IEnumerable<ProductEvent> ProductEvents(OperationCatalog catalog)
    {
        var descriptor = catalog.Find(Operation);
        var call = new ProductEvent
        {
            EventId = Id.ToString(),
            Source = EventFacts.Committed,
            Kind = "operation",
            Event = descriptor is null ? Operation : EventFacts.EventOf(descriptor) ?? Operation,
            At = At,
            Operation = Operation,
            Scope = Scope,
            Subject = Subject,
            SubjectKind = SubjectKind,
            Credential = Credential,
            Entry = Entry,
            Outcome = "ok",
            Input = EventFacts.Json(Input),
            Result = EventFacts.Json(Result),
            Aggregates = Aggregates is null ? [] : JsonSerializer.Deserialize<List<ProductEventAggregate>>(Aggregates, JsonLinesEventDrain.Options) ?? [],
            TraceId = TraceId,
            AppVersion = AppVersion,
            Http = Http is null ? null : JsonSerializer.Deserialize<HttpArrival>(Http, JsonLinesEventDrain.Options)?.Answered(null),
            Ui = UiFacts.Read(Ui),
            Declared = descriptor?.InputType,
        };
        if (descriptor is null || EventFacts.EventOf(descriptor) is not null)
        {
            yield return call;
        }
        if (Events is null)
        {
            yield break;
        }
        using var tracked = JsonDocument.Parse(Events);
        var n = 0;
        foreach (var each in tracked.RootElement.EnumerateArray())
        {
            n++;
            yield return call with
            {
                EventId = $"{Id}:{n}",
                Kind = "custom",
                Event = each.GetProperty("event").GetString()!,
                Input = null,
                Result = null,
                Aggregates = [],
                Properties = each.GetProperty("properties").Clone(),
                Declared = null,
            };
        }
    }
}

/// <summary>
/// One run of a drain's committed side, as Oxbow's job: batches past its cursor, each kept on the cursor as in flight before
/// it's delivered, and the cursor advanced past it once it was, until it's caught up or its time is up. A delivery that fails
/// is thrown: the batch stays in flight, Oxbow retries with its backoff, and the retry delivers that range again, exactly, so
/// nothing is skipped and an object written per batch is overwritten with the same events. A drain that rejects events for
/// good (<see cref="ProductEventsRejectedException"/>) has them recorded and counted, and the rest of the batch goes on.
/// </summary>
internal sealed partial class DrainEventsWorker(Drains drains, TimeProvider time, ILogger<DrainEventsWorker> log) : IWorker<DrainEvents>
{
    public Task WorkAsync(Job<DrainEvents> job, CancellationToken ct) => RunAsync(job.Args.Drain, ct);

    /// <summary>One run: how many events it delivered, or null when another run holds the drain.</summary>
    internal async Task<int?> RunAsync(string name, CancellationToken ct)
    {
        var drain = drains[name];
        var schema = drain.Options.Schema;
        var started = time.GetTimestamp();
        var delivered = 0;
        await using var connection = await drain.Source.OpenConnectionAsync(ct);
        await DrainSql.StartAsync(connection, schema, name, drain.Registration.From, ct);
        if (!await DrainSql.HoldAsync(connection, name, ct))
        {
            return null;
        }
        var lag = Telemetry.Lag(name, log);
        var replayed = false;
        try
        {
            while (true)
            {
                if (!replayed && !await DrainSql.InFlightAsync(connection, schema, name, ct))
                {
                    replayed = true;
                    // A replay that fails waits, pending, for the next run: it never holds back what's past the cursor.
                    try
                    {
                        delivered += await ReplayAsync(drain, connection, started, ct);
                    }
                    catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        LogReplayFailed(log, e, name);
                    }
                }
                Cursor cursor;
                List<AuditRow> rows;
                await using (var reading = await connection.BeginTransactionAsync(ct))
                {
                    cursor = await DrainSql.CursorAsync(connection, reading, schema, name, ct)
                        ?? throw new InvalidOperationException(EventChecks.NoCursor.Format(name));
                    (lag.Seconds, lag.Held) = await DrainSql.LagAsync(connection, reading, schema, cursor, ct);
                    rows = await DrainSql.BatchAsync(connection, reading, schema, cursor, drain.Options.BatchSize, ct);
                    if (rows.Count > 0 && !cursor.InFlight)
                    {
                        await DrainSql.PendAsync(connection, reading, schema, name, rows[^1], ct);
                    }
                    else if (rows.Count == 0 && cursor.Before)
                    {
                        await DrainSql.ToTransactionsAsync(connection, reading, schema, name, ct);
                    }
                    await reading.CommitAsync(ct);
                }
                if (rows.Count == 0)
                {
                    if (cursor.Before)
                    {
                        continue;
                    }
                    return delivered;
                }
                delivered += await DeliverAsync(drain, connection, rows, ct);
                await using (var advancing = await connection.BeginTransactionAsync(ct))
                {
                    await DrainSql.AdvanceAsync(connection, advancing, schema, name, rows[^1], ct);
                    (lag.Seconds, lag.Held) = await DrainSql.LagAsync(connection, advancing, schema,
                        rows[^1].Txid is { } txid ? cursor with { Txid = txid, Id = rows[^1].Id } : cursor with { BeforeAt = rows[^1].At, Id = rows[^1].Id }, ct);
                    await advancing.CommitAsync(ct);
                }
                if ((!cursor.InFlight && !cursor.Before && rows.Count < drain.Options.BatchSize) || time.GetElapsedTime(started) >= drain.Options.RunFor)
                {
                    return delivered;
                }
            }
        }
        finally
        {
            await DrainSql.ReleaseAsync(connection, name);
        }
    }

    /// <summary>
    /// The batch's events the drain takes, less what it rejected for good before: those it can't tell apart (a type-filtered
    /// drain's record of an operation no longer in the catalog, or of an event the app no longer declares) are recorded and
    /// counted as it would reject them, never left out unseen; what it rejects now is recorded and counted too.
    /// </summary>
    private async Task<int> DeliverAsync(Drain drain, NpgsqlConnection connection, List<AuditRow> rows, CancellationToken ct)
    {
        var all = rows.SelectMany(r => r.ProductEvents(drains.Catalog)).ToList();
        var filter = drain.Options.Filter;
        var unresolved = filter.Types.Count == 0 ? [] : all.Where(e => e.Kind == "custom" ? !drains.Declared.Contains(e.Event) : e.Declared is null).ToList();
        foreach (var each in unresolved)
        {
            await RejectAsync(drain, connection, [each], Unplaceable(drain, each), ct);
        }
        var before = await DrainSql.RejectedAsync(connection, drain.Options.Schema, drain.Name, all.Select(e => e.EventId), ct);
        var events = all.Except(unresolved).Where(filter.Takes).Where(e => !before.Contains(e.EventId)).ToList();
        while (events.Count > 0)
        {
            try
            {
                await drain.Sink.DeliverAsync(new EventBatch(drain.Name, ProductEventSource.Committed, events), ct);
                return events.Count;
            }
            catch (ProductEventsRejectedException rejected) when (events.Any(e => rejected.EventIds.Contains(e.EventId)))
            {
                var refused = events.Where(e => rejected.EventIds.Contains(e.EventId)).ToList();
                await RejectAsync(drain, connection, refused, rejected.Message, ct);
                events = [.. events.Except(refused)];
            }
        }
        return 0;
    }

    /// <summary>
    /// What the owner asked of the drain's rejections again, delivered as the drain is now: each source's batches, the one
    /// pending first, exactly, then the next asked. A fresh batch is decided on in the transaction that takes it (what can't be
    /// placed rejected again, what the filter no longer takes let go), so a retry, whatever crashed, delivers what passed.
    /// </summary>
    private async Task<int> ReplayAsync(Drain drain, NpgsqlConnection connection, long started, CancellationToken ct)
    {
        var schema = drain.Options.Schema;
        switch (await DrainSql.ReplayableAsync(connection, schema, ct))
        {
            case null:
                return 0;
            case false:
                if (_ungranted.TryAdd(drain.Name, true))
                {
                    LogReplayNotGranted(log, EventChecks.ReplayNotGranted.Format(drain.Name));
                }
                return 0;
        }
        _ungranted.TryRemove(drain.Name, out _);
        var delivered = 0;
        foreach (var source in new[] { ProductEventSource.Committed, ProductEventSource.Observed })
        {
            while (time.GetElapsedTime(started) < drain.Options.RunFor)
            {
                List<ProductEvent> events;
                List<string> unplaceable = [];
                await using (var taking = await connection.BeginTransactionAsync(ct))
                {
                    var taken = await DrainSql.TakeReplayAsync(connection, taking, schema, drain.Name,
                        source == ProductEventSource.Committed ? EventFacts.Committed : EventFacts.Observed, drain.Options.BatchSize, ct);
                    if (taken.Count == 0)
                    {
                        await taking.CommitAsync(ct);
                        break;
                    }
                    events = [.. taken.Select(t => Placed(t.Event))];
                    if (taken[0].Fresh)
                    {
                        var filter = drain.Options.Filter;
                        foreach (var each in filter.Types.Count == 0 ? [] : events.Where(Unresolved).ToList())
                        {
                            var reason = Unplaceable(drain, each);
                            await DrainSql.SettleReplayAsync(connection, taking, schema, drain.Name, [each], reason, ct);
                            unplaceable.Add(reason);
                            events.Remove(each);
                        }
                        var left = events.Where(e => !filter.Takes(e)).ToList();
                        if (left.Count > 0)
                        {
                            await DrainSql.SettleReplayAsync(connection, taking, schema, drain.Name, left, null, ct);
                            LogReplayLetGo(log, drain.Name, left.Count);
                            events = [.. events.Except(left)];
                        }
                    }
                    await taking.CommitAsync(ct);
                }
                foreach (var reason in unplaceable)
                {
                    LogRejected(log, drain.Name, 1, reason);
                    Telemetry.Rejected(drain.Name, 1, log);
                }
                while (events.Count > 0)
                {
                    try
                    {
                        await drain.Sink.DeliverAsync(new EventBatch(drain.Name, source, events) { Replay = true }, ct);
                        await DrainSql.SettleReplayAsync(connection, null, schema, drain.Name, events, null, ct);
                        delivered += events.Count;
                        break;
                    }
                    catch (ProductEventsRejectedException rejected) when (events.Any(e => rejected.EventIds.Contains(e.EventId)))
                    {
                        var refused = events.Where(e => rejected.EventIds.Contains(e.EventId)).ToList();
                        LogRejected(log, drain.Name, refused.Count, rejected.Message);
                        await DrainSql.SettleReplayAsync(connection, null, schema, drain.Name, refused, rejected.Message, ct);
                        Telemetry.Rejected(drain.Name, refused.Count, log);
                        events = [.. events.Except(refused)];
                    }
                }
            }
        }
        return delivered;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _ungranted = new(StringComparer.Ordinal);

    /// <summary>
    /// A rejected event as it was kept, placed in the catalog as it is now, as a record read from the audit is. Its input,
    /// result and properties are the kept JSON itself, so one kept as JSON null stays null rather than absent.
    /// </summary>
    private ProductEvent Placed(string kept)
    {
        using var json = JsonDocument.Parse(kept);
        JsonElement? Kept(string member) => json.RootElement.TryGetProperty(member, out var value) ? value.Clone() : null;
        var each = json.RootElement.Deserialize<ProductEvent>(JsonLinesEventDrain.Options)!;
        return each with
        {
            Input = Kept("input"),
            Result = Kept("result"),
            Properties = Kept("properties"),
            Declared = each.Kind is "operation" or "subscription.open" or "subscription.close" && each.Operation is { } operation
                ? drains.Catalog.Find(operation)?.InputType
                : null,
        };
    }

    /// <summary>An event a type-filtered drain can't place: an operation no longer in the catalog, or an event the app no longer declares.</summary>
    private bool Unresolved(ProductEvent each) => each.Kind switch
    {
        "custom" => !drains.Declared.Contains(each.Event),
        "operation" or "subscription.open" or "subscription.close" => each.Declared is null,
        _ => false,
    };

    private static string Unplaceable(Drain drain, ProductEvent each) =>
        EventChecks.Unplaceable.Format(drain.Name, each.Event, ReplayCommand(drain.Name, each.EventId, drain.Options.Schema));

    /// <summary>The owner's command that asks for one rejected event again, each word as a shell takes it.</summary>
    internal static string ReplayCommand(string drain, string eventId, string schema) =>
        $"dotnet levee db replay {Word(drain)} --event {Word(eventId)}{(schema == "public" ? "" : $" --schema {schema}")}";

    private static string Word(string text) =>
        text.Length > 0 && text[0] != '-' && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':')
            ? text
            : "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private async Task RejectAsync(Drain drain, NpgsqlConnection connection, List<ProductEvent> refused, string reason, CancellationToken ct)
    {
        LogRejected(log, drain.Name, refused.Count, reason);
        await DrainSql.RejectAsync(connection, null, drain.Options.Schema, drain.Name, refused, reason, ct);
        Telemetry.Rejected(drain.Name, refused.Count, log);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The drain {Drain} rejected {Count} events for good, recorded in levee_event_rejected: {Reason}")]
    private static partial void LogRejected(ILogger logger, string drain, int count, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "The drain {Drain} no longer takes {Count} of the rejected events asked for again: let go")]
    private static partial void LogReplayLetGo(ILogger logger, string drain, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Message}")]
    private static partial void LogReplayNotGranted(ILogger logger, string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The drain {Drain} couldn't deliver what the owner asked again; it's pending and sent again next run")]
    private static partial void LogReplayFailed(ILogger logger, Exception exception, string drain);
}

/// <summary>
/// A drain's observed side in this process: its buffer delivered in batches, with what it dropped told as an
/// <c>events.dropped</c> event and counted. A batch that fails is sent again, with backoff, while the buffer behind it fills
/// and drops; a crash loses what it held. Never shared with another drain.
/// </summary>
internal sealed partial class ObservedDelivery(DrainRegistration registration, Drains drains, ObservedEvents observed, ILogger<ObservedDelivery> log)
    : BackgroundService
{
    internal string Drain => registration.Name;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // The drain's cursor is placed as it first starts, so EventsFrom.Now means from this process's start, not its job's first run.
        try
        {
            var drain = drains[registration.Name];
            await using var connection = await drain.Source.OpenConnectionAsync(cancellationToken);
            await DrainSql.StartAsync(connection, drain.Options.Schema, drain.Name, registration.From, cancellationToken);
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException)
        {
            LogStartFailed(log, e, registration.Name);
        }
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!registration.Options.Filter.TakesObserved)
        {
            return;
        }
        var buffer = observed.Of(registration.Name);
        var backoff = TimeSpan.FromMilliseconds(200);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_held.Count == 0 && !await buffer.Reader.WaitToReadAsync(stoppingToken))
                {
                    return;
                }
                if (buffer.Reader.Count < registration.Options.BatchSize)
                {
                    await Task.Delay(registration.Options.ObservedFlush, stoppingToken);
                }
                await PassAsync(buffer, stoppingToken);
                backoff = TimeSpan.FromMilliseconds(200);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                LogDeliveryFailed(log, e, registration.Name);
                await Task.Delay(backoff, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, TimeSpan.FromSeconds(30).Ticks));
            }
        }
    }

    private readonly List<ProductEvent> _held = [];

    /// <summary>
    /// What's buffered, delivered: a batch that fails is held and sent again first, so nothing is reordered or lost for a
    /// transient failure; what the drain rejects for good is recorded and skipped.
    /// </summary>
    internal async Task PassAsync(ObservedBuffer buffer, CancellationToken ct)
    {
        var drain = drains[registration.Name];
        while (_held.Count < registration.Options.BatchSize && buffer.Reader.TryRead(out var next))
        {
            _held.Add(next);
        }
        if (buffer.TakeDropped() is > 0 and var dropped)
        {
            Telemetry.Dropped(registration.Name, dropped, log);
            _held.Add(new ProductEvent
            {
                EventId = ObservedEvents.NewId(),
                Source = EventFacts.Observed,
                Kind = ObservedFacts.DroppedKind,
                Event = ObservedFacts.DroppedKind,
                At = DateTimeOffset.UtcNow,
                Properties = JsonSerializer.SerializeToElement(new { count = dropped }),
                AppVersion = observed.AppVersion,
            });
        }
        if (_held.Count == 0)
        {
            return;
        }
        try
        {
            await drain.Sink.DeliverAsync(new EventBatch(drain.Name, ProductEventSource.Observed, [.. _held]), ct);
            _held.Clear();
        }
        catch (ProductEventsRejectedException rejected) when (_held.Any(e => rejected.EventIds.Contains(e.EventId)))
        {
            var refused = _held.Where(e => rejected.EventIds.Contains(e.EventId)).ToList();
            await using var connection = await drain.Source.OpenConnectionAsync(ct);
            await DrainSql.RejectAsync(connection, null, drain.Options.Schema, drain.Name, refused, rejected.Message, ct);
            Telemetry.Rejected(drain.Name, refused.Count, log);
            _held.RemoveAll(refused.Contains);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        // What's still buffered, batch by batch, as the process stops, for as long as it may take: best effort, as everything
        // observed is.
        if (registration.Options.Filter.TakesObserved)
        {
            try
            {
                using var last = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                last.CancelAfter(TimeSpan.FromSeconds(5));
                var buffer = observed.Of(registration.Name);
                do
                {
                    await PassAsync(buffer, last.Token);
                }
                while (_held.Count == 0 && buffer.Reader.Count > 0);
            }
            catch (Exception e)
            {
                LogDeliveryFailed(log, e, registration.Name);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The drain {Drain} couldn't take observed events; they're held and sent again")]
    private static partial void LogDeliveryFailed(ILogger logger, Exception exception, string drain);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The drain {Drain} couldn't place its cursor as it started; its first run places it")]
    private static partial void LogStartFailed(ILogger logger, Exception exception, string drain);
}
