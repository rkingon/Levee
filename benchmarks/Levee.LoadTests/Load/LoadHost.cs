using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.LoadTests;

/// <summary>Where a Host's app login connects: Postgres itself, or a PgBouncer alias in front of it.</summary>
internal sealed record AppRoute(string Name, Endpoint At, string Database, bool Pooled)
{
    public static AppRoute Direct(Arguments args) => new("direct", args.Postgres, LoadDatabase.Name, Pooled: false);

    public static AppRoute PgBouncer(Arguments args, string alias) => new("pgbouncer", args.PgBouncer, alias, Pooled: true);

    /// <summary>The app login's settings on this route: through PgBouncer, declared a transaction pool, as an app behind one declares it.</summary>
    public IConfiguration Settings()
    {
        var settings = LoadDatabase.Settings(At, Database);
        if (Pooled)
        {
            settings["Postgres:Logins:app:PoolMode"] = "Transaction";
        }
        return settings;
    }
}

/// <summary>What a Host is built with, beyond its route.</summary>
internal sealed record HostShape
{
    /// <summary>The app login's client pool: through PgBouncer, enough that PgBouncer's server pool is what's measured.</summary>
    public int? MaxPool { get; init; }

    /// <summary>Oxbow's workers on the default queue; none, and the Host only enqueues.</summary>
    public int Workers { get; init; }

    public TimeSpan? LockTimeout { get; init; }

    public BackendProbe? Probe { get; init; }
}

/// <summary>
/// The Sample composed as a Host composes it, logging nothing (the console would be measured too). The app login goes where
/// its route says; the jobs login (Oxbow's queue) and a pooled Host's signal listener are always direct, as LISTEN and the
/// drains' session locks must be: PgBouncer in transaction mode hands a backend to another client between transactions, and
/// what a session holds goes with it.
/// </summary>
internal static class LoadHost
{
    public static IHost Build(LoadDatabase database, AppRoute route, HostShape shape)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = Environments.Development,
            ApplicationName = database.Environment.ApplicationName,
        });
        builder.Logging.ClearProviders();
        builder.Configuration["Sample:BannedWords"] = "none";
        var environment = builder.Environment;
        var app = route.Settings();
        var direct = LoadDatabase.Settings(database.Args.Postgres, LoadDatabase.Name);
        var services = builder.Services;
        services.AddSingleton(_ => LeveeDataSource.Create(app, environment, "app", o => o.Builder = b => Shape(b, route, shape)));
        services.AddDbContext<SampleDbContext>((sp, o) =>
        {
            o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>());
            if (shape.Probe is { } probe)
            {
                o.AddInterceptors(probe);
            }
        });
        services.AddLeveeOperations(builder.Configuration);
        if (route.Pooled)
        {
            services.AddLeveePostgres<SampleDbContext>(listen: _ => LeveeDataSource.Create(direct, environment, "app"));
        }
        else
        {
            services.AddLeveePostgres<SampleDbContext>();
        }
        services.AddLeveeOxbow(_ => LeveeDataSource.Create(direct, environment, "jobs"), o =>
            {
                if (shape.Workers > 0)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = shape.Workers };
                }
            })
            .AddLeveeJobs();
        services.AddSingleton<IAccessPolicy, LoadAccess>();
        services.AddScoped<IJobPrincipals, LoadRestore>();
        return builder.Build();
    }

    private static void Shape(NpgsqlDataSourceBuilder builder, AppRoute route, HostShape shape)
    {
        var settings = builder.ConnectionStringBuilder;
        if (shape.MaxPool is { } most)
        {
            settings.MaxPoolSize = most;
        }
        if (shape.LockTimeout is { } timeout)
        {
            // A startup option: PgBouncer drops them, so a bounded wait is set only on a direct route.
            settings.Options = $"-c lock_timeout={(long)timeout.TotalMilliseconds}";
        }
    }

    /// <summary>The app login's effective <c>lock_timeout</c>, as the Host's own connections have it.</summary>
    public static async Task<string> LockTimeoutAsync(IHost host, CancellationToken ct)
    {
        await using var connection = await host.Services.GetRequiredService<NpgsqlDataSource>().OpenConnectionAsync(ct);
        return (await LoadDatabase.Scalar(connection, "show lock_timeout", ct))?.ToString() ?? "";
    }
}
