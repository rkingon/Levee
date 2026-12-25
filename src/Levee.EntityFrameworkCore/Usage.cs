using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Each recorded meter's report, committed in a transaction of its own: beside an operation's, on a connection of its own
/// (<see cref="IUnitOfWork.BesideAsync"/>), so its rollback never takes the report; or, for a step's, in a short unit of its own
/// as the process's caller, held to its run first, so a run a rescuer has taken records nothing. Written through Npgsql itself,
/// never EF's interceptable commands, and acknowledged by its writer. Tried again under its one id where its commit can't be
/// confirmed, which the writer answers as the row it is.
/// </summary>
internal sealed class PostgresUsageLedger(IServiceProvider services, TimeProvider time) : IUsageLedger
{
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(250)];

    public async Task<Result<Unit>> RecordAsync(UsageEntry entry, UsageFor recordedFor, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (recordedFor.Run is { } run)
                {
                    var written = await StepAsync(entry, recordedFor, run, ct);
                    if (!written.IsSuccess)
                    {
                        return written.Error;
                    }
                }
                else
                {
                    await BesideAsync(entry, recordedFor, ct);
                }
                return Unit.Value;
            }
            catch (Exception e) when (!ct.IsCancellationRequested && Unconfirmed(e))
            {
                if (attempt == Backoff.Length)
                {
                    return Error.Unavailable(LeveeErrors.StoreUnavailable,
                        $"The meter {entry.Meter}'s report {entry.Id} couldn't be confirmed recorded (it may have been): the vendor's usage is spent, and reporting it again is another report.");
                }
                await Task.Delay(Backoff[attempt], time, ct);
            }
        }
    }

    /// <summary>Unreached, out of connections, or a COMMIT whose answer was lost: tried again under the same id.</summary>
    private static bool Unconfirmed(Exception e) =>
        e is NpgsqlException { IsTransient: true } or (NpgsqlException and not PostgresException) or CommitUnconfirmedException;

    private static async Task BesideAsync(UsageEntry entry, UsageFor recordedFor, CancellationToken ct)
    {
        var unit = (recordedFor.Call as OperationContext)?.Unit
            ?? throw new InvalidOperationException(UsageChecks.NoUnit.Format(entry.Meter, recordedFor));
        var (beside, schema, target) = await unit.BesideAsync(ct);
        var connection = (NpgsqlConnection)beside;
        await using (connection)
        {
            await connection.OpenAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            await PostgresBilledSendLedger.ScopeAsync(connection, tx, recordedFor.Scope, target, ct, found => UsageChecks.Elsewhere.Format(found));
            await WriteAsync(entry, recordedFor, schema, connection, tx, ct);
            await tx.CommitAsync(ct);
        }
    }

    /// <summary>
    /// A step's report, where no operation's unit is open to record beside: in a unit of its own as the process's caller, where
    /// it's held, whose first act is the run's hold, written while that hold is, and ended with the step that reports it.
    /// </summary>
    private async Task<Result<Unit>> StepAsync(UsageEntry entry, UsageFor recordedFor, ProcessRun run, CancellationToken ct)
    {
        var what = $"the meter {entry.Meter}'s report";
        var scope = Dispatcher.HandoverScope(what, recordedFor.Principal, recordedFor.Long?.Scope ?? recordedFor.Step?.Scope);
        if (!scope.IsSuccess)
        {
            return scope.Error;
        }
        using var linked = recordedFor.Long is { } step ? CancellationTokenSource.CreateLinkedTokenSource(ct, step.Live) : null;
        var token = linked?.Token ?? ct;
        var recorded = await services.GetRequiredService<Dispatcher>().InUnitOrRefusedAsync(scope.Value, recordedFor.Principal, what, async (unit, unitServices, t) =>
        {
            await run.Enlist(unitServices, t);
            var (connection, tx) = unitServices.GetRequiredService<IAmbientTransaction>().Current
                ?? throw new InvalidOperationException($"{what} has no transaction to be recorded in.");
            // Its schema alone, as the unit's own data source names it: the write is this transaction's.
            var beside = await unit.BesideAsync(t);
            await beside.Connection.DisposeAsync();
            await WriteAsync(entry, recordedFor, beside.Schema, (NpgsqlConnection)connection, (NpgsqlTransaction)tx, t);
            // Written while the run's hold is: only a step still running reports.
            t.ThrowIfCancellationRequested();
            return Unit.Value;
        }, token);
        return recorded.IsSuccess ? Unit.Value : recorded.Error;
    }

    private static async Task WriteAsync(UsageEntry entry, UsageFor recordedFor, string schema, NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var write = new NpgsqlCommand($"select {schema}.levee_usage_record($1, $2, $3, $4, $5, $6, $7, $8, $9)", connection, tx)
        {
            Parameters =
            {
                new() { Value = entry.Id }, new() { Value = (object?)recordedFor.Scope.LedgerKey ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
                new() { Value = recordedFor.Principal.Subject }, new() { Value = recordedFor.SubjectKind }, new() { Value = recordedFor.Caller.Operation },
                new() { Value = recordedFor.Entry }, new() { Value = entry.Meter },
                new() { Value = entry.Unit }, new() { Value = entry.Quantity, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Numeric },
            },
        };
        if (await write.ExecuteScalarAsync(ct) is not Guid recorded || recorded != entry.Id)
        {
            throw new InvalidOperationException(UsageChecks.Unacknowledged.Format(entry.Meter, entry.Id));
        }
    }
}

/// <summary>The recorded reports, read in the operation's own transaction, so row-level security holds them to its scope and holder.</summary>
internal sealed class PostgresUsageRecords<TContext>(TContext db, CurrentOperation current) : IUsageRecords
    where TContext : DbContext
{
    public async Task<IReadOnlyList<UsageRecord>> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var (schema, scoped, key) = Read();
        var rows = await db.Database.SqlQuery<RecordRow>(FormattableStringFactory.Create($$"""
            select id as "Id", at as "At", scope as "Scope", {{Held}} as "Holder", meter as "Meter", unit as "Unit", quantity as "Quantity",
              operation as "Operation", entry as "Entry", subject as "Subject", subject_kind as "SubjectKind"
            from {{schema}}.{{LeveeSchema.UsageTable}}
            where at >= {0} and at < {1} {{scoped}}
            order by at, id
            """, from.ToUniversalTime(), to.ToUniversalTime(), key)).ToListAsync(ct);
        return [.. rows.Select(r => new UsageRecord(r.Id, r.At, r.Scope, r.Holder, r.Meter, r.Unit, r.Quantity, r.Operation, r.Entry, r.Subject, r.SubjectKind))];
    }

    public Task<IReadOnlyList<UsageTotal>> TotalsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => TotalsAsync(from, to, "null::text", ct);

    public Task<IReadOnlyList<UsageTotal>> TotalsByHolderAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => TotalsAsync(from, to, Held, ct);

    private async Task<IReadOnlyList<UsageTotal>> TotalsAsync(DateTimeOffset from, DateTimeOffset to, string holder, CancellationToken ct)
    {
        var (schema, scoped, key) = Read();
        // Summed exactly, as numeric; a sum a decimal can't hold exactly is refused, never rounded.
        var rows = await db.Database.SqlQuery<TotalRow>(FormattableStringFactory.Create($$"""
            select scope as "Scope", {{holder}} as "Holder", meter as "Meter", unit as "Unit", sum(quantity)::text as "Quantity", count(*) as "Records"
            from {{schema}}.{{LeveeSchema.UsageTable}}
            where at >= {0} and at < {1} {{scoped}}
            group by 1, 2, meter, unit
            order by 1 nulls first, 2 nulls first, meter, unit
            """, from.ToUniversalTime(), to.ToUniversalTime(), key)).ToListAsync(ct);
        return [.. rows.Select(r => new UsageTotal(r.Scope, r.Holder, r.Meter, r.Unit, Exact(r), r.Records))];
    }

    /// <summary>The holder a report's call held, as a product event names it: none where it reached every holder's rows.</summary>
    private const string Held = "case when every_holder then null else holder end";

    private (string Schema, string Scoped, string Key) Read()
    {
        var context = current.Context ?? throw new InvalidOperationException(UsageReadChecks.OutsideOperation.Format());
        // A report commits apart from any write, so no generation covers it, and nothing keeps what this answers.
        context.ReadsBeyondEveryPartition();
        // Row-level security holds the read; the scope named again is what lets (scope, at) serve a tenant's range.
        return (db.LeveeSchemaName(), context.Scope.Platform ? "" : "and scope = {2}", context.Scope.Key ?? "");
    }

    private static decimal Exact(TotalRow row) =>
        decimal.TryParse(row.Quantity, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var sum)
            && sum.ToString(System.Globalization.CultureInfo.InvariantCulture) is var written && Same(written, row.Quantity)
            ? sum
            : throw new InvalidOperationException(UsageReadChecks.Inexact.Format(row.Meter, row.Scope ?? "the platform's", row.Quantity));

    /// <summary>Whether two decimal texts are one number: what's past the last significant digit of either is zeros.</summary>
    private static bool Same(string a, string b) => Trimmed(a) == Trimmed(b);

    private static string Trimmed(string text) => text.Contains('.', StringComparison.Ordinal) ? text.TrimEnd('0').TrimEnd('.') : text;

    internal sealed record RecordRow(Guid Id, DateTimeOffset At, string? Scope, string? Holder, string Meter, string Unit, decimal Quantity, string Operation,
        string Entry, string Subject, string SubjectKind);

    internal sealed record TotalRow(string? Scope, string? Holder, string Meter, string Unit, string Quantity, long Records);
}

internal static class UsageReadChecks
{
    public static readonly RunTimeCheck OutsideOperation = new("Metered usage",
        "IUsageRecords is read outside any operation (its handler or an admission's check), where no scope holds what it reads. "
        + "Fix: read it in an operation's handler, or an IAdmission's AdmitAsync of it: a tenant's reads its own reports, a platform operation's every scope's.");

    public static readonly RunTimeCheck Inexact = new("Metered usage",
        "The meter {0}'s reports in {1} sum to {2}, which a decimal can't hold exactly, so no total is answered rather than a rounded one. "
        + "Fix: read the reports (IUsageRecords.ListAsync) over a shorter range, and sum them where the app keeps its own precision.");

    public static readonly StartupCheck NotInstalled = new("Metered usage",
        "{0} recorded, and {1}: each report is recorded there, so the app doesn't start. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (a new migration whose Up is migrationBuilder.UpgradeLeveeSchema()), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.");

    public static readonly StartupCheck Overgranted = new("Metered usage",
        "{0} recorded, and the runtime role may write {1} past its writer (insert, update, delete or truncate), so a report could be forged, changed or removed. "
        + "Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to its read of it.");

    /// <summary>What the runtime role, in its own transaction, finds of the reports' table and writer: null when they're there and its own.</summary>
    public static async Task<string?> MissingAsync(DbContext db, IEnumerable<MeterDeclaration> meters, CancellationToken ct)
    {
        var recorded = meters.Where(m => m.Recorded).Select(m => m.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (recorded.Count == 0)
        {
            return null;
        }
        var schema = db.LeveeSchemaName();
        var table = $"{schema}.{LeveeSchema.UsageTable}";
        var writer = LeveeSchema.UsageWriter(schema);
        var found = await db.Database.SqlQuery<string>(FormattableStringFactory.Create($$"""
            select case
              when to_regclass('{{table}}') is null or to_regprocedure('{{writer}}') is null then 'missing'
              when not (has_table_privilege(to_regclass('{{table}}'), 'select') and has_function_privilege(to_regprocedure('{{writer}}'), 'execute')) then 'ungranted'
              when has_table_privilege(to_regclass('{{table}}'), 'insert, update, delete, truncate, references, trigger')
                or has_any_column_privilege(to_regclass('{{table}}'), 'insert, update, references') then 'excess'
              else 'ok' end as "Value"
            """)).SingleAsync(ct);
        var named = recorded.Count == 1 ? $"The meter {recorded[0]} is" : $"The meters {string.Join(", ", recorded)} are";
        return found switch
        {
            "missing" => UsageReadChecks.NotInstalled.Format(named, $"{schema}'s Levee schema has no {LeveeSchema.UsageTable} or its writer (an installation from before 0.23.0)"),
            "ungranted" => UsageReadChecks.NotInstalled.Format(named, $"the runtime role isn't granted {table}'s read and its writer"),
            "excess" => UsageReadChecks.Overgranted.Format(named, table),
            _ => null,
        };
    }
}
