using System.Text;
using Levee.EntityFrameworkCore;
using Npgsql;
using Sample.Adapters;
using Testcontainers.PostgreSql;

namespace Levee.IntegrationTests;

/// <summary>
/// Postgres as production has it: the owner runs the schema, the app connects as a role that owns nothing, can create
/// nothing in the app's schema and doesn't bypass row-level security.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")
            // A prepared transaction holds back a drain as a running one does: the events tests prepare one.
            .WithCommand("-c", "max_prepared_transactions=10").Build();

    public string Owner => _postgres.GetConnectionString();

    public string App { get; private set; } = "";

    /// <summary>The product-event drains' own role: the audit, every scope's, and its cursors, and nothing else.</summary>
    public string Drain { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        var sql = new StringBuilder()
            .AppendLine("create role app login password 'app' nosuperuser nobypassrls nocreaterole nocreatedb;")
            .AppendLine("create role jobs login password 'jobs' nosuperuser nobypassrls nocreaterole nocreatedb;")
            .AppendLine("revoke create on schema public from public;")
            // Not even a temporary table: what Oxbow's setup revokes too.
            .AppendLine("do $$ begin execute format('revoke temporary on database %I from public', current_database()); end $$;")
            .AppendLine(LeveeSchema.Sql)
            .AppendLine(SampleDbContext.Sql);
        sql.AppendLine(OxbowSql.Sql);
        sql.AppendLine(LeveeSchema.ProcessJobTable());
        sql.AppendLine(Grants);
        sql.AppendLine("create role drain login password 'drain' nosuperuser nobypassrls nocreaterole nocreatedb;");
        sql.AppendLine(LeveeSchema.DrainGrants("drain"));
        await ExecuteAsync(sql.ToString());
        App = new NpgsqlConnectionStringBuilder(Owner) { Username = "app", Password = "app" }.ConnectionString;
        Jobs = new NpgsqlConnectionStringBuilder(Owner) { Username = "jobs", Password = "jobs" }.ConnectionString;
        Drain = new NpgsqlConnectionStringBuilder(Owner) { Username = "drain", Password = "drain" }.ConnectionString;
    }

    /// <summary>The jobs role's: what Oxbow works the queue as, reaching none of the app's tables.</summary>
    public string Jobs { get; private set; } = "";

    /// <summary>Oxbow's data source, as the jobs role: what every <c>AddLeveeOxbow</c> here is given.</summary>
    public Func<IServiceProvider, NpgsqlDataSource> JobsSource => _ => NpgsqlDataSource.Create(Jobs);

    /// <summary>What `dotnet levee db grants app --jobs-role jobs` prints: the shipped grants, held as the real roles.</summary>
    public static string Grants { get; } = LeveeSchema.Grants("app", "public", OxbowSql.Grants("app", "jobs"));

    public async ValueTask DisposeAsync() => await _postgres.DisposeAsync();

    /// <summary>A database of its own beside the fixture's, set up as the fixture's is: the app's connection string to it.</summary>
    public async Task<string> DatabaseAsync(string name)
    {
        await ExecuteAsync($"create database {name}");
        await using (var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Owner) { Database = name }.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"{LeveeSchema.Sql}\n{SampleDbContext.Sql}\n{LeveeSchema.Grants("app")}", connection);
            await command.ExecuteNonQueryAsync();
        }
        return new NpgsqlConnectionStringBuilder(App) { Database = name }.ConnectionString;
    }

    /// <summary>A database of its own set up as the fixture's is, jobs and all: the app's and the jobs role's connection strings to it.</summary>
    public async Task<(string App, string Jobs)> DatabaseWithJobsAsync(string name)
    {
        await ExecuteAsync($"create database {name}");
        await using (var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Owner) { Database = name }.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                $"{LeveeSchema.Sql}\n{SampleDbContext.Sql}\n{OxbowSql.Sql}\n{LeveeSchema.ProcessJobTable()}\n{Grants}", connection);
            await command.ExecuteNonQueryAsync();
        }
        return (new NpgsqlConnectionStringBuilder(App) { Database = name }.ConnectionString, new NpgsqlConnectionStringBuilder(Jobs) { Database = name }.ConnectionString);
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>As the owner: one text value, for a failure's message.</summary>
    public async Task<string> TextAsync(string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var p in parameters)
        {
            command.Parameters.AddWithValue(p);
        }
        return (await command.ExecuteScalarAsync())?.ToString() ?? "";
    }

    /// <summary>As the owner, past row-level security.</summary>
    public async Task<long> CountAsync(string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var p in parameters)
        {
            command.Parameters.AddWithValue(p);
        }
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
