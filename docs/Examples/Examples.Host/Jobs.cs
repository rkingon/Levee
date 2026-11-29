using Examples.Contracts;
using Levee;
using Levee.Oxbow;
using Oxbow;

namespace Examples.Host;

internal static class Processes
{
    // begin-snippet: queues
    // The API: works no queue, so it only enqueues; its jobs run where a process works their queue.
    public static IOxbowBuilder AddApiJobs(this IServiceCollection services) =>
        services.AddLeveeOxbow().AddLeveeJobs();

    // The worker: works every queue the app's jobs name, "default" for one that names none.
    public static IOxbowBuilder AddWorkerJobs(this IServiceCollection services) =>
        services.AddLeveeOxbow(o =>
            {
                o.Queues["default"] = new QueueOptions { MaxWorkers = 10 };
                o.Queues["mail"] = new QueueOptions { MaxWorkers = 2 };
            })
            .AddLeveeJobs();
    // end-snippet

    // begin-snippet: periodic-job
    // Composed where the worker works its queue: Oxbow's elected node enqueues each run under the name it persists, onto
    // "default", which this process works. The run's day is taken as it's enqueued and stored with it, so a retry after
    // midnight still works the same day.
    public static IOxbowBuilder AddNightlyDigests(this IServiceCollection services, TimeProvider time) =>
        services.AddLeveeOxbow(o =>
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
