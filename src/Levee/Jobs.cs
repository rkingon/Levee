namespace Levee;

/// <summary>
/// Runs an operation later, as a job. Only from inside an operation: the enqueue is authorized as the current caller, the
/// job is inserted in the current transaction (it commits or rolls back with it), and it runs through the pipeline as a
/// <see cref="JobPrincipal"/> for that caller. Jobs run at least once, so an operation whose repeat isn't safe
/// (<see cref="Idempotency.None"/>) is refused, and so is one carrying a <see cref="SecretAttribute"/> input, at any depth,
/// unless jobs seal their inputs (<c>AddLeveeJobs(sealSecrets: true)</c>).
/// </summary>
[Brief("Work after a commit (an email, a vendor call, an integration event)",
    Shape = "A job: IJobs.EnqueueAsync an operation from the handler, in its transaction, so it's queued only if the operation commits, run at least once. Never a table or loop of the app's.",
    Index = "`IJobs.EnqueueAsync(operation, ...)` from the handler",
    Doc = "docs/jobs.md#Committed together")]
[Brief("A rule across rows concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer",
    Shape = "One job per item, enqueued by the run's operation, its result checked (var enqueued = await jobs.EnqueueAsync(new IssueBill(tenant, id), new JobOptions(Unique: true), ct); if (!enqueued.IsSuccess) return enqueued.Error;), each a transaction on one aggregate, held to its version, which Oxbow spreads across workers and retries alone. Unique skips only a job equal to one still to run, so the job's handler checks what's persisted (the bill already issued) first. Not a worker claiming a batch with `for update skip locked`.",
    Index = "one job per item through `IJobs.EnqueueAsync(..., new JobOptions(Unique: true))`, its handler checking what's persisted, not a row lock",
    Doc = "docs/aggregates.md#A rule across rows, without a row lock")]
[Brief("A job a later write makes pointless (a newer request, an undo, a stop)",
    Shape = "await jobs.CancelAsync(<yourAggregate>.Job, ct) in that write's handler, the id its enqueue answered kept by the aggregate: committed with it, held to its scope.",
    Index = "`IJobs.CancelAsync(jobId, ct)` from the write",
    Doc = "docs/jobs.md#A job cancelled by a write")]
public interface IJobs
{
    /// <returns>The caller's refusal, if the access policy wouldn't let them run it now.</returns>
    Task<Result<Enqueued>> EnqueueAsync(IOperation operation, JobOptions? options, CancellationToken ct);

    /// <summary>
    /// Starts the <see cref="IProcess{TInput}"/> for <paramref name="input"/>, inserted in the current transaction like a
    /// job: it runs only if the operation that starts it commits, as that operation's caller, in its scope. Its input is
    /// stored, so it carries no <see cref="SecretAttribute"/> unless jobs seal their inputs.
    /// </summary>
    Task<Enqueued> StartAsync<TInput>(TInput input, JobOptions? options, CancellationToken ct)
        where TInput : notnull;

    /// <summary>
    /// Cancels the job or process <paramref name="jobId"/> names (an <see cref="Enqueued.JobId"/>), with the write that's
    /// running: only from that write's handler, and only once it commits; a write that rolls back cancels nothing. Held to
    /// the jobs of the write's own scope, as each was authorized when it was enqueued or started; the platform's write
    /// reaches any, and is the only one that reaches a job of no one's scope or of the platform's. A job of another scope's
    /// answers as one that doesn't exist. A run holding a write of its own open (a job whose operation declares a discard,
    /// for its whole run; a process, for each write it sends) is cancelled once that write ends: the cancel waits for it.
    /// </summary>
    Task<JobCancelled> CancelAsync(long jobId, CancellationToken ct);
}

/// <summary>What <see cref="IJobs.CancelAsync"/> found, as it will be once the write commits.</summary>
public enum JobCancelled
{
    /// <summary>No job of this scope's still to run has that id: it ended, it's gone, or it's another scope's.</summary>
    None,

    /// <summary>
    /// It was waiting to run, for the first time or again after an attempt that failed (a process, after a snooze): it
    /// doesn't run again.
    /// </summary>
    Waiting,

    /// <summary>
    /// It's running: its run's cancellation token is signalled, on whichever node runs it. A run that ends on it is cancelled,
    /// or discarded if that was its last attempt; one that finishes anyway (its work done before it heard) completes.
    /// </summary>
    Running,
}

/// <summary>
/// A job Levee enqueues as itself, from the handler that's running: the platform's own work a write announces (an invitation's
/// email), authorized and run as the platform principal it names rather than whoever sent the write.
/// </summary>
internal interface IPlatformJobs
{
    Task<Result<Enqueued>> EnqueueAsAsync(SystemPrincipal caller, IOperation operation, JobOptions? options, CancellationToken ct);
}

/// <summary>
/// When and where a job runs. <c>Unique</c> skips the insert while an equal job is still to run: the same operation and input,
/// enqueued by the same caller in the same scope, since who it runs as is part of what's stored.
/// </summary>
[Brief("A vendor send worthless after a time (a reminder after the appointment)",
    Shape = "new JobOptions(...) { Deadline = <when> } on IJobs.EnqueueAsync: past it the job doesn't run and Levee.Http hands the transport nothing that changes the vendor (job.deadline_passed), checked before the billed record and each attempt. Never the handler's own time check, which a backoff or slow record outlasts.",
    Index = "`new JobOptions(...) { Deadline = ... }` on `IJobs.EnqueueAsync`",
    Doc = "docs/jobs.md#A job's deadline")]
[Brief("Work that runs for minutes (a report, a search), or resumes where it stopped (an agent's turn, a backfill)",
    Shape = "new JobOptions(...) { Timeout = TimeSpan.FromMinutes(<n>) } on IJobs.StartAsync or IJobs.EnqueueAsync, and context.HeartbeatAsync(ct) in a step computing for minutes without sending. Never Oxbow's JobTimeout raised for every job.",
    Index = "`new JobOptions(...) { Timeout = ... }`, `ProcessContext.HeartbeatAsync`",
    Doc = "docs/jobs.md#A job's timeout")]
public sealed record JobOptions(DateTimeOffset? RunAt = null, string? Queue = null, int? MaxAttempts = null, bool Unique = false)
{
    /// <summary>
    /// The latest time Levee hands a send of the job's to a vendor: past it the job isn't run, and an action that changes the
    /// vendor isn't sent (<c>job.deadline_passed</c>). An operation's job only; a process takes none. Not part of what
    /// <c>Unique</c> compares: an equal job still to run keeps its own.
    /// </summary>
    public DateTimeOffset? Deadline { get; init; }

    /// <summary>
    /// How long one run of the job may take before its cancellation token is signalled, in place of Oxbow's
    /// <c>JobTimeout</c> (a minute by default) for every job of the node: a process that computes for minutes takes its own.
    /// Finite, from a millisecond to <see cref="MaxTimeout"/>. A run that ignores the token and returns still completes; one
    /// that ends on it spends an attempt. A dead run that never heartbeat is rescued once both this and Oxbow's
    /// <c>RescueStuckJobsAfter</c> have passed. Not part of what <c>Unique</c> compares.
    /// </summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>The longest <see cref="Timeout"/>: what a timer takes, a little under fifty days.</summary>
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    /// <summary>Whether <paramref name="timeout"/> is one <see cref="Timeout"/> takes: a millisecond up to <see cref="MaxTimeout"/>.</summary>
    internal static bool Takes(TimeSpan timeout) => timeout >= TimeSpan.FromMilliseconds(1) && timeout <= MaxTimeout;
}

/// <summary>The job inserted, or with <c>Duplicate</c> the equal one already queued.</summary>
public readonly record struct Enqueued(long JobId, bool Duplicate);
