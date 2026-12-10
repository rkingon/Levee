using System.Text;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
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
    /// <summary>What a test's sealed jobs hash a unique job's key with: every Host of the run shares it, as every node does.</summary>
    public static readonly byte[] UniqueKeySecret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    // Verified TLS, as production connects: a Host here starts outside Development, where Levee refuses anything less.
    private readonly PostgresTls _tls = PostgresTls.Make();

    private readonly PostgreSqlContainer _postgres;

    public PostgresFixture() =>
        _postgres = _tls.Serve(new PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine"))
            // A prepared transaction holds back a drain as a running one does: the events tests prepare one.
            .WithCommand("-c", "max_prepared_transactions=10").Build();

    public string Owner => _tls.Verified(_postgres.GetConnectionString());

    /// <summary>The CA the container's certificate is signed by.</summary>
    public string RootCertificate => _tls.RootCertificate;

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
            .AppendLine(SampleDbContext.Sql)
            .AppendLine(SampleHeld);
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

    /// <summary>The sample's aggregates held by Levee's triggers, as its migration's <c>HoldAggregates</c> would.</summary>
    public static string SampleHeld { get; } = Held<SampleDbContext>();

    /// <summary><see cref="LeveeSchema.HoldAggregates"/> for <typeparamref name="TContext"/>'s model, as a migration's <c>HoldAggregates</c> makes it.</summary>
    public static string Held<TContext>()
        where TContext : DbContext
    {
        using var db = (TContext)Activator.CreateInstance(typeof(TContext), new DbContextOptionsBuilder<TContext>().UseNpgsql().Options)!;
        return LeveeSchema.HoldAggregates(db.Model);
    }

    /// <summary>As the owner, after a test's tables: <typeparamref name="TContext"/>'s aggregates held.</summary>
    public Task HoldAsync<TContext>()
        where TContext : DbContext => ExecuteAsync(Held<TContext>());

    /// <summary>The jobs role's: what Oxbow works the queue as, reaching none of the app's tables.</summary>
    public string Jobs { get; private set; } = "";

    /// <summary>Oxbow's data source, as the jobs role: what every <c>AddLeveeOxbow</c> here is given.</summary>
    public Func<IServiceProvider, NpgsqlDataSource> JobsSource => _ => NpgsqlDataSource.Create(Jobs);

    /// <summary>What `dotnet levee db grants app --jobs-role jobs` prints: the shipped grants, held as the real roles.</summary>
    public static string Grants { get; } = LeveeSchema.Grants("app", "public", OxbowSql.Grants("app", "jobs"));

    public async ValueTask DisposeAsync()
    {
        await _postgres.DisposeAsync();
        _tls.Dispose();
    }

    /// <summary>A database of its own beside the fixture's, set up as the fixture's is: the app's connection string to it.</summary>
    public async Task<string> DatabaseAsync(string name)
    {
        await ExecuteAsync($"create database {name}");
        await using (var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Owner) { Database = name }.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"{LeveeSchema.Sql}\n{SampleDbContext.Sql}\n{SampleHeld}\n{LeveeSchema.Grants("app")}", connection);
            await command.ExecuteNonQueryAsync();
        }
        return new NpgsqlConnectionStringBuilder(App) { Database = name }.ConnectionString;
    }

    /// <summary>
    /// As the owner; then, after what makes tables, as each test's migration would, every aggregate a context of the tests maps held where its tables
    /// are there now (a table not there yet is left, and held once a later statement makes it).
    /// </summary>
    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        // A test's bulk setup (thousands of rows) shares the machine with every other class's container.
        await using (var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 })
        {
            await command.ExecuteNonQueryAsync();
        }
        // Only for the tables it made: a trigger made takes its table's lock, which a test's write in flight holds.
        var made = System.Text.RegularExpressions.Regex.Matches(sql, @"create table (?:if not exists )?([\w.""]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(m => Bare(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
        var holds = EveryHold.Value.Where(h => made.Contains(Bare(h.Relation)) || (h.Trigger is not (LeveeSchema.RootTrigger or LeveeSchema.GrantRetireTrigger) && made.Contains(Bare(h.Arguments[0])))).ToList();
        if (holds.Count > 0)
        {
            await using var hold = new NpgsqlCommand(string.Join("\n", holds.Select(h => h.Sql("public"))), connection);
            await hold.ExecuteNonQueryAsync();
        }
    }

    private static IReadOnlyList<AggregateHold> HoldsOf<TContext>()
        where TContext : DbContext
    {
        using var db = (TContext)Activator.CreateInstance(typeof(TContext), new DbContextOptionsBuilder<TContext>().UseNpgsql().Options)!;
        return [.. LeveeSchema.Holds(db.Model)];
    }

    private static string Bare(string relation) => relation.Replace("\"", "", StringComparison.Ordinal);

    /// <summary>Every context of the tests' aggregates, each as its model maps them; a model Levee refuses (a start check's test) holds nothing.</summary>
    private static readonly Lazy<IReadOnlyList<AggregateHold>> EveryHold = new(() => typeof(PostgresFixture).Assembly.GetTypes()
        .Append(typeof(SampleDbContext))
        .Where(t => typeof(DbContext).IsAssignableFrom(t) && !t.IsAbstract && t.GetConstructor([typeof(DbContextOptions<>).MakeGenericType(t)]) is not null)
        .OrderBy(t => t.FullName, StringComparer.Ordinal)
        .SelectMany(t =>
        {
            try
            {
                return (IReadOnlyList<AggregateHold>)typeof(PostgresFixture).GetMethod(nameof(HoldsOf), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .MakeGenericMethod(t).Invoke(null, null)!;
            }
            catch (System.Reflection.TargetInvocationException)
            {
                return [];
            }
        })
        .ToList());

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
