using System.Runtime.CompilerServices;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Levee.Inbound;

/// <summary>
/// The inbox through Levee's functions, in the unit of work open in this DI scope: the context's own transaction, so what's
/// written commits or rolls back with it.
/// </summary>
internal sealed class PostgresInbox(DbContext db) : IInbox
{
    private string Schema => db.LeveeSchemaName();

    public Task OwnAsync(CancellationToken ct) =>
        db.Database.SqlQuery<string>(FormattableStringFactory.Create("select set_config('levee.inbound', {0}, true) as \"Value\"", InboundSchema.OwnInbound))
            .SingleAsync(ct);

    public Task<bool> LiveAsync(InboundBinding binding, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_inbound_binding_live({{0}}, {{1}}) as \"Value\"",
            Text(binding.Scope), Text(binding.Partition))).SingleAsync(ct);

    public async Task<(Guid Id, bool Duplicate, bool Reopened)> AcceptAsync(string jobs, Guid id, string source, InboundBinding binding, string keyKind, string key,
        string connection, string subject, string payload, string queue, int maxAttempts, CancellationToken ct)
    {
        var accepted = await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_accept({{0}}::regclass, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}, {{8}}, {{9}}, {{10}}, {{11}}, {{12}}, {{13}}, {{14}})::text as \"Value\"",
            jobs, id, source, binding.Namespace, keyKind, key, connection, subject, Text(binding.Scope), Text(binding.Parent), Text(binding.Partition), payload, queue,
            maxAttempts, Text(binding.Holder))).SingleAsync(ct);
        using var document = JsonDocument.Parse(accepted);
        var row = document.RootElement;
        return (row.GetProperty("id").GetGuid(), row.GetProperty("duplicate").GetBoolean(), row.TryGetProperty("reopened", out var reopened) && reopened.GetBoolean());
    }

    public Task HoldAsync(Guid receipt, JobLink job, DateTimeOffset attempted, CancellationToken ct) =>
        Held(() => PerformAsync("levee_inbound_hold({0}, {1}::regclass, {2}, {3})", [receipt, job.Table, job.Id, attempted.ToUniversalTime()], ct));

    public async Task<InboundReceipt?> LoadAsync(JobLink job, DateTimeOffset attempted, CancellationToken ct)
    {
        var json = await Held(() => db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_load({{0}}::regclass, {{1}}, {{2}})::text as \"Value\"", job.Table, job.Id, attempted.ToUniversalTime())).SingleAsync(ct));
        return json is null ? null : Row(json);
    }

    public Task<string> DecideAsync(Guid receipt, string step, string result, CancellationToken ct) =>
        db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_decide({{0}}, {{1}}, {{2}}) as \"Value\"", receipt, step, result)).SingleAsync(ct);

    public Task<string?> DecisionAsync(Guid receipt, string step, CancellationToken ct) =>
        db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_decision({{0}}, {{1}}) as \"Value\"", receipt, step)).SingleAsync(ct);

    public Task<string?> HandAsync(Guid receipt, JobLink job, DateTimeOffset attempted, string partition, CancellationToken ct) =>
        Held(() => db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_hand({{0}}, {{1}}::regclass, {{2}}, {{3}}, {{4}}) as \"Value\"", receipt, job.Table, job.Id, attempted.ToUniversalTime(), partition))
            .SingleAsync(ct));

    public Task SettleAsync(JobLink job, DateTimeOffset attempted, string state, string? code, string? reason, CancellationToken ct) =>
        Held(() => PerformAsync("levee_inbound_settle({0}::regclass, {1}, {2}, {3}, {4}, {5})",
            [job.Table, job.Id, attempted.ToUniversalTime(), state, Text(code), Text(reason)], ct));

    public async Task<IReadOnlyList<Guid>> StrandedAsync(string jobs, string source, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>(FormattableStringFactory.Create($"select s as \"Value\" from {Schema}.levee_inbound_stranded({{0}}::regclass, {{1}}) s", jobs, source))
            .ToListAsync(ct);

    public Task<string> RequeueAsync(Guid receipt, string jobs, string queue, CancellationToken ct) =>
        db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_requeue({{0}}, {{1}}::regclass, {{2}}) as \"Value\"", receipt, jobs, queue)).SingleAsync(ct);

    public Task SweepAsync(string source, TimeSpan retain, TimeSpan replay, CancellationToken ct) =>
        PerformAsync("levee_inbound_sweep({0}, {1}, {2})", [source, retain, replay], ct);

    public async Task<IReadOnlyList<(string Namespace, string Child)>> PollDueAsync(string jobs, string source, string queue, IReadOnlyList<PollTarget> targets,
        IReadOnlyList<PollCursor> dead, IReadOnlyList<(PollCursor Cursor, RootGrant? Grant)> standing, TimeSpan stale, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select d::text as \"Value\" from {Schema}.levee_inbound_poll_due({{0}}::regclass, {{1}}, {{2}}, {{3}}::text[], {{4}}::text[], {{5}}::text[], {{6}}::text[], "
            + "{7}::text[], {8}::text[], {9}::text[], {10}::text[], {11}::text[], {12}::text[], {13}::text[], {14}) d",
            jobs, source, queue, targets.Select(t => t.Namespace).ToArray(), targets.Select(t => t.Child).ToArray(), targets.Select(t => t.Connection).ToArray(),
            targets.Select(t => t.Root ?? "").ToArray(), dead.Select(d => d.Namespace).ToArray(), dead.Select(d => d.Child).ToArray(), dead.Select(d => d.Version).ToArray(),
            standing.Select(s => s.Cursor.Namespace).ToArray(), standing.Select(s => s.Cursor.Child).ToArray(), standing.Select(s => s.Cursor.Version).ToArray(),
            standing.Select(s => s.Grant?.Ledger).ToArray(), stale)).ToListAsync(ct);
        return [.. rows.Select(json =>
        {
            using var document = JsonDocument.Parse(json);
            return (document.RootElement.GetProperty("namespace").GetString()!, document.RootElement.GetProperty("child").GetString()!);
        })];
    }

    public async Task<IReadOnlyList<PollCursor>> PollCursorsAsync(string source, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select c::text as \"Value\" from {Schema}.levee_inbound_poll_cursors({{0}}) c", source)).ToListAsync(ct);
        return [.. rows.Select(json =>
        {
            using var document = JsonDocument.Parse(json);
            var row = document.RootElement;
            return new PollCursor(row.GetProperty("namespace").GetString()!, row.GetProperty(InboundSchema.InboundCursorChildColumn).GetString()!, row.GetProperty("version").GetString()!,
                row.GetProperty("connection").GetString()!);
        })];
    }

    public async Task<PollClaim?> PollClaimAsync(string source, string @namespace, string child, string connection, TimeSpan lease, RootGrant? grant, CancellationToken ct)
    {
        var claimed = await db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_poll_claim({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}})::text as \"Value\"", source, @namespace, child, connection, lease,
            Text(grant?.Ledger))).SingleAsync(ct);
        if (claimed is null)
        {
            return null;
        }
        using var document = JsonDocument.Parse(claimed);
        var row = document.RootElement;
        return new PollClaim(row.GetProperty("claim").GetGuid(), row.GetProperty("cursor").ValueKind == JsonValueKind.String ? row.GetProperty("cursor").GetString() : null)
        {
            Consents = row.GetProperty("bound").TryGetProperty("consents", out var consents)
                ? consents.EnumerateObject().ToDictionary(c => c.Name, c => c.Value.GetInt64(), StringComparer.Ordinal)
                : null,
        };
    }

    public async Task<(bool Held, int Accepted, int Duplicates, IReadOnlyList<string> Reopened)> PollAcceptAsync(string jobs, string source, InboundBinding binding,
        string child, PollClaim claim, string? next, TimeSpan? wait, IReadOnlyList<(Guid Id, string KeyKind, string Key, string Payload)> events, string connection,
        string subject, string queue, int maxAttempts, RootGrant? grant, CancellationToken ct)
    {
        var page = JsonSerializer.Serialize(events.Select(e => new { id = e.Id, kind = e.KeyKind, key = e.Key, payload = e.Payload }));
        var accepted = await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_poll_accept({{0}}::regclass, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}::interval, {{8}}::jsonb, {{9}}, {{10}}, {{11}}, {{12}}, {{13}}, "
            + "{14}, {15}, {16}, {17})::text as \"Value\"",
            jobs, source, binding.Namespace, child, claim.Token, Text(claim.Cursor), Text(next),
            wait is { } after ? after : new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Interval }, page, connection, subject,
            Text(binding.Scope), Text(binding.Parent), Text(binding.Partition), queue, maxAttempts, Text(binding.Holder), Text(grant?.Ledger))).SingleAsync(ct);
        using var document = JsonDocument.Parse(accepted);
        var row = document.RootElement;
        return (row.GetProperty("held").GetBoolean(), row.GetProperty("accepted").GetInt32(), row.GetProperty("duplicates").GetInt32(),
            [.. row.GetProperty("reopened").EnumerateArray().Select(k => k.GetString()!)]);
    }

    public Task<bool> PollRefusedAsync(string source, string @namespace, string child, PollClaim claim, TimeSpan every, RootGrant? grant, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_poll_refused({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}) as \"Value\"", source, @namespace, child, claim.Token, Text(claim.Cursor), every,
            Text(grant?.Ledger))).SingleAsync(ct);

    public Task PollReleaseAsync(string source, string @namespace, string child, PollClaim claim, CancellationToken ct) =>
        PerformAsync("levee_inbound_poll_release({0}, {1}, {2}, {3})", [source, @namespace, child, claim.Token], ct);

    public async Task<SocketClaim?> SocketTakeAsync(string source, string @namespace, string connection, Guid? over, TimeSpan lease, TimeSpan term, CancellationToken ct)
    {
        var taken = await db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_socket_take({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}})::text as \"Value\"", source, @namespace, connection,
            over is { } claim ? claim : new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid }, lease, term)).SingleAsync(ct);
        if (taken is null)
        {
            return null;
        }
        using var document = JsonDocument.Parse(taken);
        var row = document.RootElement;
        return new SocketClaim(row.GetProperty("claim").GetGuid(), row.GetProperty("cursor").ValueKind == JsonValueKind.String ? row.GetProperty("cursor").GetString() : null);
    }

    public Task<DateTimeOffset?> SocketRenewAsync(string source, string @namespace, Guid claim, TimeSpan lease, CancellationToken ct) =>
        db.Database.SqlQuery<DateTimeOffset?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_socket_renew({{0}}, {{1}}, {{2}}, {{3}}) as \"Value\"", source, @namespace, claim, lease)).SingleAsync(ct);

    public async Task<(bool Held, bool Duplicate, bool Reopened)> SocketAcceptAsync(string jobs, string source, InboundBinding binding, Guid claim, string? from,
        string? next, Guid id, string key, string payload, string connection, string subject, string queue, int maxAttempts, CancellationToken ct)
    {
        var accepted = await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_socket_accept({{0}}::regclass, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}, {{8}}, {{9}}, {{10}}, {{11}}, {{12}}, {{13}}, {{14}}, {{15}}, {{16}})::text as \"Value\"",
            jobs, source, binding.Namespace, claim, Text(from), Text(next), id, key, payload, connection, subject, Text(binding.Scope), Text(binding.Parent),
            Text(binding.Partition), queue, maxAttempts, Text(binding.Holder))).SingleAsync(ct);
        using var document = JsonDocument.Parse(accepted);
        var row = document.RootElement;
        return row.GetProperty("held").GetBoolean()
            ? (true, row.GetProperty("duplicate").GetBoolean(), row.GetProperty("reopened").GetBoolean())
            : (false, false, false);
    }

    public Task SocketReleaseAsync(string source, string @namespace, Guid claim, CancellationToken ct) =>
        PerformAsync("levee_inbound_socket_release({0}, {1}, {2})", [source, @namespace, claim], ct);

    public async Task<IReadOnlyList<SocketHolder>> SocketHoldersAsync(string source, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select h::text as \"Value\" from {Schema}.levee_inbound_socket_holders({{0}}) h", source)).ToListAsync(ct);
        return [.. rows.Select(json =>
        {
            using var document = JsonDocument.Parse(json);
            var row = document.RootElement;
            DateTimeOffset? At(string name) => row.GetProperty(name).ValueKind == JsonValueKind.String ? row.GetProperty(name).GetDateTimeOffset() : null;
            return new SocketHolder(row.GetProperty("namespace").GetString()!, row.GetProperty("connection").GetString()!,
                row.GetProperty("claim").ValueKind == JsonValueKind.String ? row.GetProperty("claim").GetGuid() : null, At("taken_at"), At("claimed_until"))
            {
                Version = row.GetProperty("version").GetString()!,
            };
        })];
    }

    public Task SocketFenceAsync(string source, string @namespace, Guid claim, CancellationToken ct) =>
        Held(() => PerformAsync("levee_inbound_socket_fence({0}, {1}, {2})", [source, @namespace, claim], ct));

    public async Task<IReadOnlyList<string>> SocketDueAsync(string jobs, string source, string queue, IReadOnlyList<(string Namespace, string Connection)> connections,
        IReadOnlyList<SocketHolder> dead, TimeSpan lead, TimeSpan stale, CancellationToken ct) =>
        await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select d as \"Value\" from {Schema}.levee_inbound_socket_due({{0}}::regclass, {{1}}, {{2}}, {{3}}::text[], {{4}}::text[], {{5}}::text[], {{6}}::text[], {{7}}, {{8}}) d",
            jobs, source, queue, connections.Select(c => c.Namespace).ToArray(), connections.Select(c => c.Connection).ToArray(), dead.Select(d => d.Namespace).ToArray(),
            dead.Select(d => d.Version).ToArray(), lead, stale)).ToListAsync(ct);

    // A void function read as a row, since SqlQuery reads one.
    private Task<int> PerformAsync(string call, object[] arguments, CancellationToken ct) =>
        db.Database.SqlQuery<int>(FormattableStringFactory.Create($"select 1 as \"Value\" from (select {Schema}.{call}) performed", arguments)).SingleAsync(ct);

    private static async Task<T> Held<T>(Func<Task<T>> run)
    {
        try
        {
            return await run();
        }
        catch (Exception e) when (Superseded(e) is { } superseded)
        {
            throw new AttemptSuperseded(superseded);
        }
    }

    private static PostgresException? Superseded(Exception? e) => e switch
    {
        null => null,
        PostgresException { SqlState: "LVJ01" } held => held,
        _ => Superseded(e.InnerException),
    };

    private static object Text(string? value) => value is null ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text } : value;

    private static InboundReceipt Row(string json)
    {
        using var document = JsonDocument.Parse(json);
        var row = document.RootElement;
        string? Text(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return new InboundReceipt(row.GetProperty("id").GetGuid(), Text("source")!, Text("namespace")!, Text("key_kind")!, Text("event_key")!,
            Text("connection")!, Text("subject")!, Text("bound_scope"), Text("bound_parent"), Text("bound_partition"), Text("payload"), Text("state")!,
            row.GetProperty("attempts").GetInt32(), row.GetProperty("max_attempts").GetInt32(), row.GetProperty("received_at").GetDateTimeOffset(),
            Text("via") ?? "webhook") { HandedTo = Text(InboundSchema.InboundHandedColumn), Holder = Text(InboundSchema.InboundHolderColumn) };
    }
}

internal static class InboxChecksAtStart
{
    public static readonly StartupCheck NotInstalled = new("Inbound",
        "The inbound sources {0} keep what they accept in Levee's inbox, and {1}, so the app doesn't start. "
        + "Fix: as the schema's owner, after the app's migrations, install Levee's modules, LeveeSchema.Modules(LeveeComposition.Modules) (dotnet levee new's Tool does), "
        + "then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants <your_app_role> --jobs-role <your_jobs_role>); the Host starts once both have run.");

    /// <summary>
    /// What the runtime role, in its own transaction, finds of the inbox's functions: null when they're there and granted. A
    /// webhook's inbox from before 0.9.0 still keeps its deliveries; a poll needs 0.9.0's, 0.11.0's fan-out and 0.12.0's cursor
    /// per child, a held socket 0.11.0's; every one 0.17.0's holder, which its accepts write.
    /// </summary>
    public static async Task<string?> MissingAsync(DbContext db, IReadOnlyList<string> sources, bool polled, bool held, CancellationToken ct)
    {
        if (sources.Count == 0)
        {
            return null;
        }
        var schema = db.LeveeSchemaName();
        // Each version's own, apart: 0.17.0's holder accepts are looked for after all of what came before them.
        var functions = InboundSchema.InboundFunctionsBeforeHolders(schema);
        string[] polls = polled ? InboundSchema.InboundPollFunctionsBeforeHolders(schema) : [];
        string[] fanOut = polled ? [InboundSchema.LegacyPollDue(schema)] : [];
        string[] sockets = held ? InboundSchema.InboundSocketFunctionsBeforeHolders(schema) : [];
        string[] holding = [InboundSchema.HolderAccept(schema), .. polled ? [InboundSchema.PollHolderAccept(schema)] : Array.Empty<string>(),
            .. held ? [InboundSchema.SocketHolderAccept(schema)] : Array.Empty<string>()];
        var found = await db.Database.SqlQuery<string>(FormattableStringFactory.Create($$"""
            select case
              when to_regclass('{{schema}}.{{InboundSchema.InboundTable}}') is null then 'missing'
              when not exists (select 1 from pg_constraint c where c.conrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}')
                  and c.conname = '{{InboundSchema.InboundBindingCheck}}' and pg_get_constraintdef(c.oid) = '{{InboundSchema.InboundBindingCheckDefinition}}')
                or exists (select 1 from pg_constraint c where c.conrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}') and c.contype = 'c'
                  and pg_get_constraintdef(c.oid) = '{{InboundSchema.LegacyInboundBindingCheck}}')
                then 'stale'
              -- Its functions changed with it, so an inbox without it is named for what it lacks before they're looked for.
              when not exists (select 1 from pg_attribute a where a.attrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}')
                  and a.attname = '{{InboundSchema.InboundPartitionColumn}}' and not a.attisdropped)
                or not exists (select 1 from pg_constraint c where c.conrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}')
                  and c.conname = '{{InboundSchema.InboundPartitionCheck}}' and pg_get_constraintdef(c.oid) = '{{InboundSchema.InboundPartitionCheckDefinition}}')
                or not exists (select 1 from pg_attribute a where a.attrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}')
                  and a.attname = '{{InboundSchema.InboundHandedColumn}}' and not a.attisdropped)
                or not exists (select 1 from pg_constraint c where c.conrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}')
                  and c.conname = '{{InboundSchema.InboundHandedCheck}}' and pg_get_constraintdef(c.oid) = '{{InboundSchema.InboundHandedCheckDefinition}}')
                or to_regclass('{{schema}}.{{InboundSchema.InboundPlatformWriteTable}}') is null
                then 'unpartitioned'
              when exists (select 1 from unnest({0}::text[]) f where to_regprocedure(f) is null) then 'missing'
              when ({{(polled ? "true" : "false")}} and to_regclass('{{schema}}.{{InboundSchema.InboundCursorTable}}') is null)
                or not exists (select 1 from pg_attribute a where a.attrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}')
                  and a.attname = '{{InboundSchema.InboundReopenedColumn}}' and not a.attisdropped)
                then 'unpolled'
              when exists (select 1 from unnest({3}::text[]) f where to_regprocedure(f) is null) then 'stranding'
              when ({{(polled ? "true" : "false")}} and not exists (select 1 from pg_attribute a where a.attrelid = to_regclass('{{schema}}.{{InboundSchema.InboundCursorTable}}')
                  and a.attname = '{{InboundSchema.InboundCursorChildColumn}}' and not a.attisdropped))
                or exists (select 1 from unnest({1}::text[]) f where to_regprocedure(f) is null)
                then 'unchilded'
              when ({{(held ? "true" : "false")}} and not exists (select 1 from pg_attribute a where a.attrelid = to_regclass('{{schema}}.{{InboundSchema.InboundSocketTable}}')
                  and a.attname = 'held_until' and not a.attisdropped))
                or exists (select 1 from unnest({2}::text[]) f where to_regprocedure(f) is null)
                or ({{(held ? "true" : "false")}} and not exists (select 1 from pg_constraint c where c.conrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}')
                  and c.conname = '{{InboundSchema.InboundViaCheck}}'))
                then 'unheld'
              -- Last, so an inbox from before is named for the oldest of what it lacks.
              when not exists (select 1 from pg_attribute a where a.attrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}')
                  and a.attname = '{{InboundSchema.InboundHolderColumn}}' and not a.attisdropped)
                or not exists (select 1 from pg_constraint c where c.conrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}')
                  and c.conname = '{{InboundSchema.InboundHolderCheck}}' and c.convalidated and pg_get_constraintdef(c.oid) = '{{InboundSchema.InboundHolderCheckDefinition}}')
                or exists (select 1 from unnest({4}::text[]) f where to_regprocedure(f) is null)
                then 'unholding'
              when exists (select 1 from pg_attribute a where a.attrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}')
                  and a.attname = '{{InboundSchema.InboundHolderColumn}}' and not a.attisdropped and (a.atttypid <> 'text'::regtype or a.attnotnull))
                then (select 'holder:' || format_type(a.atttypid, a.atttypmod) || case when a.attnotnull then ' not null' else '' end from pg_attribute a
                  where a.attrelid = to_regclass('{{schema}}.{{InboundSchema.InboundTable}}') and a.attname = '{{InboundSchema.InboundHolderColumn}}' and not a.attisdropped)
              when exists (select 1 from unnest({0}::text[] || {1}::text[] || {2}::text[] || {4}::text[]) f where not has_function_privilege(to_regprocedure(f), 'execute'))
                then 'ungranted'
              else 'ok' end as "Value"
            """, new object[] { functions, polls, sockets, fanOut, holding })).SingleAsync(ct);
        var named = string.Join(", ", sources);
        return found switch
        {
            "missing" => InboxChecksAtStart.NotInstalled.Format(named, $"{schema}'s Levee schema has no {InboundSchema.InboundTable} or its functions (an installation from before 0.0.1-alpha.6.7)"),
            "stale" => InboxChecksAtStart.NotInstalled.Format(named, $"{schema}'s inbox is from before 0.0.1-alpha.6.9, which binds a delivery to the platform"),
            "unpartitioned" => InboxChecksAtStart.NotInstalled.Format(named, $"{schema}'s inbox is from before 0.10.0, which binds a delivery from a partition's root to the partition, any of its scopes, and hands a platform's delivery to one partition"),
            "unholding" => InboxChecksAtStart.NotInstalled.Format(named, $"{schema}'s inbox is from before 0.17.0, which binds a delivery to the holder its root's row is held by"),
            "unpolled" => InboxChecksAtStart.NotInstalled.Format(named, $"{schema}'s inbox is from before 0.9.0, which polls a vendor into it and processes a later copy of a delivery whose record didn't read"),
            "stranding" => InboxChecksAtStart.NotInstalled.Format(named, $"{schema}'s inbox is from before 0.11.0, which polls a connection again once a poll a node left running holds its lease no longer"),
            "unheld" => InboxChecksAtStart.NotInstalled.Format(named, $"{schema}'s inbox is from before 0.11.0, which holds a vendor's socket open, a term at a time"),
            "unchilded" => InboxChecksAtStart.NotInstalled.Format(named, $"{schema}'s inbox is from before 0.12.0, which keeps a cursor per child of a connection and polls a source over several roots"),
            "ungranted" => InboxChecksAtStart.NotInstalled.Format(named, $"the runtime role isn't granted {schema}.{InboundSchema.InboundTable}'s functions"),
            var drifted when drifted.StartsWith("holder:", StringComparison.Ordinal) => InboxChecksAtStart.NotInstalled.Format(named,
                $"{schema}.{InboundSchema.InboundTable}.{InboundSchema.InboundHolderColumn} is {drifted["holder:".Length..]}, where every unheld delivery's accept writes it null (0.17.0 keeps a nullable text)"),
            _ => null,
        };
    }
}

/// <summary>A vendor's deliveries read and replayed in the running operation's own transaction, held by the database to its scope.</summary>
internal sealed class PostgresInboundDeliveries(DbContext db, CurrentOperation current, IEnumerable<InboundSource> sources,
    IEnumerable<IInboundQueue> queues) : IInboundDeliveries
{
    private string Schema => db.LeveeSchemaName();

    public async Task<IReadOnlyList<InboundDeliveryView>> ListAsync(string source, DateTimeOffset since, int take, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        Running("read");
        var rows = await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select r::text as \"Value\" from {Schema}.levee_inbound_list({{0}}, {{1}}, {{2}}) r", source, since.ToUniversalTime(), take)).ToListAsync(ct);
        return [.. rows.Select(View)];
    }

    public async Task<InboundReplay> ReplayAsync(Guid delivery, CancellationToken ct)
    {
        var context = Running("replayed");
        if (!context.DeclaresWrite)
        {
            throw new InvalidOperationException(InboxChecks.ReplayFromRead.Format(context.Descriptor.Name));
        }
        var queue = queues.FirstOrDefault() ?? throw new InvalidOperationException(InboxChecks.Unsealed.Format("any"));
        var routes = JsonSerializer.Serialize(sources.ToDictionary(s => s.Name, s => s.Options.Queue, StringComparer.Ordinal));
        var replayed = await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select {Schema}.levee_inbound_replay({{0}}, {{1}}::regclass, {{2}}::jsonb) as \"Value\"", delivery, queue.Table, routes)).SingleAsync(ct);
        return replayed switch
        {
            "replayed" => InboundReplay.Replayed,
            "unfinished" => InboundReplay.Unfinished,
            "processed" => InboundReplay.Processed,
            "expired" => InboundReplay.Expired,
            _ => InboundReplay.NotFound,
        };
    }

    // The handler that's running, in its own transaction: a check decides, and a task left running acts for no call.
    private OperationContext Running(string what) =>
        AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(InboxChecks.OutsideHandler.Format(what));

    private static InboundDeliveryView View(string json)
    {
        using var document = JsonDocument.Parse(json);
        var row = document.RootElement;
        string? Text(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        DateTimeOffset? At(string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetDateTimeOffset() : null;
        return new InboundDeliveryView(row.GetProperty("id").GetGuid(), Text("source")!, Text("connection")!, Text("event_key")!,
            Text("state") switch
            {
                "processed" => InboundState.Processed,
                "failed" => InboundState.Failed,
                "refused" => InboundState.Refused,
                "rejected" => InboundState.Rejected,
                _ => InboundState.Pending,
            },
            Text("code"), row.GetProperty("attempts").GetInt32(), At("received_at")!.Value, At("last_received_at")!.Value, At("settled_at"),
            row.GetProperty("replayable").GetBoolean())
        {
            Reopened = row.TryGetProperty(InboundSchema.InboundReopenedColumn, out var reopened) ? reopened.GetInt32() : 0,
        };
    }
}
