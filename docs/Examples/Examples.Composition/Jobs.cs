using Examples.Contracts;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Oxbow;

namespace Examples.Composition;

internal static class Processes
{
    // begin-snippet: queues
    // The API: works no queue, so it only enqueues, as the app's role; it holds no jobs role at all.
    public static IOxbowBuilder AddApiJobs(this IServiceCollection services) =>
        services.AddLeveeOxbow(jobs: null).AddLeveeJobs();

    // The worker: works every queue the app's jobs name, "default" for one that names none, as the jobs role.
    public static IOxbowBuilder AddWorkerJobs(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment) =>
        services.AddLeveeOxbow(_ => LeveeDataSource.Create(configuration, environment, "jobs"), o =>
            {
                o.Queues["default"] = new QueueOptions { MaxWorkers = 10 };
                o.Queues["mail"] = new QueueOptions { MaxWorkers = 2 };
                o.WorkForecasts();
            })
            .AddLeveeJobs();
    // end-snippet

    // begin-snippet: backfill-queues
    // A household's own recompute and the backfill's, each on a queue of its own, so a backlog of a million never holds up
    // the household whose inputs just changed. The backfill's pace is its queue's: two at a time on each node, and no more
    // than two a second across them all, whatever the walk queued.
    public static void WorkForecasts(this OxbowOptions o)
    {
        o.Queues["forecasts"] = new QueueOptions { MaxWorkers = 4 };
        o.Queues["backfill"] = new QueueOptions { MaxWorkers = 2, RateLimit = new RateLimit(120, TimeSpan.FromMinutes(1)) };
    }
    // end-snippet

    // begin-snippet: periodic-job
    // Composed where the worker works its queue, as the jobs role: Oxbow's elected node enqueues each run under the name it persists, onto
    // "default", which this process works. The run's day is taken as it's enqueued and stored with it, so a retry after
    // midnight still works the same day.
    public static IOxbowBuilder AddNightlyDigests(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment,
        TimeProvider time) =>
        services.AddLeveeOxbow(_ => LeveeDataSource.Create(configuration, environment, "jobs"), o =>
            {
                o.Queues["default"] = new QueueOptions { MaxWorkers = 10 };
                o.AddPeriodicJob("nightly-digests", PeriodicSchedule.Cron("0 2 * * *"),
                    () => new NightlyDigests(DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime)));
            })
            .AddLeveeJobs()
            .AddWorker<NightlyDigests, NightlyDigestsWorker>();
    // end-snippet
}

// begin-snippet: periodic-worker
[JobKind("nightly_digests")]
internal sealed record NightlyDigests(DateOnly Day) : IJobArgs;

internal sealed class NightlyDigestsWorker(Dispatcher dispatcher) : IWorker<NightlyDigests>
{
    private static readonly SystemPrincipal Nightly = new("nightly-digests");

    public async Task WorkAsync(Job<NightlyDigests> job, CancellationToken ct)
    {
        var started = await dispatcher.SendAsync(new StartNightlyDigests(job.Args.Day), Nightly, ct);
        if (!started.IsSuccess)
        {
            throw new InvalidOperationException(started.Error.Message); // Oxbow retries the run
        }
    }
}
// end-snippet
