[assembly: Levee.AccessWord("levee.jobs.read", "See every tenant's queued and finished jobs: what each runs, who enqueued it and how each attempt ended")]
[assembly: Levee.AccessWord("levee.jobs.write", "Retry or cancel a job, each call approved by a person")]

namespace Levee.Admin;

/// <summary>Every tenant's jobs, newest first, a page below <see cref="Before"/>: what each runs and who enqueued it, never its arguments.</summary>
[LeveeModuleOperation("admin")]
[Operation("levee.jobs.list", "levee.jobs.read", Summary = "Every tenant's jobs, newest first: what each runs, who enqueued it, where and how its last attempt ended.",
    Platform = true)]
public sealed record ListJobs(IReadOnlyList<AdminJobState>? States = null, string? Queue = null, string? Scope = null, long? Before = null, int Take = 50)
    : IOperation<AdminJobsPage>;

/// <summary>One job, with every attempt's end.</summary>
[LeveeModuleOperation("admin")]
[Operation("levee.jobs.inspect", "levee.jobs.read", Summary = "One job: what it runs, who enqueued it and how each attempt ended.", Platform = true)]
public sealed record InspectJob(long Job) : IOperation<AdminJobInspected>;

/// <summary>
/// Runs a job that didn't finish again, as whoever enqueued it: only the execution staff saw (<see cref="AttemptedAt"/> as
/// listed, null for a job never started), and never one that ran to its end or whose end Levee decided.
/// </summary>
[LeveeModuleOperation("admin")]
[Operation("levee.jobs.retry", "levee.jobs.write", Summary = "Runs a job that didn't finish once more, as whoever enqueued it.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true)]
public sealed record RetryJob(long Job, DateTimeOffset? AttemptedAt) : IOperation<JobRetryOutcome>;

/// <summary>Cancels a job, committed with the call: only the execution staff saw (<see cref="AttemptedAt"/> as listed, null for a job never started).</summary>
[LeveeModuleOperation("admin")]
[Operation("levee.jobs.cancel", "levee.jobs.write", Summary = "Cancels a job waiting to run, or signals one running.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true)]
public sealed record CancelJob(long Job, DateTimeOffset? AttemptedAt) : IOperation<JobCancelOutcome>;

public sealed record AdminJobsPage(IReadOnlyList<AdminJob> Jobs, long? Next);

public sealed record AdminJobInspected(AdminJob? Job);

/// <summary>
/// A job as staff see it. <see cref="Name"/> is the operation or process it runs (none for a sealed job queued before 0.18.0);
/// <see cref="Target"/> where it was authorized, <see cref="Scope"/> the tenant's key where that's a scope.
/// </summary>
public sealed record AdminJob(long Id, string? Kind, string? Name, string Queue, AdminJobState State, int Attempt, int MaxAttempts, DateTimeOffset CreatedAt,
    DateTimeOffset ScheduledAt, DateTimeOffset? AttemptedAt, DateTimeOffset? FinalizedAt, AdminJobTarget Target, string? Scope, string? EnqueuedBy,
    bool EnqueuedBySystem, bool CancelRequested, AdminJobEnd? Ended, IReadOnlyList<AdminJobError> Errors, AdminJobError? LastError);

/// <summary>How one attempt ended: its exception's type and Levee's own code and trace, never what it said.</summary>
public sealed record AdminJobError(int Attempt, DateTimeOffset? At, AdminJobEnded Ended, string? Exception, string? Code, string? Trace);

public enum AdminJobState
{
    Unknown,
    Available,
    Scheduled,
    Pending,
    Running,
    Retryable,
    Completed,
    Cancelled,
    Discarded,
}

public enum AdminJobTarget
{
    Unrecorded,
    Platform,
    NoOne,
    Scope,
}

/// <summary>The end Levee recorded for a job whose operation declares a discard.</summary>
public enum AdminJobEnd
{
    Unknown,
    Succeeded,
    DiscardPending,
    Discarded,
    DiscardRefused,
}

public enum AdminJobEnded
{
    Threw,
    Rescued,
    TimedOut,
    Cancelled,
}

public enum JobRetryOutcome
{
    NotFound,
    Retried,
    Moved,
    Running,
    Waiting,
    Completed,
    Ended,
    Spent,
    Duplicate,
}

public enum JobCancelOutcome
{
    NotFound,
    Waiting,
    Running,
    Moved,
    Finished,
}
