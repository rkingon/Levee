using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Levee's start checks in <see cref="Microsoft.Extensions.Hosting.IHostedLifecycleService.StartingAsync"/>: after start's
/// options validation and before any hosted service starts, so a Host that would refuse its first operation neither serves
/// a request nor works a queue, and its start fails with the fix. What only its built endpoints show, once it has started
/// (<see cref="StartedChecks"/>).
/// </summary>
internal sealed class StartChecksHost(IServiceProvider services) : Microsoft.Extensions.Hosting.IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken) => StartChecks.RunAsync(services, cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => StartedChecks.RunAsync(services);

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The isolation check of the target the context's configured connection reaches, as the Host starts.</summary>
internal sealed class IsolationAtStart<TContext> : ILeveeStartCheck
    where TContext : DbContext
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct) =>
        ActivatorUtilities.CreateInstance<PostgresUnitOfWorkFactory<TContext>>(services).ProblemsAtStartAsync(ct);
}

internal sealed class PortSettings;

internal sealed class PortSettingsValidation(IServiceProvider services) : IValidateOptions<PortSettings>
{
    public ValidateOptionsResult Validate(string? name, PortSettings options) =>
        Configured.Problems(services, Assembly.GetEntryAssembly()) is { Count: > 0 } problems ? ValidateOptionsResult.Fail(problems) : ValidateOptionsResult.Success;
}

/// <summary>
/// The transactions Levee's units of work hold open: a command in any other (EF's own around SaveChanges) is outside every
/// operation. Each leaves as its unit of work ends, since Npgsql hands the same transaction object to the connection's next.
/// </summary>
internal static class LeveeTransactions
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Data.Common.DbTransaction, object> Began = [];

    public static void Add(System.Data.Common.DbTransaction transaction) => Began.AddOrUpdate(transaction, Began);

    public static void Remove(System.Data.Common.DbTransaction transaction) => Began.Remove(transaction);

    public static bool Contains(System.Data.Common.DbTransaction? transaction) => transaction is not null && Began.TryGetValue(transaction, out _);
}

internal sealed class EfFlush<TContext>(TContext db) : IFlush
    where TContext : DbContext
{
    public Task FlushAsync(CancellationToken ct) =>
        db.Database.CurrentTransaction is null
            ? throw new InvalidOperationException("A flush outside an operation's unit of work would commit on its own; flush only inside an operation.")
            : Aggregates.SaveAsync(db, ct);
}

internal sealed class AmbientTransaction : IAmbientTransaction
{
    public (System.Data.Common.DbConnection Connection, System.Data.Common.DbTransaction Transaction)? Current { get; set; }
}

// target: where the transaction resolves names (server, database, role, search path), as the factory read it.
internal sealed partial class PostgresUnitOfWork(DbContext db, IDbContextTransaction tx, WorkScope scope, AmbientTransaction ambient, ITransactionWitness witness,
    IsolationTarget target, Microsoft.Extensions.Logging.ILoggerFactory? logs) : IUnitOfWork
{
    private bool _committed;

    public WorkScope Scope => scope;

    internal IsolationTarget Target => target;

    /// <summary>
    /// Under a fill kept across scopes: its transaction, as the server names it, and every relation it held as it finished beginning,
    /// before its handler could send anything. A read it sends finds by these what it has held since before that read began.
    /// </summary>
    internal (string Transaction, long[] Relations)? HeldAtBegin { get; set; }

    public PinnedRoles? Pinned { get; init; }

    /// <summary>Told of the audited write once COMMIT wasn't refused: what wakes a drain on commit.</summary>
    internal IAuditCommitted? AuditCommitted { get; init; }

    public Joined Joined { get; init; }

    /// <summary>An invitee's acceptance at a parent's level: its membership is pinned there, and it writes none of the parent's rows.</summary>
    internal bool JoinsAtParent { get; init; }

    /// <summary>The server's backend its transaction is on: what a transaction beside it names as its caller's (<c>levee.beside_of</c>).</summary>
    internal int Backend { get; init; }

    /// <summary>The partition its write ended (<c>IMemberships.EndAsync</c>), finished last before it commits; null where it ended none.</summary>
    internal string? EndedPartition { get; set; }

    private readonly List<Func<Task>> _afterCommit = [];

    /// <summary>
    /// <paramref name="step"/> run once the server confirms this unit's COMMIT, never where it rolled back or its answer was lost:
    /// work that may be left to a sweep (an account's finisher), so its failure is logged and changes nothing of the answer.
    /// </summary>
    internal void AfterCommit(Func<Task> step) => _afterCommit.Add(step);

    public void Name(IVersionedOperation operation) => Aggregates.Name(db, operation);

    public void NameRead(IOperation operation) => Aggregates.NameRead(db, operation);

    public void Expect() => Aggregates.Expect(db);

    public Task HoldNamedAsync(CancellationToken ct) => Aggregates.HoldNamedAsync(db, ct);

    public void HoldConflicts(string operation, Func<Guid, bool> minted) => Aggregates.HoldConflicts(db, operation, minted);

    /// <summary>
    /// A write's call counted in its own transaction; a read's, which may not write there, in a transaction of its own on a
    /// connection beside it, in the read's scope, where the read's resolve, committed before its handler runs. A member's
    /// value is keyed in the database, by a secret no Host holds, so every Host counts it alike. A read's count by parent is
    /// taken under the parent its own transaction reads as, pinned in the count's: none there is none here, never a fresh lookup.
    /// </summary>
    public async Task<TimeSpan?> TakeQuotaAsync(QuotaAttribute quota, int limit, string subject, byte[]? value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(quota);
        var pin = scope.ReadOnly && quota.By == QuotaBy.Parent ? await ParentAsync(ct) : null;
        // Known before anything is opened beside it: a read under no parent is refused, never let through as a count that failed.
        if (pin is "")
        {
            throw new NoParentToCountException(null);
        }
        await using var beside = scope.ReadOnly ? await BesideConnectionAsync(db, ct) : null;
        await using var counting = beside is null ? null : await OpenScopedAsync(beside, pin, ct);
        var (function, arguments) = (quota.By, value) switch
        {
            (QuotaBy.Parent or QuotaBy.Platform, _) => ("levee_quota_take_across", "$1, $2, $3, $4"),
            (_, null) => ("levee_quota_take", "$1, $2, $3, $4, $5"),
            _ => ("levee_quota_take_value", "$1, $2, $3, $4, $5"),
        };
        await using var command = new NpgsqlCommand($"select {Schema}.{function}({arguments})",
            beside ?? (NpgsqlConnection)db.Database.GetDbConnection(), counting ?? (NpgsqlTransaction)tx.GetDbTransaction());
        command.Parameters.Add(new() { Value = quota.Name });
        switch (quota.By)
        {
            case QuotaBy.Parent or QuotaBy.Platform:
                command.Parameters.Add(new() { Value = quota.By == QuotaBy.Parent ? "parent" : "platform" });
                break;
            case QuotaBy.Member:
                command.Parameters.Add(new() { Value = scope.Platform ? "platform" : scope.Unscoped ? "unscoped" : "scope" });
                command.Parameters.Add(new() { Value = value! });
                break;
            default:
                command.Parameters.Add(new() { Value = quota.By == QuotaBy.Scope ? "scope" : "subject" });
                command.Parameters.Add(new() { Value = subject });
                break;
        }
        command.Parameters.Add(new() { Value = limit });
        command.Parameters.Add(new() { Value = quota.WindowSeconds });
        object? wait;
        try
        {
            wait = await command.ExecuteScalarAsync(ct);
        }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.UndefinedFunction or PostgresErrorCodes.InsufficientPrivilege)
        {
            throw new InvalidOperationException(PostgresChecks.QuotaUncounted.Format(quota.Name, Schema, function), e);
        }
        catch (PostgresException e) when (e.SqlState == LeveeSchema.QuotaNoParentState)
        {
            throw new NoParentToCountException(e);
        }
        if (counting is not null)
        {
            await counting.CommitAsync(ct);
        }
        return wait is double seconds ? TimeSpan.FromSeconds(Math.Max(1, Math.Ceiling(seconds))) : null;
    }

    private async Task<NpgsqlTransaction> OpenScopedAsync(NpgsqlConnection beside, string? parent, CancellationToken ct)
    {
        await beside.OpenAsync(ct);
        var counting = await beside.BeginTransactionAsync(ct);
        await PostgresBilledSendLedger.ScopeAsync(beside, counting, scope, target, ct);
        if (parent is not null)
        {
            await using var pin = new NpgsqlCommand("select set_config('levee.parent', $1, true)", beside, counting)
            {
                Parameters = { new() { Value = LeveeSchema.PinnedParent + parent } },
            };
            await pin.ExecuteNonQueryAsync(ct);
        }
        return counting;
    }

    /// <summary>The parent this transaction reads as (<c>levee_parent()</c>, its pin and its membership's held to it), or '' for none.</summary>
    private async Task<string> ParentAsync(CancellationToken ct)
    {
        await using var read = new NpgsqlCommand($"select coalesce({Schema}.levee_parent(), '')",
            (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction());
        return (string)(await read.ExecuteScalarAsync(ct))!;
    }

    private string Schema => db.LeveeSchemaName();

    /// <summary>The context its transaction is on: what Levee writes in the operation's own transaction (a once marker settled).</summary>
    internal DbContext Context => db;

    // Installations whose schema keeps a key with no lifetime, by model and target, once seen: checked before a step's claim, so
    // a handler never runs with a write whose key can't be kept.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Microsoft.EntityFrameworkCore.Metadata.IModel, IsolationTarget), byte> Keeping = new();

    // Installations whose keys are claimed by holder too (0.17.0), by model and target, once seen: checked before a held claim.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Microsoft.EntityFrameworkCore.Metadata.IModel, IsolationTarget), byte> Holding = new();

    public async Task<IdempotencyClaim> ClaimAsync(IdempotencyKey key, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Lifetime is null && !Keeping.ContainsKey((db.Model, target)))
        {
            var keeps = await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select to_regprocedure('{Schema}.levee_idempotency_complete(text, text, text, text)') is not null as \"Value\"")).SingleAsync(ct);
            _ = keeps ? Keeping.TryAdd((db.Model, target), 0) : throw new InvalidOperationException(IdempotencyChecks.StepKeysNotInstalled.Format(Schema));
        }
        if ((scope.Holder is not null || scope.EveryHolder) && !Holding.ContainsKey((db.Model, target)))
        {
            var holds = await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select exists (select 1 from pg_catalog.pg_attribute where attrelid = pg_catalog.to_regclass('{Schema}.levee_idempotency') and attname = 'every_holder' and not attisdropped) as \"Value\"")).SingleAsync(ct);
            _ = holds ? Holding.TryAdd((db.Model, target), 0)
                : throw new InvalidOperationException(IdempotencyChecks.HeldKeysNotInstalled.Format(key.Operation, scope.Holder ?? "every holder", Schema));
        }
        var answer = await db.Database.SqlQuery<string>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select {Schema}.levee_idempotency_claim({{0}}, {{1}}, {{2}}, {{3}}, {{4}})::text as \"Value\"",
            key.Subject, key.Operation, key.Key, key.InputHash, key.Replayable)).SingleAsync(ct);
        using var claim = System.Text.Json.JsonDocument.Parse(answer);
        return claim.RootElement.GetProperty("state").GetString() switch
        {
            "claimed" => new IdempotencyClaim.Claimed(),
            "mismatch" => new IdempotencyClaim.Mismatch(),
            "replayed" => new IdempotencyClaim.Replayed(),
            "kept" => new IdempotencyClaim.Kept(claim.RootElement.GetProperty("result").GetString()!),
            var state => throw new InvalidOperationException($"levee_idempotency_claim answered {state}, which isn't a claim's state."),
        };
    }

    private (IdempotencyKey Key, string? Result)? _kept;

    public void Keep(IdempotencyKey key, string? result) => _kept = (key, result);

    // An advisory lock: no table, no grant, and the server's own ordering, so every replica's writes queue behind one move.
    public async Task HoldGuestAsync(string guest, bool exclusive, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create(
            $"select {(exclusive ? "pg_advisory_xact_lock" : "pg_advisory_xact_lock_shared")}(hashtextextended({{0}}, 0))", "levee.guest\n" + guest), ct);

    public async Task<Beside> BesideAsync(CancellationToken ct) => new(await BesideConnectionAsync(db, ct), Schema, target) { Of = Backend };

    // Installations whose runtime role reads generations, by where the transaction resolves names: once it does, it does.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Generations = new(StringComparer.Ordinal);

    // Each installation said once to keep nothing, so its log isn't a line per read.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Unkept = new(StringComparer.Ordinal);

    /// <summary>
    /// Null, so nothing is kept, where the installation keeps no generations (one from before 0.0.1-alpha.6.1, or a role not
    /// granted their reader): a read answered again from its handler is always right, so it's said and the read runs.
    /// </summary>
    public async Task<ReadGeneration?> ReadGenerationAsync(CancellationToken ct)
    {
        var installation = $"{target}|{Schema}";
        if (!Generations.ContainsKey(installation))
        {
            if (!await db.Database.SqlQuery<bool>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"select coalesce(has_function_privilege(to_regprocedure('{Schema}.levee_read_generations()'), 'execute'), false) as \"Value\"")).SingleAsync(ct))
            {
                if (Unkept.TryAdd(installation, true))
                {
                    LogUnkept(logs?.CreateLogger("Levee.EntityFrameworkCore") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Schema);
                }
                return null;
            }
            Generations.TryAdd(installation, true);
        }
        var generation = await db.Database.SqlQuery<string?>(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select {Schema}.levee_read_generations() as \"Value\"")).SingleAsync(ct);
        return generation is null ? null : new ReadGeneration(target.ToString(), generation);
    }

    /// <summary>
    /// A connection of its own pool: the same server, database, role and search path as the context's, never enlisted in
    /// an ambient transaction. From the twin of a data source <see cref="LeveeDataSource"/> made, built the same way; otherwise a
    /// clone, which carries the credentials and the client certificate and SSL options callbacks, but not a root certificate callback.
    /// </summary>
    internal static async Task<NpgsqlConnection> BesideConnectionAsync(DbContext db, CancellationToken ct)
    {
        if (DatabaseTls.Of(db).Source is { } source && DatabaseTls.Made.TryGetValue(source, out var made))
        {
            return made.Beside.Value.CreateConnection();
        }
        var own = (NpgsqlConnection)db.Database.GetDbConnection();
        var settings = new NpgsqlConnectionStringBuilder(own.ConnectionString) { Enlist = false };
        settings.ApplicationName = Beside(settings.ApplicationName);
        // Asynchronously, as the app's password provider may be async alone.
        return await own.CloneWithAsync(settings.ConnectionString, ct);
    }

    internal static string Beside(string? applicationName) => $"{applicationName}{(string.IsNullOrEmpty(applicationName) ? "" : " ")}levee:beside";

    public async Task SweepProcessKeysAsync(string jobs, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync(System.Runtime.CompilerServices.FormattableStringFactory.Create(
            $"select {Schema}.levee_idempotency_sweep_processes({{0}}::regclass)", jobs), ct);

    /// <summary>Where the installation has no sweep of kept rows (not yet upgraded), nothing; a table it couldn't clear is a warning.</summary>
    public async Task ExpireKeptAsync(CancellationToken ct)
    {
        var sweep = LeveeSchema.KeptSweepFunction(Schema);
        if (!await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select to_regprocedure('{sweep}') is not null as \"Value\"")).SingleAsync(ct))
        {
            return;
        }
        var uncleared = await db.Database.SqlQuery<LeftRow>(FormattableStringFactory.Create(
            $"select o_table as \"Table\", o_problem as \"Problem\" from {sweep}")).ToListAsync(ct);
        var log = logs?.CreateLogger("Levee.EntityFrameworkCore") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        foreach (var table in uncleared)
        {
            LogKeptUncleared(log, PostgresChecks.PartitionKeptUncleared.Format(table.Table, table.Problem));
        }
    }

    private AuditEntry? _audit;

    public void Audit(AuditEntry entry) => _audit = entry ?? throw new ArgumentNullException(nameof(entry));

    // Where the writer of this release is installed, by connection and schema: once it is, it stays.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Upgraded = new(StringComparer.Ordinal);

    /// <summary>
    /// Through <c>levee_audit_write</c>, the one way the runtime role may add to the audit, in this transaction, at its time.
    /// Each aggregate's table, and each child row's, is resolved here, in the operation's own session, as EF's statements were.
    /// An installation not yet upgraded is written through the writer it has, so it keeps auditing while the owner upgrades it.
    /// </summary>
    private async Task WriteAuditAsync(AuditEntry entry, CancellationToken ct)
    {
        var schema = Schema;
        var id = Guid.CreateVersion7(entry.At);
        var written = Aggregates.Written(db);
        var installation = $"{db.Database.GetConnectionString()}|{schema}";
        if (!Upgraded.ContainsKey(installation))
        {
            if (await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
                $"select to_regprocedure('{schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb)') is not null as \"Value\"")).SingleAsync(ct))
            {
                Upgraded.TryAdd(installation, true);
            }
            else
            {
                await WriteBeforeAsync(schema, id, entry, ct);
                return;
            }
        }
        await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($$"""
            select {{schema}}.levee_audit_write({0}, {1}, {2}, {3}, {4}::jsonb, coalesce((
              select jsonb_agg(jsonb_build_object('root_schema', s.nspname, 'root_table', c.relname, 'root_id', w.id,
                'version_from', w.version_from, 'version_to', w.version_to, 'parts', (
                select coalesce(jsonb_agg(jsonb_build_object('seq', p.seq, 'part_schema', ps.nspname, 'part_table', pc.relname, 'part_id', p.id,
                  'change', p.change, 'changes', p.changes) order by p.seq), '[]'::jsonb)
                from jsonb_to_recordset(w.parts) as p(seq integer, relation text, id text, change text, changes jsonb)
                join pg_catalog.pg_class pc on pc.oid = to_regclass(p.relation)
                join pg_catalog.pg_namespace ps on ps.oid = pc.relnamespace)))
              from jsonb_to_recordset({5}::jsonb) as w(relation text, id text, version_from bigint, version_to bigint, parts jsonb)
              join pg_catalog.pg_class c on c.oid = to_regclass(w.relation)
              join pg_catalog.pg_namespace s on s.oid = c.relnamespace), '[]'::jsonb), {6}::jsonb)
            """, id, entry.Scope, entry.Subject, entry.Operation, entry.Input,
            AuditedAggregate.Json(written, Aggregates.Versions(db), Aggregates.PartsWritten(db)), entry.Facts()), ct);
    }

    /// <summary>
    /// The writer an installation from before 0.0.1-alpha.5 has: the record alone. What it saved is named once the owner
    /// upgrades it, from then on.
    /// </summary>
    private Task<int> WriteBeforeAsync(string schema, Guid id, AuditEntry entry, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"select {schema}.levee_audit_write({{0}}, {{1}}, {{2}}, {{3}}, {{4}}::jsonb)",
            id, entry.Scope, entry.Subject, entry.Operation, entry.Input), ct);

    public async Task CommitAsync(CancellationToken ct)
    {
        await Aggregates.SaveAsync(db, ct);
        // After the last save, so a write of the root it read is held too; before the audit, so a refusal records nothing.
        await Aggregates.HoldReadAsync(db, ct);
        // After the last save, so every create the operation made is judged together.
        Aggregates.HoldCreates(db);
        // After the last save, so it names every aggregate the operation wrote.
        if (_audit is { } audit)
        {
            await WriteAuditAsync(audit, ct);
        }
        // Last before COMMIT, so a key's lifetime starts as its write lands, not as its handler returned.
        if (_kept is var (key, result))
        {
            var kept = new NpgsqlParameter<string?>("result", NpgsqlTypes.NpgsqlDbType.Text) { TypedValue = result };
            await db.Database.ExecuteSqlAsync(key.Lifetime is { } lifetime
                ? System.Runtime.CompilerServices.FormattableStringFactory.Create(
                    $"select {Schema}.levee_idempotency_complete({{0}}, {{1}}, {{2}}, {{3}}, {{4}})", key.Subject, key.Operation, key.Key, kept, lifetime)
                : System.Runtime.CompilerServices.FormattableStringFactory.Create(
                    $"select {Schema}.levee_idempotency_complete({{0}}, {{1}}, {{2}}, {{3}})", key.Subject, key.Operation, key.Key, kept), ct);
        }
        // Last before COMMIT, after the audit and the kept answer, so it sees every row the write leaves.
        if (EndedPartition is { } ended)
        {
            await FinishEndingAsync(ended, ct);
        }
        // The last point the caller's cancellation is heard: COMMIT, once sent, is waited for.
        ct.ThrowIfCancellationRequested();
        var answer = await CommitOnServerAsync();
        _committed = answer.Outcome == TransactionOutcome.Committed;
        witness.TransactionEnded(answer.Outcome);
        if (_audit is { } written && answer.Outcome != TransactionOutcome.RolledBack && AuditCommitted is { } told)
        {
            try
            {
                told.Committed(written);
            }
            catch (Exception e)
            {
                try
                {
                    LogAuditCommittedFailed(logs?.CreateLogger("Levee.EntityFrameworkCore") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, e);
                }
                catch (Exception)
                {
                    // What the store answered stands: nothing told of it may replace it.
                }
            }
        }
        if (answer.Failure is { } failure)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
        if (answer.Outcome == TransactionOutcome.Committed)
        {
            foreach (var step in _afterCommit)
            {
                try
                {
                    await step();
                }
                catch (Exception e)
                {
                    try
                    {
                        LogAfterCommitFailed(logs?.CreateLogger("Levee.EntityFrameworkCore") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, e);
                    }
                    catch (Exception)
                    {
                        // The commit stands: nothing after it may replace its answer.
                    }
                }
            }
        }
    }

    /// <summary>
    /// The ending's finish: each table declared removed emptied of the partition's rows, then what's left undeclared, named in the
    /// log with the fix and never to the caller, failing the write, which rolls back.
    /// </summary>
    private async Task FinishEndingAsync(string partition, CancellationToken ct)
    {
        var left = await db.Database.SqlQuery<LeftRow>(FormattableStringFactory.Create(
            $"select o_table as \"Table\", o_problem as \"Problem\" from {Schema}.levee_partition_end_finish()")).ToListAsync(ct);
        if (left.Count > 0)
        {
            throw new InvalidOperationException(PostgresChecks.PartitionLeftBehind.Format(_audit?.Operation ?? "The write", partition,
                string.Join("; ", left.Select(l => $"{l.Table} ({l.Problem})"))));
        }
    }

    private sealed class LeftRow
    {
        public string Table { get; init; } = "";
        public string Problem { get; init; } = "";
    }

    /// <summary>
    /// What the server answered to COMMIT, the one source of how the transaction ended. Postgres answers COMMIT in an aborted
    /// transaction with ROLLBACK, and no error, so the statement before it in the same round trip asks first: in an aborted
    /// transaction it's refused (25P02) and COMMIT never runs. It's the connection's own batch, not EF's transaction, since EF
    /// runs its interceptors and diagnostics after the server answered, inside the same call.
    /// </summary>
    private async Task<(TransactionOutcome Outcome, Exception? Failure)> CommitOnServerAsync()
    {
        var transaction = (NpgsqlTransaction)tx.GetDbTransaction();
        await using var commit = new NpgsqlBatch(transaction.Connection, transaction)
        {
            BatchCommands = { new NpgsqlBatchCommand("SELECT 1"), new NpgsqlBatchCommand("COMMIT") },
        };
        try
        {
            await commit.ExecuteNonQueryAsync(CancellationToken.None);
            return (TransactionOutcome.Committed, null);
        }
        catch (PostgresException aborted) when (aborted.SqlState == PostgresErrorCodes.InFailedSqlTransaction)
        {
            return (TransactionOutcome.RolledBack, new TransactionAbortedException(aborted));
        }
        // An ERROR answered to COMMIT (a deferred constraint, a serialization failure) is its rollback, confirmed.
        catch (PostgresException refused) when (refused.InvariantSeverity == "ERROR")
        {
            return (TransactionOutcome.RolledBack, refused);
        }
        // No answer, or one that ends the session, confirms nothing: a backend terminated as it waits on a synchronous replica
        // has already committed locally, and says so only in a FATAL.
        catch (NpgsqlException lost)
        {
            return (TransactionOutcome.Unknown, new CommitUnconfirmedException(lost));
        }
        catch (Exception other)
        {
            return (TransactionOutcome.Unknown, other);
        }
    }

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "{Uncleared}")]
    private static partial void LogKeptUncleared(Microsoft.Extensions.Logging.ILogger logger, string uncleared);

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "What a committed write left to run after it failed; the write stands, and its sweep finishes it")]
    private static partial void LogAfterCommitFailed(Microsoft.Extensions.Logging.ILogger logger, Exception exception);

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "What a committed write wakes couldn't be told of it; the write stands")]
    private static partial void LogAuditCommittedFailed(Microsoft.Extensions.Logging.ILogger logger, Exception exception);

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "[Cached] reads aren't kept: {Schema}'s Levee schema keeps no read generations the runtime role reads. Run LeveeSchema.Upgrade as the owner, then Levee's grants")]
    private static partial void LogUnkept(Microsoft.Extensions.Logging.ILogger logger, string schema);

    public async ValueTask DisposeAsync()
    {
        ambient.Current = null;
        Aggregates.End(db);
        LeveeTransactions.Remove(tx.GetDbTransaction());
        if (!_committed)
        {
            try
            {
                await tx.RollbackAsync();
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
            {
                // The connection broke or the transaction already ended: there's nothing left to roll back.
            }
        }
        await tx.DisposeAsync();
    }
}
