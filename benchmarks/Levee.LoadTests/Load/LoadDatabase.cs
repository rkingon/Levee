using System.Globalization;
using System.Text;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.LoadTests;

/// <summary>
/// The runner's own database and roles on compose's Postgres, made again each run: Levee's schema, the Sample's tables held
/// as its migration holds them, Oxbow's queue, and the grants, as <c>dotnet levee db</c> prints them. One run at a time:
/// a lock on the server held for the whole run, and a database not marked as the runner's is never dropped.
/// </summary>
internal sealed class LoadDatabase : IAsyncDisposable
{
    public const string Name = "levee_load";

    public const string AppRole = "levee_load_app";

    public const string JobsRole = "levee_load_jobs";

    public const string IdentityRole = "levee_load_identity";

    private const string Marker = "Levee's load tests: dropped and made again by every run.";

    // "leveload": one key on the server, so a second run waits for nothing and drops nothing.
    private const long RunLock = 0x6c6576656c6f6164;

    private readonly NpgsqlDataSource _maintenance;
    private readonly NpgsqlConnection _held;

    private LoadDatabase(Arguments args, IHostEnvironment environment, NpgsqlDataSource maintenance, NpgsqlConnection held, NpgsqlDataSource owner)
    {
        Args = args;
        Environment = environment;
        _maintenance = maintenance;
        _held = held;
        Owner = owner;
    }

    public Arguments Args { get; }

    public IHostEnvironment Environment { get; }

    /// <summary>The compose superuser on <see cref="Name"/>: setup, seeding and what the runner watches. Bypasses row-level security.</summary>
    public NpgsqlDataSource Owner { get; }

    public static async Task<LoadDatabase> MakeAsync(Arguments args, IHostEnvironment environment, bool identity, CancellationToken ct)
    {
        var maintenance = LeveeDataSource.Create(Settings(args.Postgres, "postgres"), environment, "owner");
        var held = await maintenance.OpenConnectionAsync(ct);
        try
        {
            if (!(bool)(await Scalar(held, $"select pg_try_advisory_lock({RunLock})", ct))!)
            {
                throw new InvalidOperationException($"Another load run holds {args.Postgres}: one run at a time, since each drops and makes {Name} again.");
            }
            var marked = await Scalar(held, $"select coalesce(shobj_description(oid, 'pg_database'), '') from pg_database where datname = '{Name}'", ct);
            if (marked is string comment && comment != Marker)
            {
                throw new InvalidOperationException($"{args.Postgres} has a database {Name} the load tests didn't make; it's left as it is. Run against compose's Postgres "
                    + "(benchmarks/Levee.LoadTests/compose.yaml).");
            }
            await Execute(held, $"drop database if exists {Name} with (force)", ct);
            await Execute(held, $"create database {Name}", ct);
            await Execute(held, $"comment on database {Name} is '{Marker.Replace("'", "''", StringComparison.Ordinal)}'", ct);
        }
        catch
        {
            await held.DisposeAsync();
            await maintenance.DisposeAsync();
            throw;
        }
        var owner = LeveeDataSource.Create(Settings(args.Postgres, Name), environment, "owner");
        var database = new LoadDatabase(args, environment, maintenance, held, owner);
        await database.InstallAsync(identity, ct);
        return database;
    }

    private async Task InstallAsync(bool identity, CancellationToken ct)
    {
        await using var connection = await Owner.OpenConnectionAsync(ct);
        // Roles are the server's, made once and held to what Levee's grants accept each run; their passwords are the ones
        // pgbouncer/userlist.txt names.
        var roles = new StringBuilder(LeveeSchema.Roles(AppRole, JobsRole, IdentityRole));
        foreach (var role in new[] { AppRole, JobsRole, IdentityRole })
        {
            roles.AppendLine(CultureInfo.InvariantCulture, $"alter role {role} password '{role}';");
        }
        await Execute(connection, roles.ToString(), ct);
        await using (var sample = new SampleDbContext(new DbContextOptionsBuilder<SampleDbContext>().UseNpgsql().Options))
        {
            await Execute(connection, new StringBuilder()
                .AppendLine("revoke create on schema public from public;")
                .AppendLine("do $$ begin execute format('revoke temporary on database %I from public', current_database()); end $$;")
                .AppendLine(LeveeSchema.Sql)
                .AppendLine(SampleDbContext.Sql)
                .AppendLine(LeveeSchema.HoldAggregates(sample.Model))
                .AppendLine(LeveeJobsSchema.Create())
                // What an app adds beside its scope's policy: without it every read under the policy scans the table, and what's
                // measured is its size.
                .AppendLine("create index notes_tenant on notes (tenant);")
                .ToString(), ct);
        }
        // The modules of Levee's own it composes (sign-in's), installed before the grants that give the app's role their functions;
        // Levee's grants reset the app's role, so Oxbow's follow in the same transaction.
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            await Execute(connection, LeveeSchema.Modules(Levee.Generated.LeveeComposition.Modules) + "\n" + LeveeSchema.Grants(AppRole) + "\n"
                + LeveeJobsSchema.Grants(AppRole, JobsRole), ct, transaction);
            await transaction.CommitAsync(ct);
        }
        if (identity)
        {
            await LeveeIdentitySetup.MigrateAsync(Owner, ct);
            await Execute(connection, LeveeIdentitySetup.Grants(IdentityRole), ct);
        }
    }

    /// <summary>
    /// What a data source is built from: <paramref name="at"/>'s server and <paramref name="database"/> (an alias, through
    /// PgBouncer), the runner's roles under the logins a Host names, no TLS (Development, as the microbenchmarks).
    /// </summary>
    public static IConfiguration Settings(Endpoint at, string database) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Postgres:Host"] = at.Host,
        ["Postgres:Port"] = at.Port.ToString(CultureInfo.InvariantCulture),
        ["Postgres:Database"] = database,
        ["Postgres:SslMode"] = "Disable",
        ["Postgres:Logins:owner:Username"] = "postgres",
        ["Postgres:Logins:owner:Password"] = "postgres",
        ["Postgres:Logins:app:Username"] = AppRole,
        ["Postgres:Logins:app:Password"] = AppRole,
        ["Postgres:Logins:jobs:Username"] = JobsRole,
        ["Postgres:Logins:jobs:Password"] = JobsRole,
        ["Postgres:Logins:identity:Username"] = IdentityRole,
        ["Postgres:Logins:identity:Password"] = IdentityRole,
    }).Build();

    public Task ExecuteAsync(string sql, CancellationToken ct) => WithOwner(c => Execute(c, sql, ct), ct);

    public Task<object?> ScalarAsync(string sql, CancellationToken ct) => WithOwner(c => Scalar(c, sql, ct), ct);

    private async Task<T> WithOwner<T>(Func<NpgsqlConnection, Task<T>> work, CancellationToken ct)
    {
        await using var connection = await Owner.OpenConnectionAsync(ct);
        return await work(connection);
    }

    private async Task WithOwner(Func<NpgsqlConnection, Task> work, CancellationToken ct)
    {
        await using var connection = await Owner.OpenConnectionAsync(ct);
        await work(connection);
    }

    public static async Task Execute(NpgsqlConnection connection, string sql, CancellationToken ct, NpgsqlTransaction? transaction = null)
    {
        // A seed of a million rows outlasts Npgsql's 30 seconds.
        await using var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(ct);
    }

    public static async Task<object?> Scalar(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        var value = await command.ExecuteScalarAsync(ct);
        return value is DBNull ? null : value;
    }

    /// <summary>The machine, the runtime and the servers, for a report's header: a number is read with what it ran on.</summary>
    public async Task<IReadOnlyList<string>> DescribeAsync(CancellationToken ct)
    {
        var lines = new List<string>
        {
            $"- Run: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC, `{Args.Line}`",
            $"- Machine: {System.Environment.ProcessorCount} cores, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, "
                + System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            $"- Postgres: {await ScalarAsync("select version()", ct)}",
        };
        if (Args.Route != Route.Direct && await PgBouncerVersionAsync(ct) is { } version)
        {
            lines.Add($"- PgBouncer: {version}");
        }
        return lines;
    }

    /// <summary>Best effort, from PgBouncer's console: a run whose PgBouncer has no console user still reports.</summary>
    private async Task<string?> PgBouncerVersionAsync(CancellationToken ct)
    {
        try
        {
            var console = new NpgsqlConnectionStringBuilder
            {
                Host = Args.PgBouncer.Host,
                Port = Args.PgBouncer.Port,
                Database = "pgbouncer",
                Username = "levee_load_admin",
                Password = "levee_load_admin",
                SslMode = SslMode.Disable,
                Pooling = false,
            };
            var builder = new NpgsqlDataSourceBuilder(console.ConnectionString);
            // The console speaks only the simple protocol, so nothing is queried: it reports its version on connecting.
            builder.ConfigureTypeLoading(t => t.EnableTypeLoading(false));
            await using var source = builder.Build();
            await using var connection = await source.OpenConnectionAsync(ct);
            return connection.PostgresParameters.GetValueOrDefault("server_version");
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Owner.DisposeAsync();
        // Closing the connection releases the run's lock.
        await _held.DisposeAsync();
        await _maintenance.DisposeAsync();
    }
}
