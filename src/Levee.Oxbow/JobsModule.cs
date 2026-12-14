using Microsoft.Extensions.DependencyInjection;

namespace Levee.Oxbow;

/// <summary>
/// A Levee module with work of its own on the queue: its workers, ordinary queued jobs and periodic ones, registered at
/// Oxbow's builder as Levee's own are, in every process that adds Levee's jobs, once for each call of <c>AddLeveeJobs</c> as
/// Levee's own are. A periodic job is the module's to add
/// where the process works a queue (<c>oxbow.Services.PostConfigure&lt;OxbowOptions&gt;</c>, <c>o.Queues.Count &gt; 0</c>), as
/// Levee's own sweeps are: one that only enqueues schedules nothing.
/// </summary>
internal interface IJobsModule
{
    void Jobs(IOxbowBuilder oxbow);
}
