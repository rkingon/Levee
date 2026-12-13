using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Oxbow;

namespace Levee.Oxbow;

/// <summary>
/// Oxbow's data source, as a Host that works the queue starts: Oxbow listens on it for new jobs, and through a declared
/// transaction pool the LISTEN goes with the backend between transactions, so a job waits for the next poll. Polling only
/// (<c>o.PollOnly</c>), or a process that works nothing, listens for nothing.
/// </summary>
internal sealed class JobsListenAtStart : ILeveeStartCheck
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var options = services.GetRequiredService<IOptions<OxbowOptions>>().Value;
        if (services.GetService<LeveeOxbowRoles>()?.Works != true || options.PollOnly || (options.Queues.Count == 0 && options.PeriodicJobs.Count == 0))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        NpgsqlDataSource jobs;
        try
        {
            jobs = services.GetRequiredKeyedService<NpgsqlDataSource>(LeveeOxbow.JobsDataSource);
        }
        // What it lacks is JobsRoleAtStart's to name.
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        return Task.FromResult<IReadOnlyList<string>>(TransactionPools.Holds(jobs, services, out var login)
            ? [TransactionPoolChecks.JobsListen.Format(login)]
            : []);
    }
}

/// <summary>
/// Each drain's data source, as a Host that works the drain's queue starts: a run holds the drain by a session lock across
/// the transactions it commits on one connection, and through a declared transaction pool each of those may be another
/// backend's, the lock left held on one another client is handed. Observed events, written without the lock, go anywhere.
/// </summary>
internal sealed class DrainHoldAtStart : ILeveeStartCheck
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var worked = services.GetRequiredService<IOptions<OxbowOptions>>().Value.Queues;
        var problems = new List<string>();
        foreach (var drain in services.GetServices<DrainRegistration>().Where(d => worked.ContainsKey(d.Options.Queue ?? DefaultQueue)))
        {
            NpgsqlDataSource source;
            try
            {
                source = services.GetRequiredService<DrainSources>()[drain.Name];
            }
            // What it lacks is the other checks' to name, as they reach it.
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                continue;
            }
            if (TransactionPools.Holds(source, services, out var login))
            {
                problems.Add(TransactionPoolChecks.DrainHold.Format(drain.Name, login));
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }

    // Oxbow's, where a job names none.
    private const string DefaultQueue = "default";
}

internal static class TransactionPoolChecks
{
    private const string Area = "Jobs";

    public static readonly StartupCheck JobsListen = new(Area,
        "Oxbow works the queue on the {0} login's data source, which Postgres:Logins:{0}:PoolMode declares a pooler in transaction mode: "
        + "Oxbow listens on it for new jobs, and the pooler hands the backend, the LISTEN with it, to another client between transactions. "
        + "Fix: reach Postgres itself for the jobs login, the same database: Postgres:Logins:{0}:Host and :Port Postgres's own, not the "
        + "pooler's, with no PoolMode; or, to keep it behind the pooler, poll only: AddLeveeOxbow(<yourJobsDataSource>, o => o.PollOnly = true).");

    public static readonly StartupCheck DrainHold = new(Area,
        "The drain {0}'s data source is the {1} login's, which Postgres:Logins:{1}:PoolMode declares a pooler in transaction mode, and this "
        + "process works the drain's queue: a run holds the drain by a session lock across the transactions it commits, and the pooler "
        + "hands the backend to another client between them, the lock still held on it. Fix: reach Postgres itself for the drain's login, "
        + "the same database: o.DataSource = _ => LeveeDataSource.Create(builder.Configuration, builder.Environment, \"<YourDrainLogin>\"), "
        + "its Host and Port Postgres's own, not the pooler's, with no PoolMode.");
}
