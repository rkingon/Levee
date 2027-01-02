using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Each billed send's record and outcome, each committed in a transaction of its own on a connection beside the operation's
/// (<see cref="IUnitOfWork.BesideAsync"/>): the operation's own database and schema, whatever chose them, in a pool of its own,
/// so its rollback never takes the record and its pool, however full, never holds the record up. Written through Npgsql
/// itself, never EF's interceptable commands, under the operation's scope, and acknowledged by the writer, so a send leaves
/// only once its own record is there.
/// </summary>
internal sealed partial class PostgresBilledSendLedger(ILoggerFactory logs, IServiceProvider services) : IBilledSendLedger
{
    private readonly ILogger _log = logs.CreateLogger("Levee.Http");

    public bool RecordsOutsideOperations => false;

    public async Task<Error?> SendingAsync(BilledSendStart send, BilledFor? sentFor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sentFor);
        try
        {
            if (sentFor.Step is { } step)
            {
                return await StepSendingAsync(send, sentFor, step, ct);
            }
            var (beside, schema, target) = await BesideAsync(sentFor, send, ct);
            var connection = (NpgsqlConnection)beside;
            await using (connection)
            {
                await connection.OpenAsync(ct);
                await using var tx = await connection.BeginTransactionAsync(ct);
                await ScopeAsync(connection, tx, sentFor.Scope, target, ct);
                await BeginAsync(send, sentFor, schema, connection, tx, ct);
                await tx.CommitAsync(ct);
                return null;
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && (e is NpgsqlException { IsTransient: true } or (NpgsqlException and not PostgresException)
            or CommitUnconfirmedException))
        {
            // Unreached, or out of connections: nothing was sent, and trying again may help. One whose COMMIT went unanswered may
            // have committed, and then reads as unknown, never as sent.
            return Error.Unavailable(LeveeErrors.StoreUnavailable, $"{send.Provider} {send.Action}'s billed send couldn't be recorded, so it wasn't sent; try again.");
        }
    }

    /// <summary>
    /// A long step's send's record, where no operation's unit is open to record beside: in a short unit of its own as the step's
    /// process's caller, where it's held, which first holds itself to the step's run (its attempt's lock, a held socket's claim)
    /// as every write of the run does, and writes the record in that same transaction, so a run a rescuer has taken records
    /// nothing. The connection its outcome is closed through is reached first, so a send that couldn't be closed never leaves.
    /// </summary>
    private async Task<Error?> StepSendingAsync(BilledSendStart send, BilledFor sentFor, LongStep step, CancellationToken ct)
    {
        var what = $"{send.Provider} {send.Action}'s billed send";
        var scope = Dispatcher.HandoverScope(what, step.Caller, step.Scope);
        if (!scope.IsSuccess)
        {
            return scope.Error;
        }
        var recorded = await services.GetRequiredService<Dispatcher>().InUnitOrRefusedAsync(scope.Value, step.Caller, what, async (unit, unitServices, t) =>
        {
            await step.Run.Enlist(unitServices, t);
            var beside = await unit.BesideAsync(t);
            var closing = (NpgsqlConnection)beside.Connection;
            try
            {
                await closing.OpenAsync(t);
                await using (var check = await closing.BeginTransactionAsync(t))
                {
                    await ScopeAsync(closing, check, scope.Value, beside.Target, t);
                }
                await closing.CloseAsync();
                var (connection, tx) = unitServices.GetRequiredService<IAmbientTransaction>().Current
                    ?? throw new InvalidOperationException($"{what} has no transaction to be recorded in.");
                await BeginAsync(send, sentFor, beside.Schema, (NpgsqlConnection)connection, (NpgsqlTransaction)tx, t);
                // Recorded while the run's hold is: only a step still running is authorized to send.
                t.ThrowIfCancellationRequested();
                return beside;
            }
            catch
            {
                await closing.DisposeAsync();
                throw;
            }
        }, ct);
        if (!recorded.IsSuccess)
        {
            return recorded.Error;
        }
        sentFor.Held = recorded.Value;
        return null;
    }

    /// <summary>The record, acknowledged by its writer: a job's run's names its job, which the job's end reads.</summary>
    private static async Task BeginAsync(BilledSendStart send, BilledFor sentFor, string schema, NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct)
    {
        var job = sentFor.Job;
        await using var begin = new NpgsqlCommand(job is null
            ? $"select {schema}.levee_billed_send_begin($1, $2, $3, $4, $5, $6, $7, $8, $9)"
            : $"select {schema}.levee_billed_send_begin($1, $2, $3, $4, $5, $6, $7, $8, $9, $10::regclass, $11)", connection, tx)
        {
            Parameters =
            {
                new() { Value = send.Id }, new() { Value = (object?)sentFor.Scope.LedgerKey ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
                new() { Value = sentFor.Principal.Subject }, new() { Value = sentFor.Operation }, new() { Value = send.Provider }, new() { Value = send.Action },
                new() { Value = (object?)send.Connection ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
                new() { Value = (object?)send.RetryOf ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid },
                new() { Value = (object?)send.Origin ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
            },
        };
        if (job is not null)
        {
            begin.Parameters.Add(new() { Value = job.Table });
            begin.Parameters.Add(new() { Value = job.Id });
        }
        if (await begin.ExecuteScalarAsync(ct) is not Guid recorded || recorded != send.Id)
        {
            throw new InvalidOperationException(BilledSendChecks.Unacknowledged.Format(send.Provider, send.Action, send.Id));
        }
    }

    public async Task SentAsync(Guid id, BilledSendEnd end, BilledFor? sentFor)
    {
        try
        {
            // A long step's is closed where its record was checked to be reachable, with no unit, so no caller's membership, of its own.
            var (beside, schema, target) = sentFor?.Held ?? await BesideAsync(sentFor, null, CancellationToken.None);
            var connection = (NpgsqlConnection)beside;
            await using (connection)
            {
                // The caller's cancellation doesn't reach it: a send cancelled mid-wire is the one whose outcome matters most.
                await connection.OpenAsync(CancellationToken.None);
                await using var tx = await connection.BeginTransactionAsync(CancellationToken.None);
                await ScopeAsync(connection, tx, sentFor!.Scope, target, CancellationToken.None);
                await using var close = new NpgsqlCommand($"select {schema}.levee_billed_send_end($1, $2, $3, $4, $5, $6)", connection, tx)
                {
                    Parameters =
                    {
                        new() { Value = id }, new() { Value = Outcome(end.Outcome) },
                        new() { Value = (object?)end.Status ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer },
                        new() { Value = (object?)end.Failure ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
                        new() { Value = end.MayHaveReached }, new() { Value = end.Attempts },
                    },
                };
                var closed = await close.ExecuteScalarAsync(CancellationToken.None) is true;
                await tx.CommitAsync(CancellationToken.None);
                if (!closed)
                {
                    Tell(() => LogNotClosed(_log, id, sentFor.Operation));
                }
            }
        }
        catch (Exception e)
        {
            Tell(() => LogOutcomeLost(_log, e, id, sentFor?.Operation ?? "(none)"));
        }
    }

    private static Task<Beside> BesideAsync(BilledFor? sentFor, BilledSendStart? send, CancellationToken ct) =>
        (sentFor?.Call as OperationContext)?.Unit?.BesideAsync(ct)
            ?? throw new InvalidOperationException(BilledSendChecks.NoUnit.Format(send?.Provider ?? "A provider", send?.Action ?? "billed send", sentFor?.Operation ?? "(none)"));

    /// <summary>
    /// The send's scope for the transaction, once the connection is held to resolve where the operation's own does: the same
    /// server (address, port, start), database, role and search path, which the operation's isolation check passed.
    /// </summary>
    internal static async Task ScopeAsync(NpgsqlConnection connection, NpgsqlTransaction tx, WorkScope scope, object operations, CancellationToken ct,
        Func<string, string>? elsewhere = null, int besideOf = 0)
    {
        await using var set = new NpgsqlCommand("""
            select inet_server_addr()::text, inet_server_port()::text, extract(epoch from pg_postmaster_start_time())::text, current_database()::text, current_user::text,
              current_setting('search_path')
            from (select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true),
              set_config('levee.holder', $3, true), set_config('levee.holders', $4, true), set_config('levee.beside_of', $5, true)) as scoped
            """, connection, tx)
        {
            Parameters =
            {
                new() { Value = scope.Key ?? "" }, new() { Value = scope.Platform ? "on" : "off" },
                new() { Value = scope.Holder ?? "" }, new() { Value = scope.EveryHolder ? "any" : "" },
                new() { Value = besideOf == 0 ? "" : besideOf.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            },
        };
        await using var read = await set.ExecuteReaderAsync(ct);
        await read.ReadAsync(ct);
        string? Text(int column) => read.IsDBNull(column) ? null : read.GetString(column);
        var here = new IsolationTarget(Text(0), Text(1), Text(2)!, Text(3)!, Text(4)!, Text(5)!);
        var theirs = (IsolationTarget)operations;
        // The server's start as an instant (its epoch), never as text, which follows the session's TimeZone and DateStyle.
        var differs = new (string Field, string? Here, string? Theirs)[]
            {
                ("server", $"{here.Address}:{here.Port}", $"{theirs.Address}:{theirs.Port}"), ("server's start", here.Started, theirs.Started),
                ("database", here.Database, theirs.Database), ("role", here.Role, theirs.Role), ("search path", here.SearchPath, theirs.SearchPath),
            }
            .Where(f => !string.Equals(f.Here, f.Theirs, StringComparison.Ordinal)).ToList();
        if (differs.Count > 0)
        {
            var found = string.Join("; ", differs.Select(f => $"its {f.Field} is {f.Here}, not {f.Theirs}"));
            throw new InvalidOperationException(elsewhere?.Invoke(found) ?? BilledSendChecks.Elsewhere.Format(found));
        }
    }

    private static string Outcome(BilledOutcome outcome) => outcome switch
    {
        BilledOutcome.Answered => "answered",
        BilledOutcome.Unsent => "unsent",
        _ => "failed",
    };

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "A log line never fails the send it tells of.")]
    private static void Tell(Action tell)
    {
        try
        {
            tell();
        }
        catch (Exception)
        {
            // Lost: the vendor's answer stands.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billed send {Send}'s outcome wasn't recorded (operation {Operation}): it reads as unknown, as if it may have reached the vendor")]
    private static partial void LogOutcomeLost(ILogger logger, Exception exception, Guid send, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billed send {Send}'s outcome closed no record (operation {Operation}): it isn't this scope's, or was closed already")]
    private static partial void LogNotClosed(ILogger logger, Guid send, string operation);
}

/// <summary>The billed sends, read in the operation's own transaction, so row-level security holds them to its scope.</summary>
internal sealed class PostgresBilledSends<TContext>(TContext db, CurrentOperation current) : IBilledSends
    where TContext : DbContext
{
    public async Task<IReadOnlyList<BilledSend>> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var schema = db.LeveeSchemaName();
        // The operation's, as its admissions and its handler both see it: set before either runs.
        var context = current.Context ?? throw new InvalidOperationException(BilledSendChecks.ReadOutsideOperation.Format());
        var scope = context.Scope;
        // A send's record commits apart from any write, so no generation covers it, and nothing keeps what this answers.
        context.ReadsBeyondEveryPartition();
        // Row-level security holds the read to its scope; the scope named again is what lets (scope, at) serve a tenant's
        // range rather than every scope's rows filtered. A platform's read is every scope's, served by (at, id).
        var scoped = scope.Platform ? "" : "and scope = {2}";
        // Npgsql writes a timestamptz only from UTC.
        var rows = await db.Database.SqlQuery<BilledSendRows.Row>(FormattableStringFactory.Create($$"""
            select {{BilledSendRows.Columns}}
            from {{schema}}.{{LeveeSchema.BilledSendTable}}
            where at >= {0} and at < {1} {{scoped}}
            order by at, id
            """, from.ToUniversalTime(), to.ToUniversalTime(), scope.Key ?? "")).ToListAsync(ct);
        return [.. rows.Select(r => r.Send())];
    }
}

/// <summary>A billed send's record as it's read back: <see cref="IBilledSends"/>'s, and Levee.Testing's of a scope's.</summary>
internal static class BilledSendRows
{
    public const string Columns = """
        id as "Id", at as "At", provider as "Provider", action as "Action", operation as "Operation", subject as "Subject",
          outcome as "Outcome", status as "Status", failure as "Failure", may_have_reached as "MayHaveReached", connection as "Connection", retry_of as "RetryOf",
          origin as "Origin",
          (extract(epoch from ended_at - at) * 1000)::bigint as "ElapsedMs"
        """;

    internal sealed record Row(Guid Id, DateTimeOffset At, string Provider, string Action, string Operation, string Subject, string? Outcome, int? Status,
        string? Failure, bool? MayHaveReached, string? Connection, Guid? RetryOf, string? Origin, long? ElapsedMs)
    {
        public BilledSend Send() => new(Id, At, Provider, Action, Operation, Subject,
            Outcome switch { "answered" => BilledOutcome.Answered, "failed" => BilledOutcome.Failed, "unsent" => BilledOutcome.Unsent, _ => BilledOutcome.Unknown },
            Status, Failure, Outcome is null || (MayHaveReached ?? true), ElapsedMs is { } ms ? TimeSpan.FromMilliseconds(ms) : null)
        {
            Connection = Connection, RetryOf = RetryOf, Origin = Origin,
        };
    }
}

internal static class BilledSendChecks
{
    public static readonly StartupCheck Overgranted = new("Vendor calls",
        "{0} billed, and the runtime role may write {1} past its writers (insert, update, delete or truncate), so a send's record could be forged, changed or removed. "
        + "Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to its read of it.");

    public static readonly RunTimeCheck ReadOutsideOperation = new("Vendor calls",
        "IBilledSends is read outside any operation (its handler or an admission's check), where no scope holds what it reads: an admission's ListsAsync is no operation's. "
        + "Fix: read it in an operation's handler, or an IAdmission's AdmitAsync of it: a tenant's reads its own sends, a platform operation's every scope's.");

    public static readonly RunTimeCheck Elsewhere = new("Vendor calls",
        "A billed send's record would be written somewhere else than the operation's own transaction is ({0}): the record goes where the operation's data is, so nothing is sent. "
        + "Fix: name the app's host, database, role and search path in its connection string, not a physical connection initializer or a list of hosts, so a connection made from it reaches what the operation's does.");

    public static readonly RunTimeCheck Unacknowledged = new("Vendor calls",
        "{0} {1}'s record, send {2}, wasn't acknowledged by the database, so it isn't sent: something between Levee and its writer answered for it. "
        + "Fix: let nothing intercept Levee's billed-send writer (levee_billed_send_begin), and run Levee's schema and grants as released.");

    public static readonly RunTimeCheck NoUnit = new("Vendor calls",
        "{0} {1} is billed, and was sent from {2}'s handler, which runs in no unit of work Levee records beside (a subscription's). "
        + "Fix: send it from an operation's handler: a subscription reads, and a lookup it needs is an operation it sends.");

    public static readonly StartupCheck NotInstalled = new("Vendor calls",
        "{0} billed, and {1}: each billed send is recorded there before it's sent, so the app doesn't start. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.");

    /// <summary>What the runtime role, in its own transaction, finds of the record's table and writers: null when they're there and its own.</summary>
    public static async Task<string?> MissingAsync(DbContext db, IEnumerable<BilledActions> billed, CancellationToken ct)
    {
        var actions = billed.SelectMany(b => b.Actions.Select(a => $"{b.Provider} {a}")).Order(StringComparer.Ordinal).ToList();
        if (actions.Count == 0)
        {
            return null;
        }
        var schema = db.LeveeSchemaName();
        var (begin, end) = ($"{schema}.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text)", $"{schema}.levee_billed_send_end(uuid, text, integer, text, boolean, integer)");
        // A job's writer, made by the same upgrade as the begin: a send from a job's run is recorded by it.
        var job = LeveeSchema.JobBilledSendFunctions(schema)[0];
        var found = await db.Database.SqlQuery<string>(FormattableStringFactory.Create($$"""
            select case
              when to_regclass('{{schema}}.{{LeveeSchema.BilledSendTable}}') is null or to_regprocedure('{{begin}}') is null or to_regprocedure('{{end}}') is null
                or to_regprocedure('{{job}}') is null
                then 'missing'
              when not (has_table_privilege(to_regclass('{{schema}}.{{LeveeSchema.BilledSendTable}}'), 'select')
                and has_function_privilege(to_regprocedure('{{begin}}'), 'execute') and has_function_privilege(to_regprocedure('{{end}}'), 'execute')
                and has_function_privilege(to_regprocedure('{{job}}'), 'execute'))
                then 'ungranted'
              -- Written only through its writers: a grant of more (an earlier release's grants, read as an app table's) writes past them.
              -- A column's grant writes past them too: an update of one outcome's column rewrites a closed send.
              when has_table_privilege(to_regclass('{{schema}}.{{LeveeSchema.BilledSendTable}}'), 'insert, update, delete, truncate, references, trigger')
                or has_any_column_privilege(to_regclass('{{schema}}.{{LeveeSchema.BilledSendTable}}'), 'insert, update, references')
                then 'excess'
              else 'ok' end as "Value"
            """)).SingleAsync(ct);
        var named = actions.Count == 1 ? $"{actions[0]} is" : $"{string.Join(", ", actions)} are";
        return found switch
        {
            "missing" => BilledSendChecks.NotInstalled.Format(named, $"{schema}'s Levee schema has no {LeveeSchema.BilledSendTable} or its writers as this release writes them (an installation from before 0.10.0)"),
            "ungranted" => BilledSendChecks.NotInstalled.Format(named, $"the runtime role isn't granted {schema}.{LeveeSchema.BilledSendTable}'s read and its writers"),
            "excess" => BilledSendChecks.Overgranted.Format(named, $"{schema}.{LeveeSchema.BilledSendTable}"),
            _ => null,
        };
    }
}

/// <summary>
/// A job's mark that its run handed an unbilled send that changes a vendor over, committed beside the run's unit as a billed
/// send's record is, before the send leaves: as Levee's bookkeeping of ends, held to the run's attempt and the caller it runs as.
/// </summary>
internal sealed class PostgresJobReach : IJobReach
{
    public async Task ReachAsync(OperationContext call, JobLink job, CancellationToken ct)
    {
        var (beside, schema, target) = await (call.Unit?.BesideAsync(ct)
            ?? throw new InvalidOperationException($"{call.Descriptor.Name} sends from a job's run with no unit of work to mark its job beside."));
        var connection = (NpgsqlConnection)beside;
        await using (connection)
        {
            await connection.OpenAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            await PostgresBilledSendLedger.ScopeAsync(connection, tx, call.Scope, target, ct);
            var caller = Enqueuer.Of(call.Principal);
            await using var mark = new NpgsqlCommand($"""
                select {schema}.levee_job_end_reach($5::regclass, $6, $7)
                from (select set_config('levee.subject', $1, true), set_config('levee.system', $2, true), set_config('levee.caller_scope', $3, true),
                  set_config('levee.job_end', $4, true), set_config('levee.caller_holder', $8, true)) as caller
                """, connection, tx)
            {
                Parameters =
                {
                    new() { Value = caller.Subject }, new() { Value = caller.System ? "on" : "off" }, new() { Value = caller.Scope ?? "" },
                    new() { Value = LeveeSchema.OwnJobEnds }, new() { Value = job.Table }, new() { Value = job.Id }, new() { Value = job.Attempted!.Value.ToUniversalTime() },
                    new() { Value = caller.Holder ?? "" },
                },
            };
            try
            {
                await mark.ExecuteNonQueryAsync(ct);
            }
            catch (PostgresException superseded) when (superseded.SqlState == "LVJ01")
            {
                throw new AttemptSuperseded(superseded);
            }
            await tx.CommitAsync(ct);
        }
    }
}
