using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// The once markers, each claim, hand-off and end committed in a transaction of its own beside the operation's
/// (<see cref="IUnitOfWork.BesideAsync"/>), as a billed send's record is: so the operation's rollback never takes one, and
/// one commits before anything of its effect leaves. The platform's settlement and its read are in the operation's own
/// transaction instead, audited and held to its scope.
/// </summary>
internal sealed partial class PostgresOnceLedger(ILoggerFactory logs) : IOnceLedger
{
    private readonly ILogger _log = logs.CreateLogger("Levee.EntityFrameworkCore");

    public async Task<OnceClaim> ClaimAsync(OnceStart start, OperationContext call, CancellationToken ct)
    {
        var job = call.Job;
        using var answer = await BesideAsync(call, $"levee_once_claim($1, $2, $3, $4, $5, $6, {(job is null ? "null, null" : "$7::regclass, $8")})",
            [
                Text(call.Scope.LedgerKey), new() { Value = start.Effect }, new() { Value = start.Key }, Text(start.Connection), Text(start.Origin),
                new() { Value = start.Lease }, .. job is null ? (NpgsqlParameter[])[] : [new() { Value = job.Table }, new() { Value = job.Id }],
            ], ct) is string json ? JsonDocument.Parse(json) : throw new InvalidOperationException("levee_once_claim answered nothing.");
        var found = answer.RootElement;
        string? Read(string name) => found.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return new OnceClaim(
            Read("found") switch
            {
                "claimed" => OnceFound.Claimed,
                "landed" => OnceFound.Landed,
                "in_flight" => OnceFound.InFlight,
                "reconcile" => OnceFound.Reconcile,
                var other => throw new InvalidOperationException($"levee_once_claim answered {other}, which isn't how a marker is found."),
            },
            Guid.Parse(Read("id")!), Read("claim") is { } claim ? Guid.Parse(claim) : null, found.GetProperty("turn").GetInt64(), Read("connection"), Read("origin"));
    }

    public async Task<bool> HandAsync(OnceHeld held, TimeSpan lease, TimeSpan wait, OperationContext call, CancellationToken ct) =>
        await BesideAsync(call, "levee_once_hand($1, $2, $3, $4)",
            [new() { Value = held.Id }, new() { Value = held.Claim }, new() { Value = lease }, new() { Value = wait }], ct) is true;

    public async Task<OnceHeld?> ReclaimAsync(OnceClaim found, TimeSpan lease, OperationContext call, CancellationToken ct)
    {
        var job = call.Job;
        return await BesideAsync(call, $"levee_once_reclaim($1, $2, $3, {(job is null ? "null, null" : "$4::regclass, $5")})",
            [
                new() { Value = found.Id }, new() { Value = found.Turn }, new() { Value = lease },
                .. job is null ? (NpgsqlParameter[])[] : [new() { Value = job.Table }, new() { Value = job.Id }],
            ], ct) is Guid claim ? new OnceHeld(found.Id, claim) : null;
    }

    public async Task EndAsync(Guid marker, Guid? claim, OnceState state, OperationContext call)
    {
        try
        {
            // The caller's cancellation doesn't reach it: an effect cut off mid-act is the one whose end matters most.
            if (await BesideAsync(call, "levee_once_end($1, $2, $3)",
                [new() { Value = marker }, new() { Value = (object?)claim ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid }, new() { Value = Name(state) }],
                CancellationToken.None) is not true)
            {
                Tell(() => LogNotEnded(_log, marker, Name(state), call.Descriptor.Name));
            }
        }
        catch (Exception e)
        {
            Tell(() => LogEndLost(_log, e, marker, Name(state), call.Descriptor.Name));
        }
    }

    public async Task<IReadOnlyList<PendingEffect>> PendingAsync(OperationContext call, CancellationToken ct)
    {
        var db = Own(call);
        var rows = await db.Database.SqlQuery<Pending>(FormattableStringFactory.Create($"""
            select id as "Id", scope as "Scope", effect as "Effect", key as "Key", at as "At"
            from {db.LeveeSchemaName()}.{LeveeSchema.OnceTable} where state = 'pending' order by at, id
            """)).ToListAsync(ct);
        return [.. rows.Select(r => new PendingEffect(r.Id, r.Scope, r.Effect, r.Key, r.At))];
    }

    public async Task<bool> SettleAsync(Guid marker, bool landed, OperationContext call, CancellationToken ct)
    {
        var db = Own(call);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {db.LeveeSchemaName()}.levee_once_settle({{0}}, {{1}}) as \"Value\"", marker, landed)).SingleAsync(ct);
    }

    internal sealed record Pending(Guid Id, string? Scope, string Effect, string Key, DateTimeOffset At);

    /// <summary>The operation's own context, whose transaction the platform's settlement is written in.</summary>
    private static DbContext Own(OperationContext call) =>
        (call.Unit as PostgresUnitOfWork)?.Context ?? throw new InvalidOperationException(OnceChecks.NoUnit.Format(call.Descriptor.Name));

    /// <summary>One writer's answer, committed in a transaction of its own under the operation's scope, beside its own.</summary>
    private static async Task<object?> BesideAsync(OperationContext call, string writer, NpgsqlParameter[] parameters, CancellationToken ct)
    {
        var (beside, schema, target) = await (call.Unit?.BesideAsync(ct) ?? throw new InvalidOperationException(OnceChecks.NoUnit.Format(call.Descriptor.Name)));
        await using var connection = (NpgsqlConnection)beside;
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await PostgresBilledSendLedger.ScopeAsync(connection, tx, call.Scope, target, ct);
        await using var command = new NpgsqlCommand($"select {schema}.{writer}", connection, tx);
        command.Parameters.AddRange(parameters);
        var answer = await command.ExecuteScalarAsync(ct);
        await tx.CommitAsync(ct);
        return answer is DBNull ? null : answer;
    }

    private static NpgsqlParameter Text(string? value) => new() { Value = (object?)value ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text };

    private static string Name(OnceState state) => state switch
    {
        OnceState.Landed => "landed",
        OnceState.Unsent => "unsent",
        _ => "pending",
    };

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "A log line never fails the effect it tells of.")]
    private static void Tell(Action tell)
    {
        try
        {
            tell();
        }
        catch (Exception)
        {
            // Lost: the effect's answer stands.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Once marker {Marker}'s end ({State}) wasn't recorded (operation {Operation}): it stays pending, for a later run's read")]
    private static partial void LogEndLost(ILogger logger, Exception exception, Guid marker, string state, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Once marker {Marker}'s end ({State}) ended nothing (operation {Operation}): its claim was lost, and the run that holds it now records its end")]
    private static partial void LogNotEnded(ILogger logger, Guid marker, string state, string operation);
}

internal static class OnceChecks
{
    public static readonly RunTimeCheck NoUnit = new("Jobs",
        "{0} did something once from where no unit of work keeps its marker beside it (a subscription's). "
        + "Fix: do it from an operation's handler, declared Effects.External.");

    public static readonly StartupCheck NotInstalled = new("Jobs",
        "{0} done once, and {1}: each marker is kept there before its effect is done, so the app doesn't start. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.");

    public static readonly StartupCheck Overgranted = new("Jobs",
        "The runtime role may write {0} past its writers (insert, update, delete or truncate), so a marker could be forged, settled or removed. "
        + "Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to its read of it.");

    /// <summary>
    /// What the runtime role, in its own transaction, finds of the markers' table and writers: null when they're there and its
    /// own. Missing or ungranted refuses only a Host that declares an action done once; a role granted past the writers
    /// refuses every Host, since any handler may do an effect once.
    /// </summary>
    public static async Task<string?> MissingAsync(DbContext db, IEnumerable<OnceActions> declared, CancellationToken ct)
    {
        var actions = declared.SelectMany(o => o.Actions.Select(a => $"{o.Provider} {a}")).Order(StringComparer.Ordinal).ToList();
        var schema = db.LeveeSchemaName();
        var table = $"{schema}.{LeveeSchema.OnceTable}";
        var writers = string.Join(" and ", LeveeSchema.OnceFunctions(schema).Select(f => $"has_function_privilege(to_regprocedure('{f}'), 'execute')"));
        var found = await db.Database.SqlQuery<string>(FormattableStringFactory.Create($$"""
            select case
              when to_regclass('{{table}}') is null or {{string.Join(" or ", LeveeSchema.OnceFunctions(schema).Select(f => $"to_regprocedure('{f}') is null"))}}
                then 'missing'
              -- Written only through its writers: a grant of more writes past them, a column's included.
              when has_table_privilege(to_regclass('{{table}}'), 'insert, update, delete, truncate, references, trigger')
                or has_any_column_privilege(to_regclass('{{table}}'), 'insert, update, references')
                then 'excess'
              when not (has_table_privilege(to_regclass('{{table}}'), 'select') and {{writers}}) then 'ungranted'
              else 'ok' end as "Value"
            """)).SingleAsync(ct);
        var named = actions.Count == 1 ? $"{actions[0]} is" : $"{string.Join(", ", actions)} are";
        return (found, actions.Count) switch
        {
            ("excess", _) => OnceChecks.Overgranted.Format(table),
            ("missing", > 0) => OnceChecks.NotInstalled.Format(named, $"{schema}'s Levee schema has no {LeveeSchema.OnceTable} or its writers as this release writes them (an installation from before 0.9.0)"),
            ("ungranted", > 0) => OnceChecks.NotInstalled.Format(named, $"the runtime role isn't granted {table}'s read and its writers"),
            _ => null,
        };
    }
}
