using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;

namespace Levee.Oxbow;

/// <summary>
/// What holds the app's role to enqueuing and the jobs role to working the queue, refused at start: each a setup that would
/// let an operation's SQL reach another tenant's queued work, or a worker that can't work it.
/// </summary>
internal static class JobsRoleChecks
{
    private const string Area = "Jobs";

    private const string GrantsFix = "Fix: as the owner, run what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.";

    public static readonly StartupCheck WorkerIsApp = new(Area,
        "Oxbow works the queue as {0}, the app's role, which only enqueues: its worker can't claim or finish a job. Fix: give "
        + "AddLeveeOxbow a data source of the jobs role's own (AddLeveeOxbow(_ => NpgsqlDataSource.Create(builder.Configuration"
        + ".GetConnectionString(\"Jobs\")!), ...)), a login of its own granted by dotnet levee db grants <app_role> --jobs-role <jobs_role>.");

    public static readonly StartupCheck NoJobsRole = new(Area,
        "Oxbow's data source connects as {0}, which isn't the jobs role: {1}. Fix: connect it as a login that is no superuser, "
        + "doesn't bypass row-level security and owns nothing, granted as the jobs role by dotnet levee db grants <app_role> --jobs-role {0}.");

    public static readonly StartupCheck JobsRoleReach = new(Area,
        "The jobs role {0} reaches the app's tables ({1}), where Oxbow's worker needs only its own: a job's operation runs through "
        + "the pipeline as the app's role. Fix: revoke them from {0} (revoke all on <table> from {0}); it holds Oxbow's grants alone.");

    public static readonly StartupCheck AppBeyondEnqueue = new(Area,
        "The app's role {0} isn't held to enqueuing on Oxbow's queue: {1}. Its operations' SQL would read or change every "
        + "tenant's queued jobs. " + GrantsFix);

    public static readonly StartupCheck GuardMissing = new(Area,
        "Oxbow's queue isn't held to who enqueues: {0}. Fix: as the owner, run what dotnet levee db jobs-guard prints (an install "
        + "from before 0.0.1-alpha.5), then what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.");

    /// <summary>A job whose args name someone the row's insert wasn't held to: one the database couldn't read (sealed), forged.</summary>
    public static readonly RunTimeCheck ForgedEnqueuer = new(Area,
        "Job {0} runs as {1}, but was enqueued by {2}, so it isn't run. Fix: enqueue through IJobs, which stores who enqueues as "
        + "the transaction's unit of work runs; a job's row is never written by hand.");

    private const string Job = "public.oxbow_job";

    /// <summary>What's missing of <see cref="OxbowSql.Guard"/> on Oxbow's tables, as any role sees the catalog.</summary>
    internal static async Task<string?> GuardAsync(DbConnection connection, DbTransaction? transaction, OxbowOptions options, CancellationToken ct)
    {
        if (options.Schema != "public" || options.TablePrefix != "oxbow_")
        {
            return $"Oxbow is configured at {options.Schema}.{options.TablePrefix}*, and Levee holds it at public.oxbow_*";
        }
        var missing = await ScalarAsync<string?>(connection, transaction, $"""
            select concat_ws('; ',
              case when to_regclass('{Job}') is null then '{Job} doesn''t exist' end,
              case when to_regclass('{Job}') is not null and not exists (select 1 from pg_attribute
                where attrelid = to_regclass('{Job}') and attname = 'levee_enqueued_in' and not attisdropped) then 'no levee_enqueued_in column' end,
              case when to_regclass('{Job}') is not null and not (select relrowsecurity from pg_class where oid = to_regclass('{Job}'))
                then 'no row-level security on it' end,
              case when to_regclass('{Job}') is not null and not exists (select 1 from pg_trigger
                where tgrelid = to_regclass('{Job}') and tgname = 'levee_oxbow_enqueue' and tgenabled <> 'D') then 'no levee_oxbow_enqueue trigger' end,
              case when to_regprocedure('public.levee_oxbow_enqueues(text, jsonb, jsonb)') is null then 'no levee_oxbow_enqueues function' end)
            """, ct);
        return string.IsNullOrEmpty(missing) ? null : missing;
    }

    /// <summary>The app's role, on its own connection: enqueue on Oxbow's queue, nothing more.</summary>
    internal static async Task<IReadOnlyList<string>> AppAsync(DbConnection connection, DbTransaction? transaction, OxbowOptions options,
        IReadOnlyList<string> tables, CancellationToken ct)
    {
        if (await GuardAsync(connection, transaction, options, ct) is { } missing)
        {
            return [JobsRoleChecks.GuardMissing.Format(missing)];
        }
        var role = await ScalarAsync<string>(connection, transaction, "select current_user::text", ct);
        // What enqueuing needs, by Oxbow's insert: the row, read back (RETURNING) as policy lets it, and its unique duplicate
        // named by an update of its kind to itself. Anything else, on any of Oxbow's tables, reaches past it.
        var beyond = await ScalarAsync<string?>(connection, transaction, $"""
            select string_agg(what, '; ' order by what) from (
              select format('%s on %s', p, c.oid::regclass) as what
              from unnest(@tables::text[]) t(name) join pg_class c on c.oid = to_regclass(t.name)
              cross join unnest(array['SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE', 'REFERENCES', 'TRIGGER']) p
              where has_table_privilege(c.oid, p) and not (c.oid = '{Job}'::regclass and p in ('SELECT', 'INSERT'))
              union all
              select format('%s on columns of %s', p, c.oid::regclass)
              from unnest(@tables::text[]) t(name) join pg_class c on c.oid = to_regclass(t.name)
              cross join unnest(array['SELECT', 'INSERT', 'UPDATE', 'REFERENCES']) p
              where c.oid <> '{Job}'::regclass and has_any_column_privilege(c.oid, p) and not has_table_privilege(c.oid, p)
              union all
              select format('%s on %s.%s', p, '{Job}', a.attname)
              from pg_attribute a cross join unnest(array['UPDATE', 'REFERENCES']) p
              where a.attrelid = '{Job}'::regclass and a.attnum > 0 and not a.attisdropped
                and has_column_privilege(a.attrelid, a.attnum, p) and not (p = 'UPDATE' and a.attname = 'kind')
                and not has_table_privilege(a.attrelid, p)
              union all
              select format('the policy %s names it', p.polname) from pg_policy p
              where p.polrelid = '{Job}'::regclass and p.polname = 'levee_oxbow_worker'
                and (0 = any(p.polroles) or exists (select 1 from unnest(p.polroles) r where pg_has_role(current_user, r, 'member')))
              union all
              select 'no levee_oxbow_enqueue policy names it' where not exists (select 1 from pg_policy p
                where p.polrelid = '{Job}'::regclass and p.polname = 'levee_oxbow_enqueue'
                  and exists (select 1 from unnest(p.polroles) r where r = (select oid from pg_roles where rolname = current_user)))
            ) held
            """, ct, ("tables", tables.ToArray()));
        return beyond is null ? [] : [JobsRoleChecks.AppBeyondEnqueue.Format(role, beyond)];
    }

    /// <summary>The jobs role, on Oxbow's own data source: the worker's grants, and nothing of the app's.</summary>
    internal static async Task<IReadOnlyList<string>> JobsAsync(NpgsqlDataSource jobs, OxbowOptions options, IReadOnlyList<string> tables, CancellationToken ct)
    {
        await using var connection = await jobs.OpenConnectionAsync(ct);
        if (await GuardAsync(connection, null, options, ct) is { } missing)
        {
            return [JobsRoleChecks.GuardMissing.Format(missing)];
        }
        await using var command = new NpgsqlCommand($"""
            select current_user::text,
              exists (select 1 from pg_policy p where p.polrelid = '{Job}'::regclass and p.polname = 'levee_oxbow_enqueue'
                and exists (select 1 from unnest(p.polroles) r where pg_has_role(current_user, r, 'member'))),
              concat_ws('; ',
                (select case when r.rolsuper then 'it''s a superuser' when r.rolbypassrls then 'it bypasses row-level security' end
                 from pg_roles r where r.rolname = current_user),
                case when pg_has_role(current_user, (select relowner from pg_class where oid = '{Job}'::regclass), 'member')
                  then 'it owns ' || '{Job}' end,
                case when not exists (select 1 from pg_policy p where p.polrelid = '{Job}'::regclass and p.polname = 'levee_oxbow_worker'
                  and exists (select 1 from unnest(p.polroles) r where r = (select oid from pg_roles where rolname = current_user)))
                  then 'no levee_oxbow_worker policy names it' end),
              (select string_agg(c.oid::regclass::text, ', ' order by c.oid::regclass::text) from pg_class c
               join pg_namespace s on s.oid = c.relnamespace
               where c.relkind in ('r', 'p', 'v', 'm', 'f') and s.nspname <> 'information_schema' and s.nspname not like 'pg\_%'
                 and not (s.nspname || '.' || c.relname = any (@tables))
                 and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
                 and (has_table_privilege(c.oid, 'select') or has_table_privilege(c.oid, 'insert') or has_table_privilege(c.oid, 'update')
                   or has_table_privilege(c.oid, 'delete') or has_any_column_privilege(c.oid, 'select')
                   or has_any_column_privilege(c.oid, 'insert') or has_any_column_privilege(c.oid, 'update')))
            """, connection);
        command.Parameters.AddWithValue("tables", tables.ToArray());
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var role = reader.GetString(0);
        if (reader.GetBoolean(1))
        {
            return [JobsRoleChecks.WorkerIsApp.Format(role)];
        }
        var refusals = new List<string>();
        if (reader.GetString(2) is { Length: > 0 } unfit)
        {
            refusals.Add(JobsRoleChecks.NoJobsRole.Format(role, unfit));
        }
        if (!reader.IsDBNull(3))
        {
            refusals.Add(JobsRoleChecks.JobsRoleReach.Format(role, reader.GetString(3)));
        }
        return refusals;
    }

    private static async Task<T> ScalarAsync<T>(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken ct,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter(name, value));
        }
        var scalar = await command.ExecuteScalarAsync(ct);
        return scalar is DBNull or null ? default! : (T)scalar;
    }
}

/// <summary>
/// Refuses, before Oxbow starts, a jobs data source that isn't the jobs role, or an app's role holding more than enqueuing:
/// Oxbow's own service starts after this one.
/// </summary>
internal sealed class JobsRoleCheck(IServiceProvider services, Microsoft.Extensions.Options.IOptions<OxbowOptions> options, OwnedRelations tables)
    : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var jobs = services.GetRequiredKeyedService<NpgsqlDataSource>(LeveeOxbow.JobsDataSource);
        var refusals = (await JobsRoleChecks.JobsAsync(jobs, options.Value, tables.Names, cancellationToken)).ToList();
        // The app's role is checked here too when the app registers its data source as the scaffold does; else, and again
        // per target, before its first operation (OwnedRelations.Verify).
        if (refusals.Count == 0 && services.GetService<NpgsqlDataSource>() is { } app)
        {
            await using var connection = await app.OpenConnectionAsync(cancellationToken);
            refusals.AddRange(await JobsRoleChecks.AppAsync(connection, null, options.Value, tables.Names, cancellationToken));
        }
        if (refusals.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", refusals));
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Where Levee keeps what Oxbow works the queue with.</summary>
internal static class LeveeOxbow
{
    /// <summary>The key of the jobs role's <see cref="NpgsqlDataSource"/>: Oxbow's, never the app's unit of work's.</summary>
    public const string JobsDataSource = "Levee.Oxbow:jobs";
}

/// <summary>
/// Every insert, as the app's role makes it in its operation's transaction: each of Levee's jobs names who enqueued it, for
/// the insert policy to hold to the transaction's caller, and a unique duplicate that role can't see (the trigger skips it,
/// naming only its id) is answered as Oxbow would answer one it could, by that id.
/// </summary>
internal sealed class LeveeEnqueue(IAmbientTransaction ambient) : IJobInsertMiddleware
{
    public async Task<IReadOnlyList<InsertResult>> InvokeAsync(JobInsertContext context, JobInsertDelegate next)
    {
        var insert = Guid.NewGuid().ToString("N");
        for (var i = 0; i < context.Jobs.Count; i++)
        {
            var job = context.Jobs[i];
            job.Metadata[OxbowSql.Mark] = $"{insert}:{i}";
            if (Enqueuer(job.Args) is { } by)
            {
                job.Metadata[OxbowSql.EnqueuedBy] = by.ToNode();
            }
        }
        var inserted = await next(context);
        if (inserted.Count == context.Jobs.Count)
        {
            return inserted;
        }
        if (ambient.Current is not ({ } connection, { } transaction))
        {
            throw new InvalidOperationException("Oxbow returned fewer jobs than it inserted, outside an operation's transaction.");
        }
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"select coalesce(current_setting('{OxbowSql.Skipped}', true), '')";
        var skipped = ((string)(await command.ExecuteScalarAsync(context.CancellationToken))!)
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Split('='))
            .Where(e => e[0].StartsWith(insert + ":", StringComparison.Ordinal))
            .ToDictionary(e => int.Parse(e[0][(insert.Length + 1)..], CultureInfo.InvariantCulture), e => long.Parse(e[1], CultureInfo.InvariantCulture));
        var results = new List<InsertResult>(context.Jobs.Count);
        var returned = 0;
        for (var i = 0; i < context.Jobs.Count; i++)
        {
            results.Add(skipped.TryGetValue(i, out var live) ? new InsertResult(Unseen(context.Jobs[i], live), UniqueSkippedAsDuplicate: true)
                : returned < inserted.Count ? inserted[returned++]
                : throw new InvalidOperationException("Oxbow returned fewer jobs than it inserted, and not as duplicates."));
        }
        return returned == inserted.Count ? results : throw new InvalidOperationException("Oxbow returned jobs it wasn't asked to insert.");
    }

    /// <summary>The live job a duplicate met, known by its id alone: the rest is what was asked, since the role can't read it.</summary>
    private static JobRow Unseen(JobInsertParams asked, long id) => new()
    {
        Id = id,
        State = JobState.Available,
        Attempt = 0,
        MaxAttempts = asked.MaxAttempts,
        AttemptedBy = [],
        CreatedAt = DateTimeOffset.MinValue,
        ScheduledAt = asked.ScheduledAt ?? DateTimeOffset.MinValue,
        Priority = asked.Priority,
        Args = JsonSerializer.SerializeToElement<object>(asked.Args),
        Errors = [],
        Kind = asked.Kind,
        Metadata = JsonSerializer.SerializeToElement(asked.Metadata),
        Queue = asked.Queue,
        Tags = [.. asked.Tags],
        PartitionKey = asked.PartitionKey,
    };

    private static JobCaller? Enqueuer(IJobArgs args) => args switch
    {
        OperationJob j => new(j.Subject, j.System, j.Scope, Unscoped: false),
        SealedOperationJob j => new(j.Subject, j.System, j.Scope, Unscoped: false),
        ProcessJob j => new(j.Subject, j.System, j.Scope, j.Unscoped),
        SealedProcessJob j => new(j.Subject, j.System, j.Scope, j.Unscoped),
        _ => null,
    };
}

/// <summary>Who enqueued a job, as its metadata names them: what the insert policy held to the transaction's caller.</summary>
internal sealed record JobCaller(string Subject, bool System, string? Scope, bool Unscoped)
{
    public JsonObject ToNode() => new() { ["subject"] = Subject, ["system"] = System, ["scope"] = Scope, ["unscoped"] = Unscoped };

    /// <summary>
    /// Null when the job runs as whoever its row says enqueued it, or a row the app's role didn't write (the jobs role's, a
    /// periodic run's), which no policy named; else who the row says did.
    /// </summary>
    public static string? Refusal(JsonElement metadata, string subject, bool system, string? scope, bool unscoped)
    {
        if (metadata.ValueKind != JsonValueKind.Object || !metadata.TryGetProperty(OxbowSql.EnqueuedBy, out var by))
        {
            return null;
        }
        static string? Text(JsonElement by, string name) => by.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        static bool Flag(JsonElement by, string name) => by.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        var stored = by.ValueKind == JsonValueKind.Object
            ? new JobCaller(Text(by, "subject") ?? "", Flag(by, "system"), Text(by, "scope"), Flag(by, "unscoped"))
            : new JobCaller("", false, null, false);
        return stored == new JobCaller(subject, system, scope, unscoped) ? null : $"{stored.Subject} (system: {stored.System}, scope: {stored.Scope ?? "none"})";
    }
}

/// <summary>
/// A process's attempt, held for its write: Oxbow's lock, taken as the jobs role on a transaction of its own and kept until the
/// write's scope ends, after its commit. The rescuer and the completer wait on it, so a write commits only while its attempt
/// is the one running, and the app's role needs no sight of the job's row.
/// </summary>
internal sealed class AttemptLock([FromKeyedServices(LeveeOxbow.JobsDataSource)] NpgsqlDataSource jobs) : IAsyncDisposable
{
    private NpgsqlConnection? _connection;
    private NpgsqlTransaction? _transaction;

    public async Task<DbTransaction> BeginAsync(CancellationToken ct)
    {
        if (_transaction is not null)
        {
            return _transaction;
        }
        _connection = await jobs.OpenConnectionAsync(ct);
        _transaction = await _connection.BeginTransactionAsync(ct);
        return _transaction;
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.DisposeAsync();
        }
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }
}
