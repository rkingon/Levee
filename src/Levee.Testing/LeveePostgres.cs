using System.Data.Common;
using Levee.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Levee.Testing;

/// <summary>What <see cref="LeveePostgres.StartAsync"/> sets up, beyond Levee's own schema and grants.</summary>
public sealed record LeveePostgresOptions
{
    /// <summary>The image, as production runs it.</summary>
    public string Image { get; init; } = "postgres:17-alpine";

    /// <summary>The role the app connects as: no superuser, no bypassing row-level security, owning nothing.</summary>
    public string Role { get; init; } = "app";

    /// <summary>The database, by the name the app's own owner SQL uses for it (<c>grant connect on database app</c>).</summary>
    public string Database { get; init; } = "postgres";

    /// <summary>
    /// Whether Levee's schema is run before <see cref="Migrate"/>, as <c>dotnet levee db schema</c> prints it. Off when the
    /// app's own migrations add it (<c>migrationBuilder.AddLeveeSchema()</c>), as they do in production.
    /// </summary>
    public bool LeveeSchema { get; init; } = true;

    /// <summary>
    /// For an app that registers <c>AddLeveeOxbow</c>: Oxbow's grants after Levee's, as <c>dotnet levee db grants --jobs</c>
    /// prints them, and its tables unless <see cref="JobsSchema"/> is off.
    /// </summary>
    public bool Jobs { get; init; }

    /// <summary>
    /// With <see cref="Jobs"/>, whether Oxbow's tables are run before <see cref="Migrate"/>, as
    /// <c>dotnet levee db schema --jobs</c> prints them. Off when the app's own migrations or Tool install them, whichever
    /// installs Levee's.
    /// </summary>
    public bool JobsSchema { get; init; } = true;

    /// <summary>The schema Levee's objects are in, as production has them (<c>LeveeSchema.Create(schema)</c>): its grants follow.</summary>
    public string Schema { get; init; } = "public";

    /// <summary>The app's schema, run as the owner after Levee's: its migrations (<c>Database.MigrateAsync</c>), given the owner's connection string.</summary>
    public Func<string, CancellationToken, Task>? Migrate { get; init; }

    /// <summary>SQL the owner runs after <see cref="Migrate"/>: each table's isolation policy, seed rows.</summary>
    public string? Sql { get; init; }

    /// <summary>SQL the owner runs after Levee's grants: another package's (Oxbow's), or the app's own narrowing.</summary>
    public string? Grants { get; init; }

    /// <summary>
    /// For an app that drains product events (<c>AddLeveeEvents</c>): a role of its own for the drains, granted
    /// <c>LeveeSchema.DrainGrants</c>, whose connection string is <see cref="LeveePostgres.Drain"/>.
    /// </summary>
    public string? DrainRole { get; init; }
}

/// <summary>
/// Postgres for pipeline tests as production has it. The dispatcher's guarantees (row-level security, the guard on the
/// context, the audit) live in the database, so a test of the pipeline runs against one, not a fake.
/// </summary>
[Brief("A test of the pipeline as production runs it",
    Shape = "The scaffold's PipelineFixture: the Host's own composition (WebApplicationFactory<Entry>) on LeveePostgres.StartAsync, migrated as the owner and connected as the app's role, held to row-level security. Each test sends operations through the Dispatcher as a principal in a tenant of its own; an adapter is tested over a fake of its vendor's wire.",
    Index = "`LeveePostgres.StartAsync` (Levee.Testing)",
    Doc = "docs/testing.md")]
public sealed class LeveePostgres : IAsyncDisposable
{
    private readonly PostgreSqlContainer _container;

    private LeveePostgres(PostgreSqlContainer container, string app, string? drain)
    {
        _container = container;
        App = app;
        Drain = drain;
    }

    /// <summary>The owner's connection string: schema, seeds, and reading past row-level security.</summary>
    public string Owner => _container.GetConnectionString();

    /// <summary>The app's connection string, as the role it runs as.</summary>
    public string App { get; }

    /// <summary>The drains' connection string, as <see cref="LeveePostgresOptions.DrainRole"/>; null without one.</summary>
    public string? Drain { get; }

    public static async Task<LeveePostgres> StartAsync(LeveePostgresOptions? options = null, CancellationToken ct = default)
    {
        options ??= new LeveePostgresOptions();
        var container = new PostgreSqlBuilder(options.Image).WithDatabase(options.Database).Build();
        await container.StartAsync(ct).ConfigureAwait(false);
        try
        {
            var owner = container.GetConnectionString();
            var role = options.Role;
            // The role's password is the test's alone: the container lives as long as the run.
            await ExecuteAsync(owner, $"""
                create role {Quote(role)} login password 'levee' nosuperuser nobypassrls nocreaterole nocreatedb;
                revoke create on schema public from public;
                do $$ begin execute format('revoke temporary on database %I from public', current_database()); end $$;
                {(options.LeveeSchema ? $"create schema if not exists {Quote(options.Schema)};\n{EntityFrameworkCore.LeveeSchema.Create(options.Schema)}" : "")}
                {(options.Jobs && options.JobsSchema ? OxbowSql.Sql : "")}
                """, ct).ConfigureAwait(false);
            if (options.Migrate is { } migrate)
            {
                await migrate(owner, ct).ConfigureAwait(false);
            }
            await ExecuteAsync(owner, options.Sql ?? "", ct).ConfigureAwait(false);
            // Named before Oxbow's grants would fail on a table they can't find.
            if (options.Jobs && !await OxbowInstalledAsync(owner, ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException(TestingChecks.JobsWithoutTables.Format());
            }
            // Oxbow's job table named for processes' keys, whoever made the tables (Levee here, or the app's migrations).
            if (options.Jobs)
            {
                await ExecuteAsync(owner, EntityFrameworkCore.LeveeSchema.DefaultJobTable(options.Schema), ct).ConfigureAwait(false);
            }
            var grants = EntityFrameworkCore.LeveeSchema.Grants(role, options.Schema, options.Jobs ? OxbowSql.Grants(role) : null);
            await ExecuteAsync(owner, $"{grants}\n{options.Grants}", ct).ConfigureAwait(false);
            string? drain = null;
            if (options.DrainRole is { } drainRole)
            {
                await ExecuteAsync(owner, $"""
                    create role {Quote(drainRole)} login password 'levee' nosuperuser nobypassrls nocreaterole nocreatedb;
                    {EntityFrameworkCore.LeveeSchema.DrainGrants(drainRole, options.Schema)}
                    """, ct).ConfigureAwait(false);
                drain = new NpgsqlConnectionStringBuilder(owner) { Username = drainRole, Password = "levee" }.ConnectionString;
            }
            var app = new NpgsqlConnectionStringBuilder(owner) { Username = role, Password = "levee" }.ConnectionString;
            return new LeveePostgres(container, app, drain);
        }
        catch
        {
            await container.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Runs <paramref name="sql"/> as the owner.</summary>
    public Task ExecuteAsync(string sql, CancellationToken ct = default) => ExecuteAsync(Owner, sql, ct);

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return;
        }
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using DbCommand command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> OxbowInstalledAsync(string owner, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using DbCommand command = new NpgsqlCommand("select to_regclass('public.oxbow_job') is not null", connection);
        return (bool)(await command.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private static string Quote(string identifier) =>
        System.Text.RegularExpressions.Regex.IsMatch(identifier, "^[a-z_][a-z0-9_]{0,62}$")
            ? identifier
            : throw new ArgumentException($"\"{identifier}\" isn't a Postgres identifier.", nameof(identifier));
}
