using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Oxbow;

namespace Levee.Oxbow;

/// <summary>
/// What holds the app's role to enqueuing and the jobs role to working the queue, refused at start: each a setup that would
/// let an operation's SQL reach another tenant's queued work, or a worker that can't work it.
/// </summary>
internal static partial class JobsRoleChecks
{
    private const string Area = "Jobs";

    private const string GrantsFix = "Fix: as the owner, run what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.";

    public static readonly StartupCheck WorkerIsApp = new(Area,
        "Oxbow works the queue as {0}, the app's role, which only enqueues: its worker can't claim or finish a job. Fix: give "
        + "AddLeveeOxbow a data source of the jobs role's own (AddLeveeOxbow(_ => LeveeDataSource.Create(builder.Configuration, "
        + "builder.Environment, \"jobs\"), ...)), a login of its own (Postgres:Logins:jobs) granted by dotnet levee db grants <app_role> --jobs-role <jobs_role>.");

    public static readonly StartupCheck WorksWithoutJobsRole = new(Area,
        "This process works Oxbow's queue or periodic jobs ({0}) but was given no jobs role's data source: the app's role only "
        + "enqueues. Fix: AddLeveeOxbow(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, \"jobs\"), o => ...) "
        + "where the process works queues; AddLeveeOxbow(jobs: null) only where it works none.");

    public static readonly StartupCheck NoConnection = new(Area,
        "Oxbow's data source, {0}, has no database to connect to: its connection string is unset or names no server ({1}), so the "
        + "Host doesn't start. Fix: in Development, run dotnet levee dev, which starts a Postgres for the app in Docker, migrates it as "
        + "the owner and sets the Postgres settings (Postgres:Host, Postgres:Logins:app, Postgres:Logins:jobs) for each Host it runs; "
        + "elsewhere, set {2}, a login "
        + "granted by what dotnet levee db grants <your_app_role> --jobs-role <your_jobs_role> prints.");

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

    public static readonly StartupCheck OxbowBehind = new(Area, OxbowSql.Behind + " " + OxbowSql.BehindFix);

    public static readonly StartupCheck OxbowBehindPrefixed = new(Area, OxbowSql.Behind + " " + OxbowSql.BehindFixPrefixed);

    public static readonly StartupCheck OxbowUnreachable = new(Area, OxbowSql.Unreachable);

    public static readonly StartupCheck OxbowUnrecorded = new(Area, OxbowSql.Unrecorded);

    /// <summary>A job whose args name someone the row's insert wasn't held to: one the database couldn't read (sealed), forged.</summary>
    public static readonly RunTimeCheck ForgedEnqueuer = new(Area,
        "Job {0} runs as {1}, but was enqueued by {2}, so it isn't run. Fix: enqueue through IJobs, which stores who enqueues as "
        + "the transaction's unit of work runs; a job's row is never written by hand.");

    /// <summary>A process whose row names a scope it was started in other than the one its args run it in: written by hand, forged.</summary>
    public static readonly RunTimeCheck ForgedTarget = new(Area,
        "Process {0} runs in {1}, but its row says it was started in {2}, so it isn't run. Fix: start it through IJobs.StartAsync, which "
        + "keeps where it was started as its row is inserted; a job's row is never written by hand.");

    public static readonly StartupCheck GuardHoldsNoOperation = new(Area,
        "{0} a discard, and Oxbow's attempt guard holds a process's attempt alone, so such a job's run couldn't hold its own and "
        + "every one would end as superseded. " + GrantsFix);

    /// <summary>
    /// A Host whose jobs' operations declare a discard: the guard holds an operation's job's attempt too, as this release's
    /// grants make it. Asked of the guard itself, as the caller the start's transaction runs as.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> EndsAsync(DbConnection connection, DbTransaction? transaction, IReadOnlyList<string> discarding,
        CancellationToken ct)
    {
        if (discarding.Count == 0)
        {
            return [];
        }
        // Named only once it's known to be there: a statement naming a missing function fails as it's planned.
        var holds = await ScalarAsync<bool?>(connection, transaction, """
            select coalesce(has_function_privilege(to_regprocedure('public.levee_oxbow_runs_as(text, jsonb, boolean)'), 'execute'), false)
            """, ct) == true
            && await ScalarAsync<bool?>(connection, transaction, """
                select public.levee_oxbow_runs_as('levee_operation', jsonb_build_array(coalesce(current_setting('levee.subject', true), ''),
                  coalesce(current_setting('levee.system', true), '') = 'on', null, false), true)
                """, ct) == true;
        return holds ? [] : [JobsRoleChecks.GuardHoldsNoOperation.Format(JobEndsUsed.Named(discarding))];
    }

    /// <summary>Oxbow's job table as configured, in <c>public</c>, where Levee holds it.</summary>
    private static string JobTableOf(OxbowOptions options) => $"public.{options.TablePrefix}job";

    /// <summary>What's missing of <see cref="OxbowSql.Guard(string)"/> on Oxbow's tables, as any role sees the catalog.</summary>
    internal static async Task<string?> GuardAsync(DbConnection connection, DbTransaction? transaction, OxbowOptions options, CancellationToken ct)
    {
        if (options.Schema != "public")
        {
            return $"Oxbow is configured in {options.Schema}, and Levee holds its tables in public";
        }
        var job = JobTableOf(options);
        var missing = await ScalarAsync<string?>(connection, transaction, $"""
            select concat_ws('; ',
              case when to_regclass('{job}') is null then '{job} doesn''t exist' end,
              case when to_regclass('{job}') is not null and not exists (select 1 from pg_attribute
                where attrelid = to_regclass('{job}') and attname = 'levee_enqueued_in' and not attisdropped) then 'no levee_enqueued_in column' end,
              case when to_regclass('{job}') is not null and not (select relrowsecurity from pg_class where oid = to_regclass('{job}'))
                then 'no row-level security on it' end,
              case when to_regclass('{job}') is not null and not exists (select 1 from pg_trigger
                where tgrelid = to_regclass('{job}') and tgname = 'levee_oxbow_enqueue' and tgenabled <> 'D') then 'no levee_oxbow_enqueue trigger' end,
              case when to_regclass('{job}') is not null and (select relforcerowsecurity from pg_class where oid = to_regclass('{job}'))
                then 'row-level security on it is forced, so its owner, and the functions it owns, see no job' end,
              case when to_regprocedure('public.levee_{options.TablePrefix}hold_attempt(bigint, timestamptz)') is null
                then 'no levee_{options.TablePrefix}hold_attempt function' end,
              case when to_regprocedure('public.levee_{options.TablePrefix}admits(xid8, text, bigint, text, smallint, text, text, jsonb, jsonb)') is null
                then 'no levee_{options.TablePrefix}admits function' end)
            """, ct);
        return string.IsNullOrEmpty(missing) ? null : missing;
    }

    /// <summary>
    /// Oxbow's functions Levee's own call, as any role sees the catalog: the queue at <see cref="OxbowSql.Version"/>, and each function
    /// there executable by the owner of each of Levee's grants' functions that call them (the inbound module's are held as it's
    /// installed). Asked only of a role that may read Oxbow's version, as its grants give it; one that can't is the grants' to name.
    /// </summary>
    internal static async Task<string?> FunctionsAsync(DbConnection connection, DbTransaction? transaction, OxbowOptions options, CancellationToken ct)
    {
        var prefix = options.TablePrefix;
        var recorded = await ScalarAsync<string>(connection, transaction, $"""
            select case when to_regclass('public.{prefix}migration') is null then 'missing'
              when has_table_privilege('public.{prefix}migration', 'select') then 'readable' else 'unreadable' end
            """, ct);
        if (recorded == "missing")
        {
            return JobsRoleChecks.OxbowUnrecorded.Format(prefix);
        }
        if (recorded != "readable")
        {
            return null;
        }
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            select (select coalesce(max(version), 0) from public.{prefix}migration),
              (select string_agg(f.name || ' (' || coalesce(o.rolname, 'missing') || ')', ', ' order by f.name, o.rolname)
               from unnest(@functions::text[]) f(name)
               left join (select distinct r.rolname from pg_catalog.pg_proc p join pg_catalog.pg_roles r on r.oid = p.proowner
                 where p.oid = any (select to_regprocedure(c) from unnest(@callers::text[]) c)) o on true
               where to_regprocedure(f.name) is null or (o.rolname is not null and not has_function_privilege(o.rolname, to_regprocedure(f.name), 'execute')))
            """;
        command.Parameters.Add(new NpgsqlParameter("functions", OxbowSql.Functions(prefix)));
        command.Parameters.Add(new NpgsqlParameter("callers", OxbowSql.Callers(prefix)));
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var installed = reader.GetInt32(0).ToString(CultureInfo.InvariantCulture);
        if (reader.GetInt32(0) >= OxbowSql.Version)
        {
            return reader.IsDBNull(1) ? null : JobsRoleChecks.OxbowUnreachable.Format(prefix, installed, reader.GetString(1));
        }
        return prefix == "oxbow_" ? JobsRoleChecks.OxbowBehind.Format(prefix, installed) : JobsRoleChecks.OxbowBehindPrefixed.Format(prefix, installed);
    }

    /// <summary>The app's role, on its own connection: enqueue on Oxbow's queue, nothing more.</summary>
    internal static async Task<IReadOnlyList<string>> AppAsync(DbConnection connection, DbTransaction? transaction, OxbowOptions options,
        IReadOnlyList<string> tables, CancellationToken ct)
    {
        if (await GuardAsync(connection, transaction, options, ct) is { } missing)
        {
            return [JobsRoleChecks.GuardMissing.Format(missing)];
        }
        if (await FunctionsAsync(connection, transaction, options, ct) is { } behind)
        {
            return [behind];
        }
        var role = await ScalarAsync<string>(connection, transaction, "select current_user::text", ct);
        var job = JobTableOf(options);
        // What enqueuing needs, by Oxbow's insert: the columns it names, the row read back (RETURNING) as policy lets it, and its
        // unique duplicate named by an update of its kind to itself; and Oxbow's schema version, read as it starts. Anything
        // else, on any of Oxbow's tables, or a policy of anyone's but Levee's that lets it see more, reaches past it.
        var beyond = await ScalarAsync<string?>(connection, transaction, $"""
            select string_agg(what, '; ' order by what) from (
              select format('%s on %s', p, c.oid::regclass) as what
              from unnest(@tables::text[]) t(name) join pg_class c on c.oid = to_regclass(t.name)
              cross join unnest(array['SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE', 'REFERENCES', 'TRIGGER']) p
              where has_table_privilege(c.oid, p)
                and not (c.oid = '{job}'::regclass and p = 'SELECT') and not (c.oid = to_regclass('public.{options.TablePrefix}migration') and p = 'SELECT')
              union all
              select format('%s on columns of %s', p, c.oid::regclass)
              from unnest(@tables::text[]) t(name) join pg_class c on c.oid = to_regclass(t.name)
              cross join unnest(array['SELECT', 'INSERT', 'UPDATE', 'REFERENCES']) p
              where c.oid <> '{job}'::regclass and has_any_column_privilege(c.oid, p) and not has_table_privilege(c.oid, p)
              union all
              select format('%s on %s.%s', p, '{job}', a.attname)
              from pg_attribute a cross join unnest(array['INSERT', 'UPDATE', 'REFERENCES']) p
              where a.attrelid = '{job}'::regclass and a.attnum > 0 and not a.attisdropped
                and has_column_privilege(a.attrelid, a.attnum, p) and not has_table_privilege(a.attrelid, p)
                and not (p = 'UPDATE' and a.attname = 'kind') and not (p = 'INSERT' and a.attname = any (@columns::text[]))
              union all
              select format('the policy %s on %s applies to it', p.polname, p.polrelid::regclass) from pg_policy p
              where p.polrelid = any (select to_regclass(t) from unnest(@tables::text[]) t)
                and p.polname not in ('levee_oxbow_enqueue', 'levee_oxbow_enqueued', 'levee_oxbow_enqueued_again')
                and (0 = any(p.polroles) or exists (select 1 from unnest(p.polroles) r where pg_has_role(current_user, r, 'member')))
              union all
              select 'no levee_oxbow_enqueue policy names it' where not exists (select 1 from pg_policy p
                where p.polrelid = '{job}'::regclass and p.polname = 'levee_oxbow_enqueue'
                  and exists (select 1 from unnest(p.polroles) r where r = (select oid from pg_roles where rolname = current_user)))
            ) held
            """, ct, ("tables", tables.ToArray()), ("columns", OxbowSql.InsertColumns));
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
        if (await FunctionsAsync(connection, null, options, ct) is { } behind)
        {
            return [behind];
        }
        var job = JobTableOf(options);
        var workerGrants = WorkerGrants(options.TablePrefix);
        await using var command = new NpgsqlCommand($"""
            select current_user::text,
              exists (select 1 from pg_policy p where p.polrelid = '{job}'::regclass and p.polname = 'levee_oxbow_enqueue'
                and exists (select 1 from unnest(p.polroles) r where pg_has_role(current_user, r, 'member'))),
              concat_ws('; ',
                (select case when r.rolsuper then 'it''s a superuser' when r.rolbypassrls then 'it bypasses row-level security' end
                 from pg_roles r where r.rolname = current_user),
                case when pg_has_role(current_user, (select relowner from pg_class where oid = '{job}'::regclass), 'member')
                  then 'it owns ' || '{job}' end,
                case when not exists (select 1 from pg_policy p where p.polrelid = '{job}'::regclass and p.polname = 'levee_oxbow_worker'
                  and exists (select 1 from unnest(p.polroles) r where r = (select oid from pg_roles where rolname = current_user)))
                  then 'no levee_oxbow_worker policy names it' end),
              (select string_agg(format('%s on %s', g.privilege, g.object), ', ' order by g.object, g.privilege)
               from unnest(@kinds::text[], @objects::text[], @privileges::text[]) g(kind, object, privilege)
               where not case g.kind
                 when 'schema' then has_schema_privilege(g.object, g.privilege)
                 when 'sequence' then has_sequence_privilege(g.object, g.privilege)
                 when 'function' then has_function_privilege(g.object, g.privilege)
                 else has_table_privilege(g.object, g.privilege) end),
              (select string_agg(c.oid::regclass::text, ', ' order by c.oid::regclass::text) from pg_class c
               join pg_namespace s on s.oid = c.relnamespace
               where c.relkind in ('r', 'p', 'v', 'm', 'f') and s.nspname <> 'information_schema' and s.nspname not like E'pg\\_%'
                 and not (s.nspname || '.' || c.relname = any (@tables))
                 and not exists (select 1 from pg_depend e where e.classid = 'pg_class'::regclass and e.objid = c.oid and e.deptype = 'e')
                 and (has_table_privilege(c.oid, 'select') or has_table_privilege(c.oid, 'insert') or has_table_privilege(c.oid, 'update')
                   or has_table_privilege(c.oid, 'delete') or has_any_column_privilege(c.oid, 'select')
                   or has_any_column_privilege(c.oid, 'insert') or has_any_column_privilege(c.oid, 'update')))
            """, connection);
        command.Parameters.AddWithValue("tables", tables.ToArray());
        command.Parameters.AddWithValue("kinds", workerGrants.Select(g => g.Kind).ToArray());
        command.Parameters.AddWithValue("objects", workerGrants.Select(g => g.Object).ToArray());
        command.Parameters.AddWithValue("privileges", workerGrants.Select(g => g.Privilege).ToArray());
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var role = reader.GetString(0);
        if (reader.GetBoolean(1))
        {
            return [JobsRoleChecks.WorkerIsApp.Format(role)];
        }
        var refusals = new List<string>();
        var unfit = string.Join("; ", new[] { reader.GetString(2), reader.IsDBNull(3) ? "" : $"it lacks {reader.GetString(3)}" }.Where(u => u.Length > 0));
        if (unfit.Length > 0)
        {
            refusals.Add(JobsRoleChecks.NoJobsRole.Format(role, unfit));
        }
        if (!reader.IsDBNull(4))
        {
            refusals.Add(JobsRoleChecks.JobsRoleReach.Format(role, reader.GetString(4)));
        }
        return refusals;
    }

    /// <summary>
    /// What Oxbow's worker needs, read from Oxbow's own grants (<c>OxbowSchema.GetGrants</c>) rather than listed here, so a
    /// release of Oxbow that needs more is checked for it.
    /// </summary>
    internal static (string Kind, string Object, string Privilege)[] WorkerGrants(string prefix) => [.. OxbowSchema.GetGrants("levee_jobs", "public", prefix)
        .Split(';').Select(g => GrantStatement().Match(g)).Where(m => m.Success)
        .SelectMany(m => (m.Groups["kind"].Value.ToLowerInvariant() switch { "" => "table", var kind => kind }, m.Groups["objects"].Value) switch
        {
            ("function", var function) => [("function", function.Trim(), m.Groups["privileges"].Value.Trim())],
            (var kind, var objects) => objects.Split(',').SelectMany(o => m.Groups["privileges"].Value.Split(',').Select(p => (kind, o.Trim(), p.Trim()))),
        })
        // Only the owner migrates (Levee revokes these), whatever a release of Oxbow grants on its migration table.
        .Where(g => !(g.Item2.EndsWith(prefix + "migration", StringComparison.Ordinal) && g.Item3 != "SELECT"))];

    [System.Text.RegularExpressions.GeneratedRegex(@"GRANT\s+(?<privileges>.+?)\s+ON\s+(?:(?<kind>SCHEMA|SEQUENCE|FUNCTION)\s+)?(?<objects>.+?)\s+TO\s", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline)]
    private static partial System.Text.RegularExpressions.Regex GrantStatement();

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
/// The jobs role, as the Host starts, on Levee's start checks (before any hosted service, Oxbow's included): a data source that
/// isn't it never works the queue. The app's role is held on its own connection by the isolation check (OwnedRelations.Verify).
/// </summary>
internal sealed class JobsRoleAtStart : ILeveeStartCheck
{
    public async Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<OxbowOptions>>().Value;
        if (!services.GetRequiredService<LeveeOxbowRoles>().Works)
        {
            // One that only enqueues holds no jobs role, and must work nothing on the app's.
            return options.Queues.Count == 0 && options.PeriodicJobs.Count == 0
                ? []
                : [JobsRoleChecks.WorksWithoutJobsRole.Format(string.Join(", ", options.Queues.Keys.Concat(options.PeriodicJobs.Select(p => p.Name ?? "a periodic job")).Order(StringComparer.Ordinal)))];
        }
        var jobs = services.GetRequiredKeyedService<NpgsqlDataSource>(LeveeOxbow.JobsDataSource);
        try
        {
            return await JobsRoleChecks.JobsAsync(jobs, options, services.GetRequiredService<OwnedRelations>().Names, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && DatabaseTlsChecks.Handshake(e) is { } untrusted)
        {
            return [DatabaseTlsChecks.Untrusted.Format("Oxbow's data source, the jobs role's,",
                DatabaseTlsChecks.Against(new NpgsqlConnectionStringBuilder(jobs.ConnectionString).RootCertificate), untrusted.Message)];
        }
    }
}

/// <summary>Whether this process was given the jobs role's data source: only one that works no queue goes without.</summary>
internal sealed record LeveeOxbowRoles(bool Works);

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
/// <summary>The platform a job of Levee's own is being enqueued as (<see cref="IPlatformJobs"/>), for its insert alone.</summary>
internal sealed class PlatformEnqueue
{
    public SystemPrincipal? As { get; set; }
}

internal sealed class LeveeEnqueue(IAmbientTransaction ambient, PlatformEnqueue platform) : IJobInsertMiddleware
{
    public async Task<IReadOnlyList<InsertResult>> InvokeAsync(JobInsertContext context, JobInsertDelegate next)
    {
        if (platform.As is { } caller && ambient.Current is ({ } connection, { } transaction))
        {
            // The queue's insert policy holds a job to the caller the transaction runs as: for this insert alone, that's the
            // platform it's enqueued as; the operation's own caller is back before anything else runs in the transaction.
            var was = await SettingsAsync(connection, transaction,
                "select current_setting($1, true), current_setting($2, true), current_setting($3, true), current_setting($4, true), current_setting($5, true)",
                [OxbowSql.SubjectSetting, OxbowSql.SystemSetting, OxbowSql.CallerScopeSetting, OxbowSql.CallerHolderSetting, OxbowSql.CallerParentSetting], context.CancellationToken);
            await SettingsAsync(connection, transaction,
                "select set_config($1, $6, true), set_config($2, 'on', true), set_config($3, '', true), set_config($4, '', true), set_config($5, '', true)",
                [OxbowSql.SubjectSetting, OxbowSql.SystemSetting, OxbowSql.CallerScopeSetting, OxbowSql.CallerHolderSetting, OxbowSql.CallerParentSetting, caller.Subject],
                context.CancellationToken);
            try
            {
                return await InsertAsync(context, next);
            }
            finally
            {
                await SettingsAsync(connection, transaction,
                    "select set_config($1, $6, true), set_config($2, $7, true), set_config($3, $8, true), set_config($4, $9, true), set_config($5, $10, true)",
                    [OxbowSql.SubjectSetting, OxbowSql.SystemSetting, OxbowSql.CallerScopeSetting, OxbowSql.CallerHolderSetting, OxbowSql.CallerParentSetting,
                        was[0] ?? "", was[1] ?? "", was[2] ?? "", was[3] ?? "", was[4] ?? ""], CancellationToken.None);
            }
        }
        return await InsertAsync(context, next);
    }

    private static async Task<string?[]> SettingsAsync(System.Data.Common.DbConnection connection, System.Data.Common.DbTransaction transaction, string sql,
        string[] values, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var value in values)
        {
            var parameter = command.CreateParameter();
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return [.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : reader.GetString(i))];
    }

    private async Task<IReadOnlyList<InsertResult>> InsertAsync(JobInsertContext context, JobInsertDelegate next)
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
        OperationJob j => new(j.Subject, j.System, j.Scope, Unscoped: false, j.Holder),
        ParentOperationJob j => new(j.Subject, j.System, Scope: null, Unscoped: false, Parent: j.Parent),
        SealedOperationJob j => new(j.Subject, j.System, j.Scope, Unscoped: false, j.Holder),
        ProcessJob j => new(j.Subject, j.System, j.Scope, j.Unscoped, j.Holder),
        SealedProcessJob j => new(j.Subject, j.System, j.Scope, j.Unscoped, j.Holder),
        _ => null,
    };
}

/// <summary>The scope a job was authorized in, as its row keeps it (<see cref="OxbowSql.Target"/>), and what a cancel left there.</summary>
internal static class JobTarget
{
    public static JsonObject Of(WorkScope scope)
    {
        var target = new JsonObject { [OxbowSql.Target] = scope.LedgerKey, [OxbowSql.TargetHolder] = scope.Holder };
        if (scope.EveryHolder)
        {
            target[OxbowSql.TargetHolders] = "any";
        }
        return target;
    }

    /// <summary>
    /// Null for a row that names none (queued before it was kept); anything but a key or no one's reads as the platform's. Its
    /// holder as the row names it, none and no every-holder reach for a row from before holders were kept.
    /// </summary>
    public static WorkScope? Read(JsonElement metadata) =>
        metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty(OxbowSql.Target, out var target)
            ? (target.ValueKind == JsonValueKind.String && target.GetString() is { } key
                ? key.Length == 0 ? new WorkScope(null, ReadOnly: false) { Unscoped = true } : new WorkScope(key, ReadOnly: false)
                : new WorkScope(null, ReadOnly: false)) with
            {
                Holder = metadata.TryGetProperty(OxbowSql.TargetHolder, out var holder) && holder.ValueKind == JsonValueKind.String ? holder.GetString() : null,
                EveryHolder = metadata.TryGetProperty(OxbowSql.TargetHolders, out var holders) && holders.ValueKind == JsonValueKind.String && holders.GetString() == "any",
            }
            : null;

    /// <summary>
    /// Whether a cancel was asked of the job since it was last made to run again: one a rescue let run again before the cancel
    /// committed (its decision kept the mark).
    /// </summary>
    public static bool Cancelled(JsonElement metadata) =>
        metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty(OxbowSql.CancelRequested, out _);

    /// <summary>
    /// Such a run, not run: a snooze, which Oxbow's completer turns into the cancel its mark asks for whatever attempts are
    /// left, as it does a run that stopped on its token.
    /// </summary>
    public static JobSnoozeException Unrun => new(TimeSpan.Zero);
}

/// <summary>
/// Who enqueued a job, as its metadata names them: what the insert policy held to the transaction's caller. Its holder (an
/// operation's job's enqueuer's, a process's where it was started) is named only where there is one, so a stamp holding none is
/// what it was before holders.
/// </summary>
internal sealed record JobCaller(string Subject, bool System, string? Scope, bool Unscoped, string? Holder = null, string? Parent = null)
{
    public JsonObject ToNode()
    {
        var node = new JsonObject { ["subject"] = Subject, ["system"] = System, ["scope"] = Scope, ["unscoped"] = Unscoped };
        if (Holder is not null)
        {
            node["holder"] = Holder;
        }
        // The parent a member's consent queued it under (0.33.0): the queue's guard holds it to the enqueuing transaction's.
        if (Parent is not null)
        {
            node["parent"] = Parent;
        }
        return node;
    }

    /// <summary>
    /// Stamps a job queued before stamps with who its envelope names, as the jobs role, in <paramref name="table"/>, the job
    /// table it's in; one stamped already is left as it is.
    /// </summary>
    public static async Task StampAsync(NpgsqlDataSource jobs, string table, long id, JsonElement metadata, JobCaller caller, CancellationToken ct)
    {
        if (metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty(OxbowSql.EnqueuedBy, out _))
        {
            return;
        }
        await using var stamp = jobs.CreateCommand(
            $"update {table} set metadata = metadata || jsonb_build_object('{OxbowSql.EnqueuedBy}', @by::jsonb) where id = @id and not metadata ? '{OxbowSql.EnqueuedBy}'");
        stamp.Parameters.AddWithValue("by", caller.ToNode().ToJsonString());
        stamp.Parameters.AddWithValue("id", id);
        await stamp.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Null when the job runs as whoever its row says enqueued it, or a row the app's role didn't write (the jobs role's, a
    /// periodic run's), which no policy named; else who the row says did.
    /// </summary>
    public static string? Refusal(JsonElement metadata, string subject, bool system, string? scope, bool unscoped, string? holder, string? parent = null)
    {
        if (metadata.ValueKind != JsonValueKind.Object || !metadata.TryGetProperty(OxbowSql.EnqueuedBy, out var by))
        {
            return null;
        }
        static string? Text(JsonElement by, string name) => by.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        static bool Flag(JsonElement by, string name) => by.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        var stored = by.ValueKind == JsonValueKind.Object
            ? new JobCaller(Text(by, "subject") ?? "", Flag(by, "system"), Text(by, "scope"), Flag(by, "unscoped"), Text(by, "holder"), Text(by, "parent"))
            : new JobCaller("", false, null, false);
        return stored == new JobCaller(subject, system, scope, unscoped, holder, parent) ? null
            : $"{stored.Subject} (system: {stored.System}, scope: {stored.Scope ?? "none"}{(stored.Holder is { } held ? $", holder: {held}" : "")}{(stored.Parent is { } under ? $", parent: {under}" : "")})";
    }
}
