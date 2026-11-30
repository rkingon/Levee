using System.Text.RegularExpressions;
using Npgsql;
using Oxbow;

namespace Levee;

/// <summary>What a database holds of Levee's, Oxbow's and the app's migrations, as its owner reads it.</summary>
/// <param name="JobsVersion">Oxbow's schema version, 0 when its tables aren't there.</param>
/// <param name="JobsGuard">Whether Oxbow's queue is held to who enqueues (<see cref="OxbowSql.Guard"/>).</param>
/// <param name="Applied">The app's EF migrations applied, by id.</param>
internal sealed record OwnerState(bool LeveeSchema, int JobsVersion, bool JobsGuard, IReadOnlySet<string> Applied)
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

    /// <summary>Each role made where it isn't, and held where it is to what the app's roles may be; PUBLIC's defaults revoked.</summary>
    public static string Roles(params string[] roles) => string.Concat(roles.Select(role => $"""
        do $levee$ begin
          if not exists (select from pg_catalog.pg_roles where rolname = '{Identifier(role)}') then create role {role}; end if;
        end $levee$;
        alter role {role} login password '{Password}' nosuperuser nobypassrls nocreaterole nocreatedb;

        """)) + """
        revoke create on schema public from public;
        do $levee$ begin execute format('revoke temporary on database %I from public', current_database()); end $levee$;
        """;

    /// <summary>Levee's schema: made where it isn't (<c>dotnet levee db schema</c>), brought up to date where it is.</summary>
    public static string LeveeSchema(OwnerState state, string schema) => state.LeveeSchema
        ? EntityFrameworkCore.LeveeSchema.Upgrade(schema)
        : $"create schema if not exists {Identifier(schema)};\n{EntityFrameworkCore.LeveeSchema.Create(schema)}";

    /// <summary>
    /// Oxbow's tables: installed where they aren't, migrated to this release's version where they're older, and held to who
    /// enqueues, as <c>LeveeJobsSchema.Create</c> and <c>Upgrade</c> do; their job table is named after the migrations, in <see cref="Grants"/>,
    /// whoever made the tables.
    /// </summary>
    public static string JobsSchema(OwnerState state) => state.JobsVersion switch
    {
        0 => OxbowSql.Sql,
        var version when version < OxbowSchema.LatestVersion =>
            string.Join("\n", OxbowSchema.GetMigrations(version, OxbowSchema.LatestVersion).Select(m => $"-- Oxbow schema version {m.Version}\n{m.Sql}")) + "\n" + OxbowSql.Guard(),
        _ => OxbowSql.Guard(),
    };

    /// <summary>
    /// After the migrations: Oxbow's job table named for processes' keys, then the grants <c>dotnet levee db grants</c> prints,
    /// Oxbow's as <c>LeveeJobsSchema.Grants</c> gives them.
    /// </summary>
    public static string Grants(string schema, string app, string? jobs) =>
        (jobs is null ? "" : EntityFrameworkCore.LeveeSchema.DefaultJobTable(schema) + "\n")
        + EntityFrameworkCore.LeveeSchema.Grants(Identifier(app), schema, jobs is null ? null : OxbowSql.Granted(app, jobs, schema));

    public static async Task<OwnerState> StateAsync(string owner, string schema, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand($"""
            select to_regclass('{Identifier(schema)}.{EntityFrameworkCore.LeveeSchema.AuditTable}') is not null,
              to_regprocedure('public.levee_oxbow_enqueue()') is not null,
              to_regclass('public.oxbow_migration') is not null,
              to_regclass('public."__EFMigrationsHistory"') is not null
            """, connection);
        bool levee, guard, jobs, history;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            await reader.ReadAsync(ct).ConfigureAwait(false);
            (levee, guard, jobs, history) = (reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3));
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
        return new(levee, version, guard, applied);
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
