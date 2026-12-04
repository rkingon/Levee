namespace Levee;

/// <summary>
/// Runs an operation later, as a job. Only from inside an operation: the enqueue is authorized as the current caller, the
/// job is inserted in the current transaction (it commits or rolls back with it), and it runs through the pipeline as a
/// <see cref="JobPrincipal"/> for that caller. Jobs run at least once, so an operation whose repeat isn't safe
/// (<see cref="Idempotency.None"/>) is refused, and so is one carrying a <see cref="SecretAttribute"/> input, at any depth,
/// unless jobs seal their inputs (<c>AddLeveeJobs(sealSecrets: true)</c>).
/// </summary>
[Brief("Work after a commit (an email, a vendor call, an integration event)",
    Shape = "A job: IJobs.EnqueueAsync an operation from the handler, in its transaction, so it's queued only if the operation commits, and run at least once. Never a table or a loop of the app's own.",
    Index = "`IJobs.EnqueueAsync(operation, ...)` from the handler",
    Doc = "docs/jobs.md#Committed together")]
[Brief("A rule across several rows that concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer",
    Shape = "One job per item, enqueued by the run's operation, its result checked (var enqueued = await jobs.EnqueueAsync(new IssueBill(tenant, id), new JobOptions(Unique: true), ct); if (!enqueued.IsSuccess) return enqueued.Error;), each its own transaction changing one aggregate, held to its version: Oxbow spreads them across workers and retries each on its own. Unique skips only a job equal to one still to run, so the job's handler checks what's persisted (the bill already issued) before it acts. Not a worker claiming a batch with `for update skip locked`.",
    Index = "one job per item through `IJobs.EnqueueAsync(..., new JobOptions(Unique: true))`, its handler checking what's persisted, not a row lock",
    Doc = "docs/aggregates.md#A rule across rows, without a row lock")]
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
}

/// <summary>
/// When and where a job runs. <c>Unique</c> skips the insert while an equal job is still to run: the same operation and input,
/// enqueued by the same caller in the same scope, since who it runs as is part of what's stored.
/// </summary>
[Brief("A job whose vendor send is worthless after a time (a reminder that lands after the appointment)",
    Shape = "new JobOptions(...) { Deadline = <when> } on IJobs.EnqueueAsync: past it the job isn't run, and Levee.Http hands nothing that changes the vendor to the transport (job.deadline_passed), checked before the billed record and before every attempt. Never a time check of the handler's own before the send, which a backoff or a slow record outlasts.",
    Index = "`new JobOptions(...) { Deadline = ... }` on `IJobs.EnqueueAsync`",
    Doc = "docs/jobs.md#A job's deadline")]
public sealed record JobOptions(DateTimeOffset? RunAt = null, string? Queue = null, int? MaxAttempts = null, bool Unique = false)
{
    /// <summary>
    /// The latest time Levee hands a send of the job's to a vendor: past it the job isn't run, and an action that changes the
    /// vendor isn't sent (<c>job.deadline_passed</c>). An operation's job only; a process takes none. Not part of what
    /// <c>Unique</c> compares: an equal job still to run keeps its own.
    /// </summary>
    public DateTimeOffset? Deadline { get; init; }
}

/// <summary>The job inserted, or with <c>Duplicate</c> the equal one already queued.</summary>
public readonly record struct Enqueued(long JobId, bool Duplicate);
