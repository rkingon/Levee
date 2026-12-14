using Levee.Oxbow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Oxbow;

namespace Levee.Events;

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
