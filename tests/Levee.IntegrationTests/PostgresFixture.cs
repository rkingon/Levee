using System.Text;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Postgres as production has it: the owner runs the schema, the app connects as a role that owns nothing, can create
/// nothing in the app's schema and doesn't bypass row-level security. A database of its own on the run's shared server,
/// which already holds the roles; a class that changes what the server holds (its roles, its settings, its backends), or
/// reads past the transactions every database of it shares (a feed, a drain), takes <see cref="OwnPostgresFixture"/> instead.
/// </summary>
public class PostgresFixture : IAsyncLifetime
{
    /// <summary>What a test's sealed jobs hash a unique job's key with: every Host of the run shares it, as every node does.</summary>
    public static readonly byte[] UniqueKeySecret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    private static readonly string Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine";

    private readonly bool _own;

    private PostgresServer? _server;

    private string _database = "postgres";

    public PostgresFixture()
        : this(own: false)
    {
    }

    protected PostgresFixture(bool own) => _own = own;

    public string Owner => new NpgsqlConnectionStringBuilder(_server!.Owner) { Database = _database }.ConnectionString;

    /// <summary>The CA the server's certificate is signed by.</summary>
    public string RootCertificate => _server!.Tls.RootCertificate;

    public string App { get; private set; } = "";

    /// <summary>The product-event drains' own role: the audit, every scope's, and its cursors, and nothing else.</summary>
    public string Drain { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        if (_own)
        {
            _server = await PostgresServer.StartAsync(Image);
        }
        else
        {
            _server = await PostgresServer.SharedAsync(Image);
            _database = $"fixture_{Interlocked.Increment(ref _databases)}";
            await _server.SetUpAsync(() => ExecuteOnAsync(_server.Owner, $"create database {_database}"));
        }
        var sql = new StringBuilder()
            .AppendLine("revoke create on schema public from public;")
            // Not even a temporary table: what Oxbow's setup revokes too.
            .AppendLine("do $$ begin execute format('revoke temporary on database %I from public', current_database()); end $$;")
            .AppendLine(LeveeSchema.Sql)
            .AppendLine(SampleDbContext.Sql)
            .AppendLine(SampleHeld);
        sql.AppendLine(OxbowSql.Sql);
        sql.AppendLine(LeveeSchema.ProcessJobTable());
        sql.AppendLine(Modules);
        sql.AppendLine(Grants);
        sql.AppendLine(LeveeSchema.DrainGrants("drain"));
        // The roles' grants reset what a role holds on every database of the server: a fixture's setup, and DatabaseAsync's, one
        // at a time. A test running the grants again on its own database resets nothing the shared roles hold elsewhere: they're
        // never granted what the reset takes back on a database they don't own.
        await _server.SetUpAsync(() => ExecuteAsync(sql.ToString()));
        App = new NpgsqlConnectionStringBuilder(Owner) { Username = "app", Password = "app" }.ConnectionString;
        Jobs = new NpgsqlConnectionStringBuilder(Owner) { Username = "jobs", Password = "jobs" }.ConnectionString;
        Drain = new NpgsqlConnectionStringBuilder(Owner) { Username = "drain", Password = "drain" }.ConnectionString;
    }

    private static int _databases;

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

    /// <summary>The modules of Levee's own the suite composes (its invitations, its API access), installed as the Tool installs them, before the grants.</summary>
    public static string Modules { get; } = LeveeSchema.Modules(Levee.Generated.LeveeComposition.Modules);

    /// <summary>
    /// The suite's modules installed and their functions granted to the app's role, nothing else granted again: where a test
    /// proves what core's upgrade alone grants, with the modules the suite composes in place.
    /// </summary>
    public static string ModulesAlone { get; } = Modules + "\n" + string.Concat(Levee.Generated.LeveeComposition.Modules.OfType<ISchemaModule>()
        .SelectMany(m => m.Schema.Functions("public")).Where(f => f.Role == ModuleRole.Runtime).Select(f => $"grant execute on function {f.Signature} to app;\n"));

    /// <summary>
    /// What the owner's deploy brings an installation up to from 0.17.0, before the grants: Levee's own schema, then the modules
    /// of Levee's own the suite composes, as its Tool installs them.
    /// </summary>
    public static string Upgraded() => $"{SchemaUpgrade}\n{Modules}";

    /// <summary>What a deploy's migrations bring an installation up to: Levee's own schema, then <see cref="OxbowUpgrade"/>.</summary>
    public static string SchemaUpgrade => LeveeSchema.Upgrade() + "\n" + OxbowUpgrade;

    /// <summary>
    /// Oxbow's version 4 where Oxbow's tables are there at 3, as a release before 0.27.0 left them: what the Tool's
    /// <c>LeveeJobsSchema.Create</c> applies before the modules and the grants.
    /// </summary>
    public static string OxbowUpgrade => $"""
        do $oxbow_upgrade$
        declare installed int := 0;
        begin
          if to_regclass('public.oxbow_migration') is not null then
            execute 'select coalesce(max(version), 0) from public.oxbow_migration' into installed;
          end if;
          if installed = 3 then
            execute $oxbow${string.Join("\n", global::Oxbow.OxbowSchema.GetMigrations(3, 4).Select(m => m.Sql))}$oxbow$;
          end if;
        end $oxbow_upgrade$;
        """;

    /// <summary>What `dotnet levee db grants app --jobs-role jobs` prints: the shipped grants, held as the real roles.</summary>
    public static string Grants { get; } = LeveeSchema.Grants("app", "public", OxbowSql.Grants("app", "jobs"));

    public async ValueTask DisposeAsync()
    {
        // The shared server stays up for the run's other classes, its databases with it.
        if (_own && _server is not null)
        {
            await _server.DisposeAsync();
        }
        GC.SuppressFinalize(this);
    }

    /// <summary>A database of its own beside the fixture's, set up as the fixture's is: the app's connection string to it.</summary>
    public async Task<string> DatabaseAsync(string name)
    {
        await _server!.SetUpAsync(() => DatabaseSetUpAsync(name));
        return new NpgsqlConnectionStringBuilder(App) { Database = name }.ConnectionString;
    }

    private async Task DatabaseSetUpAsync(string name)
    {
        await ExecuteAsync($"create database {name}");
        await using (var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Owner) { Database = name }.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"{LeveeSchema.Sql}\n{SampleDbContext.Sql}\n{SampleHeld}\n{Modules}\n{LeveeSchema.Grants("app")}", connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>As the owner of <paramref name="owner"/>'s database: no aggregate held after.</summary>
    internal static async Task ExecuteOnAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
        await command.ExecuteNonQueryAsync();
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

    /// <summary>
    /// Returns once the server's clock has at least a minute left in a quota window <paramref name="window"/> long, far longer
    /// than a test's calls take: windows are cut from the epoch, so calls straddling one's end are counted in two.
    /// </summary>
    public async Task InOneQuotaWindowAsync(TimeSpan window)
    {
        TimeSpan left;
        while ((left = window - TimeSpan.FromMilliseconds(await CountAsync("select floor(extract(epoch from clock_timestamp()) * 1000)::int8 % $1",
            (long)window.TotalMilliseconds))) < TimeSpan.FromMinutes(1))
        {
            await Task.Delay(left + TimeSpan.FromMilliseconds(100));
        }
    }
}

/// <summary>A server of the class's own: for a class that changes its roles, settings or backends, or waits out its transactions.</summary>
public sealed class OwnPostgresFixture() : PostgresFixture(own: true);

/// <summary>
/// A Postgres container serving verified TLS, its roles made as it starts: the run's shared one, by image, or a class's own.
/// The shared one stays up for the run, and takes one setup at a time, since roles and their grants are the server's.
/// </summary>
internal sealed class PostgresServer : IAsyncDisposable
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<PostgresServer>>> Shared = new(StringComparer.Ordinal);

    private readonly Testcontainers.PostgreSql.PostgreSqlContainer _container;

    private readonly SemaphoreSlim _setUp = new(1, 1);

    private readonly ServerSlot? _slot;

    private PostgresServer(Testcontainers.PostgreSql.PostgreSqlContainer container, PostgresTls tls, ServerSlot? slot)
    {
        _container = container;
        Tls = tls;
        _slot = slot;
    }

    public PostgresTls Tls { get; }

    /// <summary>The owner's connection string to the server's own database.</summary>
    public string Owner => Tls.Verified(_container.GetConnectionString());

    /// <summary>
    /// The run's one server of <paramref name="image"/>'s. It takes no slot: held for the whole run, it would keep one from a
    /// class's own server another run waits for, and runs that each hold one could leave none.
    /// </summary>
    public static Task<PostgresServer> SharedAsync(string image) =>
        Shared.GetOrAdd(image, i => new Lazy<Task<PostgresServer>>(async () =>
        {
            var server = await StartAsync(i, slot: null);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => server.Tls.Dispose();
            return server;
        })).Value;

    /// <summary>A class's own server, started once a slot is free, released with it.</summary>
    public static async Task<PostgresServer> StartAsync(string image) => await StartAsync(image, await ServerSlot.TakeAsync());

    private static async Task<PostgresServer> StartAsync(string image, ServerSlot? slot)
    {
        PostgresTls? tls = null;
        Testcontainers.PostgreSql.PostgreSqlContainer? container = null;
        try
        {
            // Verified TLS, as production connects: a Host here starts outside Development, where Levee refuses anything less.
            tls = PostgresTls.Make();
            container = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(image))
                // A prepared transaction holds back a drain as a running one does: the events tests prepare one. Each class's
                // database keeps its own pools on the shared server.
                .WithCommand("-c", "max_prepared_transactions=10", "-c", "max_connections=1000").Build();
            await container.StartAsync();
            var server = new PostgresServer(container, tls, slot);
            await PostgresFixture.ExecuteOnAsync(server.Owner, """
                create role app login password 'app' nosuperuser nobypassrls nocreaterole nocreatedb;
                create role jobs login password 'jobs' nosuperuser nobypassrls nocreaterole nocreatedb;
                create role drain login password 'drain' nosuperuser nobypassrls nocreaterole nocreatedb;
                """);
            return server;
        }
        catch
        {
            if (container is not null)
            {
                await container.DisposeAsync();
            }
            tls?.Dispose();
            slot?.Dispose();
            throw;
        }
    }

    public async Task SetUpAsync(Func<Task> setUp)
    {
        await _setUp.WaitAsync();
        try
        {
            await setUp();
        }
        finally
        {
            _setUp.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _container.DisposeAsync();
        }
        finally
        {
            Tls.Dispose();
            _setUp.Dispose();
            _slot?.Dispose();
        }
    }
}

/// <summary>
/// One of the machine's few class-own Postgres servers that test runs may hold at once, whichever run (worktree) it is: a file
/// locked while the server is up, so several runs side by side queue for Docker instead of starving it, and released by the
/// process dying too. A wait past its limit goes ahead without one: a slow start beats a run that never ends.
/// </summary>
internal sealed class ServerSlot(FileStream held) : IDisposable
{
    private static readonly int Slots = Math.Max(8, Environment.ProcessorCount * 2);

    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(10);

    private static readonly string Directory = System.IO.Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "levee-test-servers")).FullName;

    public static async Task<ServerSlot?> TakeAsync()
    {
        var until = DateTime.UtcNow + Longest;
        while (DateTime.UtcNow < until)
        {
            for (var i = 0; i < Slots; i++)
            {
                try
                {
                    return new ServerSlot(new FileStream(Path.Combine(Directory, $"{i}.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
                }
                catch (IOException)
                {
                }
            }
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
        return null;
    }

    public void Dispose() => held.Dispose();
}
