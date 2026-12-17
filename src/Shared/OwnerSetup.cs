using System.Text.RegularExpressions;
using Npgsql;

namespace Levee;

/// <summary>What a database holds of Levee's, Oxbow's and the app's migrations, as its owner reads it.</summary>
/// <param name="JobsVersion">Oxbow's schema version, 0 when its tables aren't there.</param>
/// <param name="JobsGuard">Whether Oxbow's queue is held to who enqueues (<see cref="OxbowSql.Guard"/>).</param>
/// <param name="Applied">The app's EF migrations applied, by id.</param>
/// <param name="Runtime">The role Levee's grants name as the app's (<c>levee_runtime()</c>), where they've run.</param>
/// <param name="Worker">The role Oxbow's grants name as the jobs role, where they've run.</param>
/// <param name="Enqueues">Whether <paramref name="Runtime"/> holds Oxbow's grants now: Levee's reset of the role takes them back.</param>
/// <param name="Drains">The roles that read every scope's audit and its aggregates as a drain does, and hold what each installed module declares for a drain (the events module's cursor and replay): what the drains' grants gave.</param>
/// <param name="DrainReaders">The roles a drain's policy still lets read every scope's audit, whatever else of the drains' grants they've lost.</param>
/// <param name="Modules">Each module of Levee's own installed, at its schema's version, where Levee's schema records them.</param>
/// <param name="DrainsDeclared">The drains' roles the owner's <c>LeveeSchema.Drains</c> recorded as the app declares them, which its next run
/// takes back once no drain names them; null where it never ran.</param>
internal sealed record OwnerState(bool LeveeSchema, int JobsVersion, bool JobsGuard, IReadOnlySet<string> Applied, string? Runtime = null, string? Worker = null,
    bool Enqueues = false, IReadOnlySet<string>? Drains = null, IReadOnlySet<string>? DrainReaders = null, IReadOnlyDictionary<string, int>? Modules = null,
    IReadOnlySet<string>? DrainsDeclared = null)
{
    public static OwnerState Empty { get; } = new(false, 0, false, new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>
/// What the database's owner runs around the app's migrations, as production's owner does: the app's role and the jobs
/// role, logins that are no superuser, don't bypass row-level security and own nothing; PUBLIC's defaults revoked; Levee's
/// schema and Oxbow's tables before the migrations, the job table named and the roles granted after. One definition,
/// compiled into Levee.Testing, whose database is fresh each run, and into <c>dotnet levee dev</c>, whose database is kept:
/// each step is safe to run again on a database it already ran on, and brings one from an earlier release up to date.
/// </summary>
internal static partial class OwnerSetup
{
    /// <summary>The development password of every role a test or dev makes: its database is reached only from the machine it runs on.</summary>
    public const string Password = "levee";

    /// <summary>Each role as production's owner makes it (<c>LeveeSchema.Roles</c>), with the development password.</summary>
    public static string Roles(params string[] roles) =>
        EntityFrameworkCore.LeveeSchema.Roles(roles) + string.Concat(roles.Select(role => $"alter role {Identifier(role)} password '{Password}';\n"));

    /// <summary>
    /// Levee's schema, as the app's first migration makes it (<c>AddLeveeSchema</c>, <c>dotnet levee db schema</c>): made where
    /// it isn't, brought up to date where it is, so it's the same before or after a migration that makes it too.
    /// </summary>
    public static string LeveeSchema(string schema) =>
        $"create schema if not exists {Identifier(schema)};\n{EntityFrameworkCore.LeveeSchema.Create(schema)}";

    /// <summary>
    /// Oxbow's tables: installed where they aren't, migrated to this release's version where they're older, and held to who
    /// enqueues, as <c>LeveeJobsSchema.Create</c> does; their job table is named after the migrations, in <see cref="Grants"/>,
    /// whoever made the tables.
    /// </summary>
    public static string JobsSchema() => OxbowSql.Sql;

    /// <summary>
    /// After the migrations: Oxbow's job table named for processes' keys, then the grants <c>dotnet levee db grants</c> prints,
    /// Oxbow's as <c>LeveeJobsSchema.Grants</c> gives them.
    /// </summary>
    public static string Grants(string schema, string app, string? jobs) =>
        (jobs is null ? "" : JobTable(schema) + "\n")
        + EntityFrameworkCore.LeveeSchema.Grants(Identifier(app), schema, jobs is null ? null : OxbowSql.Granted(app, jobs, schema));

    /// <summary>Oxbow's job table named for processes' keys, where it's there, without the grants.</summary>
    public static string JobTable(string schema) => EntityFrameworkCore.LeveeSchema.DefaultJobTable(schema);

    public static async Task<OwnerState> StateAsync(string owner, string schema, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand($"""
            select to_regclass('{Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.AuditTable}') is not null,
              to_regprocedure('public.levee_oxbow_enqueue()') is not null,
              to_regclass('public.oxbow_migration') is not null,
              to_regclass('public."__EFMigrationsHistory"') is not null,
              to_regprocedure('{Identifier(schema)}.levee_runtime()') is not null,
              (select min(r.rolname) from pg_catalog.pg_policy p join pg_catalog.pg_roles r on r.oid = any(p.polroles)
                 where p.polname = 'levee_oxbow_worker' and p.polrelid = to_regclass('public.oxbow_job'))
            """, connection);
        bool levee, guard, jobs, history, granted;
        string? worker;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            await reader.ReadAsync(ct).ConfigureAwait(false);
            (levee, guard, jobs, history, granted) = (reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4));
            worker = reader.IsDBNull(5) ? null : reader.GetString(5);
        }
        string? runtime = null;
        var enqueues = false;
        if (granted)
        {
            // Its own statement: a function that isn't there can't be named in one, even where it isn't called.
            await using var read = new NpgsqlCommand($"""
                select r.role, to_regclass('public.oxbow_job') is not null and exists (select from pg_catalog.pg_roles where rolname = r.role)
                    and pg_catalog.has_table_privilege(r.role, 'public.oxbow_job', 'select')
                from (select {Identifier(schema)}.levee_runtime() as role) r
                """, connection);
            await using var reader = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await reader.ReadAsync(ct).ConfigureAwait(false);
            (runtime, enqueues) = (reader.GetString(0), reader.GetBoolean(1));
        }
        var drains = new HashSet<string>(StringComparer.Ordinal);
        var readers = new HashSet<string>(StringComparer.Ordinal);
        if (levee)
        {
            var audit = $"{Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.AuditTable}";
            var aggregates = $"{Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.AuditAggregateTable}";
            var cursor = $"{Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.EventCursorTable}";
            // Its own statement: an installation from before 0.17.0 has no registry to name.
            await using var registered = new NpgsqlCommand($"select to_regclass('{Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.ModuleTableTable}') is not null "
                + $"and to_regclass('{Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.ModuleFunctionTable}') is not null", connection);
            // What the modules installed declare for a drain, each privilege apart; before 0.17.0, the drains' cursor and replay, which core made.
            var declared = (bool)(await registered.ExecuteScalarAsync(ct).ConfigureAwait(false))! ? $"""
                not exists (select from {Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.ModuleTableTable} t cross join unnest(t.privileges) v
                  where t.role = 'drain' and to_regclass(t.relation) is not null and not pg_catalog.has_table_privilege(r.oid, to_regclass(t.relation), v))
                and not exists (select from {Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.ModuleFunctionTable} f
                  where f.role = 'drain' and to_regprocedure(f.function) is not null and not pg_catalog.has_function_privilege(r.oid, to_regprocedure(f.function), 'execute'))
                """ : $"""
                to_regclass('{cursor}') is not null and pg_catalog.has_table_privilege(r.oid, '{cursor}', 'select')
                  and pg_catalog.has_table_privilege(r.oid, '{cursor}', 'insert') and pg_catalog.has_table_privilege(r.oid, '{cursor}', 'update')
                  -- The replay's functions, where the schema has them (0.10.0): null where it doesn't.
                  and coalesce(pg_catalog.has_function_privilege(r.oid, to_regprocedure('{Identifier(schema)}.levee_event_replay_take(text, text, integer)'), 'execute'), true)
                  and coalesce(pg_catalog.has_function_privilege(r.oid, to_regprocedure('{Identifier(schema)}.levee_event_replay_settle(text, text[], text)'), 'execute'), true)
                """;
            await using var read = new NpgsqlCommand($"""
                select distinct r.rolname,
                  pg_catalog.has_table_privilege(r.oid, '{aggregates}', 'select')
                    and exists (select from pg_catalog.pg_policy a where a.polrelid = to_regclass('{aggregates}') and a.polname = left('levee_drain_' || r.rolname, 63))
                    and {declared}
                from pg_catalog.pg_policy p join pg_catalog.pg_roles r on r.oid = any(p.polroles)
                -- Its name as Postgres keeps it: cut to 63 bytes, for a role named near the limit.
                where p.polrelid = to_regclass('{audit}') and p.polname = left('levee_drain_' || r.rolname, 63)
                  and pg_catalog.has_table_privilege(r.oid, '{audit}', 'select')
                """, connection);
            await using var reader = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                readers.Add(reader.GetString(0));
                if (reader.GetBoolean(1))
                {
                    drains.Add(reader.GetString(0));
                }
            }
        }
        var version = 0;
        if (jobs)
        {
            await using var read = new NpgsqlCommand("select coalesce(max(version), 0)::int from public.oxbow_migration", connection);
            version = (int)(await read.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }
        var applied = new HashSet<string>(StringComparer.Ordinal);
        if (history)
        {
            await using var read = new NpgsqlCommand("""select "MigrationId" from public."__EFMigrationsHistory" """, connection);
            await using var reader = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                applied.Add(reader.GetString(0));
            }
        }
        HashSet<string>? declaredDrains = null;
        if (levee)
        {
            // Its own statement: a database no LeveeSchema.Drains ran on has no record to name.
            await using var recorded = new NpgsqlCommand(
                $"select to_regclass('{Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.DrainRoleTable}') is not null", connection);
            if ((bool)(await recorded.ExecuteScalarAsync(ct).ConfigureAwait(false))!)
            {
                declaredDrains = new HashSet<string>(StringComparer.Ordinal);
                await using var read = new NpgsqlCommand(
                    $"select g.rolname from {Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.DrainRoleTable} d join pg_catalog.pg_roles g on g.oid = d.role", connection);
                await using var reader = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    declaredDrains.Add(reader.GetString(0));
                }
            }
        }
        var modules = new Dictionary<string, int>(StringComparer.Ordinal);
        if (levee)
        {
            // Its own statement: an installation from before 0.17.0 has no table to name.
            await using var exists = new NpgsqlCommand($"select to_regclass('{Identifier(schema)}.levee_module') is not null", connection);
            if ((bool)(await exists.ExecuteScalarAsync(ct).ConfigureAwait(false))!)
            {
                await using var read = new NpgsqlCommand($"select name, version from {Identifier(schema)}.levee_module", connection);
                await using var reader = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    modules[reader.GetString(0)] = reader.GetInt32(1);
                }
            }
        }
        return new(levee, version, guard, applied, runtime, worker, enqueues, drains, readers, modules, declaredDrains);
    }

    public static async Task ExecuteAsync(string connectionString, string sql, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return;
        }
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary><paramref name="owner"/>'s connection string as <paramref name="role"/>, with the password every role here has.</summary>
    public static string As(string owner, string role) => new NpgsqlConnectionStringBuilder(owner) { Username = role, Password = Password }.ConnectionString;

    public static string Identifier(string identifier) => SqlName().IsMatch(identifier)
        ? identifier
        : throw new ArgumentException($"\"{identifier}\" isn't a Postgres identifier: lowercase letters, digits and underscores.", nameof(identifier));

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex SqlName();
}
