using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;

namespace Levee.Events;

/// <summary>A drain as registered: its name, where it starts, how it's made and what it takes.</summary>
internal sealed record DrainRegistration(string Name, EventsFrom From, Func<IServiceProvider, IEventDrain> Create, DrainOptions Options);

/// <summary>One run of a drain's committed side: what Oxbow's leader enqueues on the drain's schedule.</summary>
[JobKind("levee_events")]
internal sealed record DrainEvents([property: UniqueKey] string Drain) : IJobArgs;

/// <summary>Every drain, made once, with its own connection to the audit: what the job and the observed side share.</summary>
internal sealed class Drains(IServiceProvider services, OperationCatalog catalog, DrainSources sources)
{
    private readonly Lazy<IReadOnlyDictionary<string, Drain>> _drains = new(() =>
    {
        var registrations = services.GetServices<DrainRegistration>().ToList();
        var problems = registrations.SelectMany(r => DrainChecks.FilterProblems(r.Name, r.Options.Filter, catalog)).ToList();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }
        return registrations.ToDictionary(r => r.Name, r => new Drain(r, r.Create(services), sources[r.Name]), StringComparer.Ordinal);
    });

    public Drain this[string name] => _drains.Value.TryGetValue(name, out var drain)
        ? drain
        : throw new InvalidOperationException(DrainChecks.NotRegisteredHere.Format(name));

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

    // Drains sharing a login share its one pool, as every login's data source is one per process.
    public NpgsqlDataSource this[string drain] =>
        services.GetServices<DrainRegistration>().Single(r => r.Name == drain).Options is { Login: { Length: > 0 } login } && !string.IsNullOrWhiteSpace(login)
            ? _sources.GetOrAdd($"login:{login}", _ => new(() =>
                LeveeDataSource.Create(services.GetRequiredService<IConfiguration>(), services.GetRequiredService<IHostEnvironment>(), login))).Value
            : _sources.GetOrAdd(drain, name => new(() =>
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

    public DrainOptions Options => Registration.Options;
}

/// <summary>
/// The SQL a drain runs as its own role: its place in the audit, the records past it, and what it rejected for good. The
/// audit is read in the order its records' transactions took their ids, in passes, each up to a snapshot: a transaction that
/// took a lower id and was still running then is read by a later pass once it commits, never skipped, and waited for by none.
/// An installation not yet upgraded to passes reads only below the oldest transaction still running, as before.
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

    /// <summary>
    /// The drain's cursor, its pass included where the installation reads by them (0.11.0's upgrade): read whether or not its
    /// columns exist, so an installation not yet upgraded reads as before.
    /// </summary>
    public static async Task<Cursor?> CursorAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string drain, CancellationToken ct)
    {
        var passes = await PassesAsync(connection, transaction, schema, ct);
        await using var read = new NpgsqlCommand($"""
            select txid::text, id, since::text, pending_txid::text, pending_id, phase = 'before', before_at, pending_at,
              j ->> 'pass', j ->> 'pass_txid', (j ->> 'pass_id')::uuid, j ->> 'pass_pending_txid', (j ->> 'pass_pending_id')::uuid, (j ->> 'failures')::int, (j ->> 'alone')::boolean
            from {schema}.levee_event_cursor c cross join lateral to_jsonb(c) j where drain = $1
            """, connection, transaction);
        read.Parameters.AddWithValue(drain);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        return new Cursor(reader.GetString(0), reader.GetGuid(1), Text(2),
            reader.IsDBNull(3) ? null : (reader.GetString(3), reader.GetGuid(4)), reader.GetBoolean(5), reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7) ? null : (reader.GetFieldValue<DateTimeOffset>(7), reader.GetGuid(4)))
        {
            Passes = passes,
            Pass = Text(8),
            PassAt = Text(9) is { } at ? (at, reader.GetGuid(10)) : null,
            PassPending = Text(11) is { } pending ? (pending, reader.GetGuid(12)) : null,
            Failures = reader.IsDBNull(13) ? null : reader.GetInt32(13),
            Alone = !reader.IsDBNull(14) && reader.GetBoolean(14),
        };
    }

    /// <summary>Says this transaction reads by passes: a cursor in the middle of one refuses an update from one that doesn't.</summary>
    public static async Task ByPassesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var mark = new NpgsqlCommand($"select set_config('{EventFacts.DrainPasses}', 'on', true)", connection, transaction);
        await mark.ExecuteNonQueryAsync(ct);
    }

    // Where the installation reads by passes, by connection and schema: once its owner has upgraded it, it does for good.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> WithPasses = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether the drain reads by passes: its trigger is the upgrade's last step, so once it exists every column and function a
    /// pass needs does too. Before, the drain reads as 0.10.0 did, below the oldest running transaction.
    /// </summary>
    private static async Task<bool> PassesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, CancellationToken ct)
    {
        var installation = $"{connection.ConnectionString}|{schema}";
        if (WithPasses.ContainsKey(installation))
        {
            return true;
        }
        await using var has = new NpgsqlCommand($"""
            select exists (select 1 from pg_catalog.pg_trigger
              where tgrelid = to_regclass('{schema}.levee_event_cursor') and tgname = 'levee_event_cursor_passes')
            """, connection, transaction);
        if (!(bool)(await has.ExecuteScalarAsync(ct))!)
        {
            return false;
        }
        WithPasses.TryAdd(installation, true);
        return true;
    }

    /// <summary>
    /// The records past the cursor as a drain read before passes: the batch in flight, exactly, when one is (whatever the batch
    /// size is now), or a new batch below the oldest running transaction. Neither includes what had committed before a drain
    /// from now started. Still how an installation not yet upgraded reads, and how a batch such a run left in flight is read again.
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

    /// <summary>The snapshot a pass opened now reads up to: taken once, and the same one kept on the cursor with its first batch.</summary>
    public static async Task<string> SnapshotAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var take = new NpgsqlCommand("select pg_current_snapshot()::text", connection, transaction);
        return (string)(await take.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// A pass's next batch: the records committed in its snapshot (<paramref name="pass"/>) that aren't delivered, past the floor
    /// and the pass's place, by transaction then id; or its batch in flight, exactly, whatever the batch size is now. Delivered is
    /// at or below the floor (<c>txid, id</c>), committed in the snapshot the last pass ended with (<c>since</c>), or committed in
    /// this one and at or below its place. What isn't in <c>since</c> is either one of its running transactions or newer than all of
    /// them: two index ranges, so a transaction held open for long doesn't make each pass read again what committed after it.
    /// </summary>
    public static async Task<List<AuditRow>> PassBatchAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, Cursor cursor, string pass,
        int size, CancellationToken ct)
    {
        var (afterTxid, afterId) = cursor.PassAt ?? (cursor.Txid, cursor.Id);
        var bound = cursor.PassPending is null
            ? "and a.txid < pg_snapshot_xmax($4::text::pg_snapshot)"
            : "and (a.txid, a.id) <= ($6::xid8, $7)";
        var limit = cursor.PassPending is null ? "order by a.txid, a.id limit $5" : "";
        await using var read = new NpgsqlCommand($"""
            {await ColumnsAsync(connection, transaction, schema, ct)}
            join (
              select k.txid, k.id from (
                (select a.txid, a.id from {schema}.levee_audit a
                  where a.txid in (select pg_snapshot_xip($3::text::pg_snapshot)) and (a.txid, a.id) > ($1::xid8, $2)
                    and pg_visible_in_snapshot(a.txid, $4::text::pg_snapshot) {bound}
                  {limit})
                union all
                (select a.txid, a.id from {schema}.levee_audit a
                  where (a.txid, a.id) > ($1::xid8, $2) and a.txid >= coalesce(pg_snapshot_xmax($3::text::pg_snapshot), '0'::xid8)
                    and pg_visible_in_snapshot(a.txid, $4::text::pg_snapshot) {bound}
                  {limit})
              ) k
              {(cursor.PassPending is null ? "order by k.txid, k.id limit $5" : "")}
            ) k on k.id = a.id
            order by a.txid, a.id
            """, connection, transaction);
        read.Parameters.AddWithValue(afterTxid);
        read.Parameters.AddWithValue(afterId);
        read.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)cursor.Since ?? DBNull.Value });
        read.Parameters.AddWithValue(pass);
        read.Parameters.AddWithValue(size);
        if (cursor.PassPending is var (pendingTxid, pendingId))
        {
            read.Parameters.AddWithValue(pendingTxid);
            read.Parameters.AddWithValue(pendingId);
        }
        return await RowsAsync(read, ct);
    }

    /// <summary>The pass's batch about to be delivered, kept with the snapshot it was read in before it is: a retry reads exactly it again.</summary>
    public static async Task PendPassAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string drain, string pass, AuditRow last,
        CancellationToken ct)
    {
        await using var pend = new NpgsqlCommand($"""
            update {schema}.levee_event_cursor set pass = $2::text::pg_snapshot, pass_pending_txid = $3::xid8, pass_pending_id = $4 where drain = $1
            """, connection, transaction);
        pend.Parameters.AddWithValue(drain);
        pend.Parameters.AddWithValue(pass);
        pend.Parameters.AddWithValue(last.Txid!);
        pend.Parameters.AddWithValue(last.Id);
        await pend.ExecuteNonQueryAsync(ct);
    }

    public static async Task AdvancePassAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string drain, AuditRow last,
        CancellationToken ct)
    {
        await using var advance = new NpgsqlCommand($"""
            update {schema}.levee_event_cursor set pass_txid = $2::xid8, pass_id = $3, pass_pending_txid = null, pass_pending_id = null where drain = $1
            """, connection, transaction);
        advance.Parameters.AddWithValue(drain);
        advance.Parameters.AddWithValue(last.Txid!);
        advance.Parameters.AddWithValue(last.Id);
        await advance.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Every record committed in the pass's snapshot is delivered: it's what the next pass excludes (<c>since</c>), and the floor
    /// rises to just below its oldest running transaction, as a drain from now is placed, so it stays what a worker from before
    /// reads by. Its running transactions are read by the next pass, once they've committed.
    /// </summary>
    public static async Task EndPassAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string drain, string pass,
        CancellationToken ct)
    {
        await using var end = new NpgsqlCommand($"""
            update {schema}.levee_event_cursor c
              set since = s.pass, txid = greatest(c.txid, s.floor), id = case when s.floor >= c.txid then 'ffffffff-ffff-ffff-ffff-ffffffffffff'::uuid else c.id end,
                pass = null, pass_txid = null, pass_id = null, pass_pending_txid = null, pass_pending_id = null
              from (select $2::text::pg_snapshot as pass, ((pg_snapshot_xmin($2::text::pg_snapshot)::text::numeric - 1)::text)::xid8 as floor) s
              where c.drain = $1
            """, connection, transaction);
        end.Parameters.AddWithValue(drain);
        end.Parameters.AddWithValue(pass);
        await end.ExecuteNonQueryAsync(ct);
    }

    // Where the audit has every column a batch reads, by connection and schema: once it has, it keeps them.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Upgraded = new(StringComparer.Ordinal);

    /// <summary>
    /// What a batch reads of each record. An installation whose owner hasn't upgraded it yet has no <c>ui</c> column
    /// (0.0.1-alpha.6) or no <c>holder</c> (0.17.0): it's drained as before, each one it lacks null, rather than not at all.
    /// </summary>
    private static async Task<string> ColumnsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, CancellationToken ct)
    {
        var installation = $"{connection.ConnectionString}|{schema}";
        if (Upgraded.ContainsKey(installation))
        {
            return Columns(schema, "a.ui::text", "a.holder", "a.parent");
        }
        await using var has = new NpgsqlCommand($"""
            select coalesce(array_agg(attname::text), array[]::text[]) from pg_catalog.pg_attribute
              where attrelid = to_regclass('{schema}.levee_audit') and attname in ('ui', 'holder', 'parent') and not attisdropped
            """, connection, transaction);
        var columns = (string[])(await has.ExecuteScalarAsync(ct))!;
        if (columns.Length == 3)
        {
            Upgraded.TryAdd(installation, true);
        }
        return Columns(schema, columns.Contains("ui") ? "a.ui::text" : "null", columns.Contains("holder") ? "a.holder" : "null",
            columns.Contains("parent") ? "a.parent" : "null");
    }

    private static string Columns(string schema, string ui, string holder, string parent) => $"""
        select a.id, a.txid::text, a.at, a.scope, a.subject, a.operation, a.input::text, a.result::text, a.subject_kind, a.entry, a.credential,
          a.trace_id, a.app_version, a.events::text,
          (select jsonb_agg(jsonb_build_object('schema', g.root_schema, 'table', g.root_table, 'id', g.root_id,
             'version_from', g.version_from, 'version_to', g.version_to) order by g.root_schema, g.root_table, g.root_id)
           from {schema}.levee_audit_aggregate g where g.audit_id = a.id)::text,
          a.http::text, {ui}, {holder}, {parent}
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
                reader.GetString(6), Text(7), Text(8), Text(9), Text(10), Text(11), Text(12), Text(13), Text(14), Text(15), Text(16), Text(17), Text(18)));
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

    /// <summary>
    /// The batch in flight failed again, transiently, as <paramref name="failure"/> says, sent whole or an event at a time
    /// (<paramref name="alone"/>). Committed apart, so the count holds whatever the run does next; the cursor's trigger resets it
    /// as the batch in flight moves on.
    /// </summary>
    public static async Task FailedAsync(NpgsqlConnection connection, string schema, string drain, bool passes, string failure, bool alone, CancellationToken ct)
    {
        await using var failing = await connection.BeginTransactionAsync(ct);
        if (passes)
        {
            await ByPassesAsync(connection, failing, ct);
        }
        await using var count = new NpgsqlCommand($"""
            update {schema}.levee_event_cursor set failures = failures + 1, failure = $2, failed_at = now(), alone = $3 where drain = $1
            """, connection, failing);
        count.Parameters.AddWithValue(drain);
        count.Parameters.AddWithValue(failure);
        count.Parameters.AddWithValue(alone);
        await count.ExecuteNonQueryAsync(ct);
        await failing.CommitAsync(ct);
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
            select exists (select 1 from {schema}.levee_event_cursor c where drain = $1
              and (pending_txid is not null or pending_at is not null or to_jsonb(c) ->> 'pass_pending_txid' is not null))
            """, connection);
        read.Parameters.AddWithValue(drain);
        return (bool)(await read.ExecuteScalarAsync(ct))!;
    }

    /// <summary>The replay's batch for the source: the one pending, exactly, or the next asked, marked pending (fresh).</summary>
    public static async Task<List<(string Event, bool Fresh)>> TakeReplayAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema,
        string drain, string source, int size, CancellationToken ct)
    {
        await ByPassesAsync(connection, transaction, ct);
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
        if (cursor.Passes)
        {
            return (await PassLagAsync(connection, transaction, schema, cursor, ct), false);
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

    /// <summary>
    /// A drain reading by passes is held back by no running transaction: its lag is the age of the first committed record it
    /// hasn't delivered, by transaction then id: one of <c>since</c>'s running transactions committed since, one past the pass's
    /// place, or one of the pass's running transactions committed behind its place, which the next pass reads.
    /// </summary>
    private static async Task<double> PassLagAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, Cursor cursor, CancellationToken ct)
    {
        await using var read = new NpgsqlCommand($"""
            select extract(epoch from clock_timestamp() - x.at)::float8 from (
              (select a.txid, a.id, a.at from {schema}.levee_audit a
                where a.txid in (select pg_snapshot_xip($3::text::pg_snapshot)) and (a.txid, a.id) > ($1::xid8, $2)
                  and not ($4::text is not null and pg_visible_in_snapshot(a.txid, $4::text::pg_snapshot) and (a.txid, a.id) <= ($5::xid8, $6))
                order by a.txid, a.id limit 1)
              union all
              (select a.txid, a.id, a.at from {schema}.levee_audit a
                where (a.txid, a.id) > ($5::xid8, $6) and a.txid >= coalesce(pg_snapshot_xmax($3::text::pg_snapshot), '0'::xid8)
                order by a.txid, a.id limit 1)
              union all
              (select a.txid, a.id, a.at from {schema}.levee_audit a
                where a.txid in (select pg_snapshot_xip($4::text::pg_snapshot)) and (a.txid, a.id) > ($1::xid8, $2) and (a.txid, a.id) <= ($5::xid8, $6)
                  and a.txid >= coalesce(pg_snapshot_xmax($3::text::pg_snapshot), '0'::xid8)
                order by a.txid, a.id limit 1)
            ) x order by x.txid, x.id limit 1
            """, connection, transaction);
        var (placeTxid, placeId) = cursor.PassAt ?? (cursor.Txid, cursor.Id);
        read.Parameters.AddWithValue(cursor.Txid);
        read.Parameters.AddWithValue(cursor.Id);
        read.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)cursor.Since ?? DBNull.Value });
        read.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)cursor.Pass ?? DBNull.Value });
        read.Parameters.AddWithValue(placeTxid);
        read.Parameters.AddWithValue(placeId);
        return await read.ExecuteScalarAsync(ct) is double age ? Math.Max(0, age) : 0;
    }
}

/// <summary>
/// A drain's place in the audit: its floor, at or below which everything is delivered (by transaction, or by time for the
/// records from before transactions were kept), the snapshot whose committed records are all delivered (where a drain from
/// now started, then where each pass ended), the open pass, and the last record of the batch in flight, if one is.
/// </summary>
/// <param name="Before">Whether it's still reading the records from before the audit kept each one's transaction, by time.</param>
internal sealed record Cursor(string Txid, Guid Id, string? Since, (string Txid, Guid Id)? Pending, bool Before, DateTimeOffset BeforeAt,
    (DateTimeOffset At, Guid Id)? PendingBefore)
{
    /// <summary>Whether the installation reads by passes (0.11.0's upgrade); before, below the oldest running transaction.</summary>
    public bool Passes { get; init; }

    /// <summary>The snapshot the open pass reads up to; null between passes.</summary>
    public string? Pass { get; init; }

    /// <summary>The last record the open pass delivered; null until it has.</summary>
    public (string Txid, Guid Id)? PassAt { get; init; }

    /// <summary>The last record of the pass's batch in flight.</summary>
    public (string Txid, Guid Id)? PassPending { get; init; }

    /// <summary>The batch in flight's consecutive transient failures; null where the installation keeps no count (before 0.22.0).</summary>
    public int? Failures { get; init; }

    /// <summary>Whether the batch in flight was last sent an event at a time, so it's sent so again, each event under the id it had.</summary>
    public bool Alone { get; init; }

    /// <summary>Whether a batch is in flight in the phase it's reading.</summary>
    public bool InFlight => Before ? PendingBefore is not null : Pending is not null || PassPending is not null;
}

internal sealed record AuditRow(Guid Id, string? Txid, DateTimeOffset At, string? Scope, string Subject, string Operation, string Input, string? Result,
    string? SubjectKind, string? Entry, string? Credential, string? TraceId, string? AppVersion, string? Events, string? Aggregates, string? Http,
    string? Ui, string? Holder, string? Parent)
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
            Parent = Parent,
            Holder = Holder,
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
/// transiently is thrown: the batch stays in flight, Oxbow retries with its backoff, and the retry delivers that range again,
/// exactly, so nothing is skipped and an object written per batch is overwritten with the same events. A drain that rejects
/// events for good (<see cref="ProductEventsRejectedException"/>) has them recorded and counted, and the rest of the batch goes
/// on; one that fails with a refusal, or past its cap on attempts, has the batch sent an event at a time, so the event it fails
/// on never holds back the rest.
/// </summary>
internal sealed partial class DrainEventsWorker(Drains drains, TimeProvider time, ILogger<DrainEventsWorker> log, DrainWakes? wakes = null) : IWorker<DrainEvents>
{
    public Task WorkAsync(Job<DrainEvents> job, CancellationToken ct)
    {
        if (DrainWake.Wakes(drains[job.Args.Drain].Options))
        {
            Telemetry.DrainRun(job.Args.Drain, DrainWake.Woken(job.Metadata) ? "wake" : "scheduled", log);
        }
        return RunAsync(job.Args.Drain, ct);
    }

    // When this process last took up a woken drain's replays: a run per commit mustn't send a failing one again each time.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _replayedAt = new(StringComparer.Ordinal);

    /// <summary>One run: how many events it delivered, or null when another run holds the drain.</summary>
    internal async Task<int?> RunAsync(string name, CancellationToken ct)
    {
        var drain = drains[name];
        var schema = drain.Options.Schema;
        var woken = DrainWake.Wakes(drain.Options);
        var started = time.GetTimestamp();
        var delivered = 0;
        await using var connection = await drain.Source.OpenConnectionAsync(ct);
        await DrainSql.StartAsync(connection, schema, name, drain.Registration.From, ct);
        if (!await HoldAsync(drain, connection, woken, started, ct))
        {
            return null;
        }
        var lag = DrainLag.Of(name, log);
        var replayed = woken && _replayedAt.TryGetValue(name, out var last) && time.GetElapsedTime(last) < drain.Options.Interval;
        try
        {
            while (true)
            {
                if (!replayed && !await DrainSql.InFlightAsync(connection, schema, name, ct))
                {
                    replayed = true;
                    if (woken)
                    {
                        _replayedAt[name] = time.GetTimestamp();
                    }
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
                // The snapshot the batch was read in, read by a pass, and whether that pass opened with this read.
                string? pass = null;
                var opened = false;
                await using (var reading = await connection.BeginTransactionAsync(ct))
                {
                    cursor = await DrainSql.CursorAsync(connection, reading, schema, name, ct)
                        ?? throw new InvalidOperationException(DrainChecks.NoCursor.Format(name));
                    if (cursor.Passes)
                    {
                        await DrainSql.ByPassesAsync(connection, reading, ct);
                    }
                    (lag.Seconds, lag.Held) = await DrainSql.LagAsync(connection, reading, schema, cursor, ct);
                    // A batch an earlier release left in flight is delivered as it read it, exactly, before a pass opens.
                    if (cursor.Passes && !cursor.Before && cursor.Pending is null)
                    {
                        opened = cursor.Pass is null;
                        pass = cursor.Pass ?? await DrainSql.SnapshotAsync(connection, reading, ct);
                        rows = await DrainSql.PassBatchAsync(connection, reading, schema, cursor, pass, drain.Options.BatchSize, ct);
                        if (rows.Count > 0 && cursor.PassPending is null)
                        {
                            await DrainSql.PendPassAsync(connection, reading, schema, name, pass, rows[^1], ct);
                        }
                        else if (rows.Count == 0)
                        {
                            await DrainSql.EndPassAsync(connection, reading, schema, name, pass, ct);
                        }
                    }
                    else
                    {
                        rows = await DrainSql.BatchAsync(connection, reading, schema, cursor, drain.Options.BatchSize, ct);
                        if (rows.Count > 0 && !cursor.InFlight)
                        {
                            await DrainSql.PendAsync(connection, reading, schema, name, rows[^1], ct);
                        }
                        else if (rows.Count == 0 && cursor.Before)
                        {
                            await DrainSql.ToTransactionsAsync(connection, reading, schema, name, ct);
                        }
                    }
                    await reading.CommitAsync(ct);
                }
                if (rows.Count == 0)
                {
                    // A pass that ran out was opened before what's committed since: the next one reads that.
                    if (cursor.Before || (pass is not null && !opened))
                    {
                        continue;
                    }
                    return delivered;
                }
                delivered += await DeliverAsync(drain, connection, cursor, rows, ct);
                await using (var advancing = await connection.BeginTransactionAsync(ct))
                {
                    if (cursor.Passes)
                    {
                        await DrainSql.ByPassesAsync(connection, advancing, ct);
                    }
                    if (pass is not null)
                    {
                        await DrainSql.AdvancePassAsync(connection, advancing, schema, name, rows[^1], ct);
                        // A fresh batch short of the size read everything its snapshot holds; a retry's size says nothing of that.
                        if (cursor.PassPending is null && rows.Count < drain.Options.BatchSize)
                        {
                            await DrainSql.EndPassAsync(connection, advancing, schema, name, pass, ct);
                        }
                    }
                    else
                    {
                        await DrainSql.AdvanceAsync(connection, advancing, schema, name, rows[^1], ct);
                    }
                    var advanced = await DrainSql.CursorAsync(connection, advancing, schema, name, ct)
                        ?? throw new InvalidOperationException(DrainChecks.NoCursor.Format(name));
                    (lag.Seconds, lag.Held) = await DrainSql.LagAsync(connection, advancing, schema, advanced, ct);
                    await advancing.CommitAsync(ct);
                }
                // Woken, a short batch of a pass an earlier run opened goes on to a fresh pass, which reads what committed since.
                if (!cursor.InFlight && !cursor.Before && rows.Count < drain.Options.BatchSize && (!woken || pass is null || opened))
                {
                    return delivered;
                }
                if (time.GetElapsedTime(started) >= drain.Options.RunFor)
                {
                    if (woken)
                    {
                        wakes?.Wake(name);
                    }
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
    /// Whether this run holds the drain. A woken drain's run that finds another holding it tries again until its time is up,
    /// then wakes the drain: the holder may have read before what woke this one, and one waiting run is all it takes.
    /// </summary>
    private async Task<bool> HoldAsync(Drain drain, NpgsqlConnection connection, bool woken, long started, CancellationToken ct)
    {
        while (!await DrainSql.HoldAsync(connection, drain.Name, ct))
        {
            if (!woken)
            {
                return false;
            }
            // A second at least, so a drain held for long costs a job a second, whatever its RunFor.
            if (time.GetElapsedTime(started) >= TimeSpan.FromTicks(Math.Max(drain.Options.RunFor.Ticks, TimeSpan.TicksPerSecond)))
            {
                wakes?.Wake(drain.Name);
                return false;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(250), time, ct);
        }
        return true;
    }

    /// <summary>
    /// The batch's events the drain takes, less what it rejected for good before: those it can't tell apart (a type-filtered
    /// drain's record of an operation no longer in the catalog, or of an event the app no longer declares) are recorded and
    /// counted as it would reject them, never left out unseen; what it rejects now is recorded and counted too.
    /// </summary>
    private async Task<int> DeliverAsync(Drain drain, NpgsqlConnection connection, Cursor cursor, List<AuditRow> rows, CancellationToken ct)
    {
        var all = rows.SelectMany(r => r.ProductEvents(drains.Catalog)).ToList();
        var filter = drain.Options.Filter;
        var unresolved = filter.Types.Count == 0 ? [] : all.Where(e => e.Kind == "custom" ? !drains.Declared.Contains(e.Event) : e.Declared is null).ToList();
        foreach (var each in unresolved)
        {
            await RejectAsync(drain, connection, [each], Unplaceable(drain, each), RejectedBy.Unplaceable, ct);
        }
        var before = await DrainSql.RejectedAsync(connection, drain.Options.Schema, drain.Name, all.Select(e => e.EventId), ct);
        var events = all.Except(unresolved).Where(filter.Takes).Where(e => !before.Contains(e.EventId)).ToList();
        // Sent whole again, it would hold what was taken alone under another batch's id.
        if (cursor.Alone && events.Count > 0)
        {
            return await AloneAsync(drain, connection, cursor, events, ct);
        }
        while (events.Count > 0)
        {
            Exception failure;
            try
            {
                await drain.Sink.DeliverAsync(new EventBatch(drain.Name, ProductEventSource.Committed, events), ct);
                return events.Count;
            }
            catch (ProductEventsRejectedException rejected) when (events.Any(e => rejected.EventIds.Contains(e.EventId)))
            {
                var refused = events.Where(e => rejected.EventIds.Contains(e.EventId)).ToList();
                await RejectAsync(drain, connection, refused, rejected.Message, RejectedBy.Drain, ct);
                events = [.. events.Except(refused)];
                continue;
            }
            catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
            {
                failure = e;
            }
            return await FailedAsync(drain, connection, cursor, events, failure, ct);
        }
        return 0;
    }

    /// <summary>
    /// A batch its drain failed on. A refusal is sent again an event at a time at once. Anything else is transient and thrown,
    /// the batch retried whole under its own id, its failures counted where the drain caps them (<see cref="DrainOptions.Attempts"/>),
    /// and sent an event at a time at the cap; an effect that may have acted is never sent another way than it was.
    /// </summary>
    private async Task<int> FailedAsync(Drain drain, NpgsqlConnection connection, Cursor cursor, List<ProductEvent> events, Exception failure, CancellationToken ct)
    {
        if (DrainIsolation.Refusal(failure) is null && (DrainIsolation.Ambiguous(failure) || !Capped(drain, cursor)))
        {
            await CountAsync(drain, connection, cursor, failure, alone: false, ct);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
        return await AloneAsync(drain, connection, cursor, events, ct);
    }

    /// <summary>
    /// The batch sent an event at a time: what's refused is rejected, what's taken goes. An event still failing alone is rejected
    /// at the cap only where another of the batch was taken alone, never one that may have acted: a batch none of whose events
    /// is taken is its receiver's outage, never an event's. Otherwise it's counted and thrown, and sent alone again next run.
    /// </summary>
    private async Task<int> AloneAsync(Drain drain, NpgsqlConnection connection, Cursor cursor, List<ProductEvent> events, CancellationToken ct)
    {
        var alone = await DrainIsolation.SendAloneAsync(drain.Sink, drain.Name, ProductEventSource.Committed, events,
            (each, why, by) => RejectAsync(drain, connection, [each], why, by, ct), ct);
        var failing = alone.Failing;
        if (failing.Count > 0 && alone.Taken > 0 && Capped(drain, cursor))
        {
            foreach (var (each, failed) in failing.Where(f => !DrainIsolation.Ambiguous(f.Failure)))
            {
                await RejectAsync(drain, connection, [each], Spent(cursor.Failures!.Value + 1, failed), RejectedBy.Attempts, ct);
            }
            failing = [.. failing.Where(f => DrainIsolation.Ambiguous(f.Failure))];
        }
        if (failing.Count == 0)
        {
            return alone.Taken;
        }
        await CountAsync(drain, connection, cursor, failing[0].Failure, alone: true, ct);
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failing[0].Failure);
        return 0;
    }

    /// <summary>Whether this failure is the batch's last before the drain's cap; never where the installation keeps no count.</summary>
    private static bool Capped(Drain drain, Cursor cursor) => drain.Options.Attempts is { } cap && cursor.Failures is { } failures && failures + 1 >= cap;

    private static async Task CountAsync(Drain drain, NpgsqlConnection connection, Cursor cursor, Exception failure, bool alone, CancellationToken ct)
    {
        if (cursor.Failures is not null)
        {
            await DrainSql.FailedAsync(connection, drain.Options.Schema, drain.Name, cursor.Passes, DrainIsolation.Told(failure), alone, ct);
        }
    }

    /// <summary>Why an event failing alone at the drain's cap is rejected.</summary>
    internal static string Spent(int attempts, Exception failure) =>
        $"Failed {attempts} times in a row, alone while the rest of its batch was taken; last: {DrainIsolation.Told(failure)}";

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
                    LogReplayNotGranted(log, DrainChecks.ReplayNotGranted.Format(drain.Name));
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
                    Telemetry.Rejected(drain.Name, 1, RejectedBy.Unplaceable, log);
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
                        Telemetry.Rejected(drain.Name, refused.Count, RejectedBy.Drain, log);
                        events = [.. events.Except(refused)];
                    }
                    // A replay's batch is kept whole as it was taken, so only one of a single event is told apart: several
                    // refused together wait, pending, as anything else that fails.
                    catch (Exception e) when (events.Count == 1 && !(e is OperationCanceledException && ct.IsCancellationRequested)
                        && DrainIsolation.Refusal(e) is not null)
                    {
                        var why = DrainIsolation.Told(e);
                        LogRejected(log, drain.Name, 1, why);
                        await DrainSql.SettleReplayAsync(connection, null, schema, drain.Name, events, why, ct);
                        Telemetry.Rejected(drain.Name, 1, RejectedBy.Refused, log);
                        events = [];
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
        DrainChecks.Unplaceable.Format(drain.Name, each.Event, ReplayCommand(drain.Name, each.EventId, drain.Options.Schema));

    /// <summary>The owner's command that asks for one rejected event again, each word as a shell takes it.</summary>
    internal static string ReplayCommand(string drain, string eventId, string schema) =>
        $"dotnet levee db replay {Word(drain)} --event {Word(eventId)}{(schema == "public" ? "" : $" --schema {schema}")}";

    private static string Word(string text) =>
        text.Length > 0 && text[0] != '-' && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':')
            ? text
            : "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private async Task RejectAsync(Drain drain, NpgsqlConnection connection, List<ProductEvent> refused, string reason, string by, CancellationToken ct)
    {
        LogRejected(log, drain.Name, refused.Count, reason);
        await DrainSql.RejectAsync(connection, null, drain.Options.Schema, drain.Name, refused, reason, ct);
        Telemetry.Rejected(drain.Name, refused.Count, by, log);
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

    // The held batch's consecutive transient failures, and whether it was last sent an event at a time, in this process alone, as
    // everything observed is.
    private int _failures;
    private bool _alone;

    /// <summary>
    /// What's buffered, delivered: a batch that fails is held and sent again first, so nothing is reordered or lost for a
    /// transient failure; what the drain rejects for good, and what it refuses alone, is recorded and skipped, as the committed
    /// side does.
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
        var sent = _held.ToList();
        if (!_alone)
        {
            Exception failure;
            try
            {
                await drain.Sink.DeliverAsync(new EventBatch(drain.Name, ProductEventSource.Observed, sent), ct);
                _held.Clear();
                _failures = 0;
                return;
            }
            catch (ProductEventsRejectedException rejected) when (sent.Any(e => rejected.EventIds.Contains(e.EventId)))
            {
                var refused = sent.Where(e => rejected.EventIds.Contains(e.EventId)).ToList();
                await RejectAsync(drain, refused, rejected.Message, RejectedBy.Drain, ct);
                _held.RemoveAll(refused.Contains);
                return;
            }
            catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
            {
                failure = e;
            }
            if (DrainIsolation.Refusal(failure) is null && (DrainIsolation.Ambiguous(failure) || !Capped()))
            {
                _failures++;
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            }
        }
        var alone = await DrainIsolation.SendAloneAsync(drain.Sink, drain.Name, ProductEventSource.Observed, sent,
            (each, why, by) => RejectAsync(drain, [each], why, by, ct), ct);
        var failing = alone.Failing;
        if (failing.Count > 0 && alone.Taken > 0 && Capped())
        {
            foreach (var (each, failed) in failing.Where(f => !DrainIsolation.Ambiguous(f.Failure)))
            {
                await RejectAsync(drain, [each], DrainEventsWorker.Spent(_failures + 1, failed), RejectedBy.Attempts, ct);
            }
            failing = [.. failing.Where(f => DrainIsolation.Ambiguous(f.Failure))];
        }
        // What arrived as it was sent alone stays held, behind what still fails.
        var still = failing.Select(f => f.Event).ToHashSet();
        _held.RemoveAll(e => sent.Contains(e) && !still.Contains(e));
        if (failing.Count == 0)
        {
            (_failures, _alone) = (0, false);
            return;
        }
        // Sent whole again, it would hold what was taken alone under another batch's id.
        (_failures, _alone) = (_failures + 1, true);
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failing[0].Failure);

        bool Capped() => registration.Options.Attempts is { } cap && _failures + 1 >= cap;
    }

    private async Task RejectAsync(Drain drain, List<ProductEvent> refused, string reason, string by, CancellationToken ct)
    {
        LogRejected(log, drain.Name, refused.Count, reason);
        await using var connection = await drain.Source.OpenConnectionAsync(ct);
        await DrainSql.RejectAsync(connection, null, drain.Options.Schema, drain.Name, refused, reason, ct);
        Telemetry.Rejected(drain.Name, refused.Count, by, log);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The drain {Drain} rejected {Count} observed events for good, recorded in levee_event_rejected: {Reason}")]
    private static partial void LogRejected(ILogger logger, string drain, int count, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The drain {Drain} couldn't take observed events; they're held and sent again")]
    private static partial void LogDeliveryFailed(ILogger logger, Exception exception, string drain);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The drain {Drain} couldn't place its cursor as it started; its first run places it")]
    private static partial void LogStartFailed(ILogger logger, Exception exception, string drain);
}
