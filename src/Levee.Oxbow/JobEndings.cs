using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;

namespace Levee.Oxbow;

/// <summary>
/// The end of a job whose operation declares a discard: decided once by the run that finds it (its attempts spent, a refusal,
/// its deadline, a crash past its attempts), recorded under the attempt's lock, then delivered as its discard, once. A
/// success is recorded in the operation's own unit, so a run of a job that ended finds it and runs nothing. What's left
/// pending (a run that died after deciding, a job cancelled or pruned since) is delivered by <see cref="SettleAsync"/>.
/// </summary>
internal sealed partial class JobEndings(IServiceScopeFactory scopes, Dispatcher dispatcher, JobTable table, LeveeJobsOptions options, JobEndsUsed used,
    TimeProvider time, Microsoft.Extensions.Options.IOptions<OxbowOptions> oxbow, IServiceProvider services, ProcessInputs inputs, ILogger<JobEndings> log)
{
    /// <summary>The attempts Oxbow keeps past the app's, for runs that crash before deciding.</summary>
    internal const int Margin = 3;

    /// <summary>How often a pending end no run will deliver is looked for.</summary>
    internal static readonly TimeSpan Settling = TimeSpan.FromMinutes(1);

    /// <summary>How long what the store or a restorer couldn't answer waits (a delivery, a process's partition read): a snooze, never an attempt.</summary>
    internal static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // Its own purpose, apart from the kind's args and a process's results, so none is read as another.
    private const string Purpose = "levee_job_end.discard";

    /// <summary>What a pending end is refused with once its discard is no longer what its job's operation declares.</summary>
    internal const string Undeclared = "job.discard_undeclared";

    // Levee's own bookkeeping of ends: the platform's, as no app's caller.
    private static readonly SystemPrincipal Ender = new("levee.job-ends");

    private static readonly WorkScope Platform = new(null, ReadOnly: false);

    /// <summary>A run of a job whose operation declares <paramref name="discard"/>: what Oxbow is told, null for done.</summary>
    public async Task<Exception?> RunAsync(IServiceProvider run, OperationEnvelope job, JobEnding ending, OperationDescriptor descriptor, Type discard,
        JobAttempt attempt, ActivityContext enqueuedBy, DevAttempt? dev, CancellationToken ct)
    {
        var link = new JobLink(table.Name, attempt.Id);
        var linked = dev?.LinkedCall;
        var found = await AsLeveeAsync((ends, t) => ends.FindAsync(link, t), ct);
        if (found is { State: JobEndRow.Pending })
        {
            return await DeliverAsync(run, found, principal: null, enqueuedBy, attempt.Outcome, snoozes: true, linked, ct);
        }
        if (found is not null)
        {
            attempt.Outcome(found.State);
            return null;
        }
        var caller = job.Caller;
        var target = ending.Scope;
        var restored = await RestoreAsync(run, caller, ct);
        if (restored.Waits)
        {
            return new JobSnoozeException(Wait);
        }
        JobDiscarded? ended = null;
        if (attempt.Number > ending.Attempts)
        {
            ended = new JobDiscarded(JobEnd.AttemptsSpent, LastCode(attempt.Errors), ErrorKind.Unavailable, attempt.Number - 1, MayHaveReached: false);
        }
        else if (job.Deadline is { } due && time.GetUtcNow() > due)
        {
            ended = new JobDiscarded(JobEnd.DeadlinePassed, LeveeErrors.JobDeadlinePassed, ErrorKind.Conflict, attempt.Number - 1, MayHaveReached: false);
        }
        try
        {
            if (restored.Principal is not { } principal)
            {
                await RefuseAsync(link, attempt.AttemptedAt, LeveeErrors.Unauthenticated, new JobDiscarded(JobEnd.Refused, LeveeErrors.Unauthenticated,
                    ErrorKind.Unauthenticated, attempt.Number - 1, MayHaveReached: false), caller, target, ct);
                attempt.Outcome(JobEndRow.Refused);
                return null;
            }
            if (ended is null)
            {
                var result = await dispatcher.SendJsonAsync(Entry.Job, job.Operation, job.Input, principal, job.Scope, enqueuedBy, new JobRun
                {
                    Attempt = dev,
                    Deadline = job.Deadline,
                    Target = JobTarget.Read(attempt.Metadata) ?? target,
                    Link = link with { Attempted = attempt.AttemptedAt },
                    Open = (sent, t) => sent.GetRequiredService<IJobEnds>().HoldAsync(link, attempt.AttemptedAt, t),
                    Committing = (sent, t) => sent.GetRequiredService<IJobEnds>().SucceededAsync(link, attempt.AttemptedAt, t),
                }, ct);
                if (result.IsSuccess)
                {
                    attempt.Outcome(JobEndRow.Succeeded);
                    return null;
                }
                var error = result.Error;
                if (error.Transient && attempt.Number < ending.Attempts)
                {
                    return Run.Ending(error);
                }
                ended = new JobDiscarded(error.Code == LeveeErrors.JobDeadlinePassed ? JobEnd.DeadlinePassed : error.Transient ? JobEnd.AttemptsSpent : JobEnd.Refused,
                    error.Code, error.Kind, attempt.Number, MayHaveReached: false);
            }
            return await EndAsync(run, link, attempt, ended, () => Read(descriptor, job.Input), discard, principal, caller, target, enqueuedBy, linked, ct);
        }
        catch (AttemptSuperseded)
        {
            // Its rescuer's run is the job now, and decides its end.
            return new JobAttemptSupersededException(attempt.Id);
        }
    }

    /// <summary>The end decided, then delivered while this run still holds it: what Oxbow is told, null for done.</summary>
    private async Task<Exception?> EndAsync(IServiceProvider run, JobLink link, JobAttempt attempt, JobDiscarded ended, Func<Result<object>> input, Type discard,
        Principal principal, JobEndCaller caller, WorkScope target, ActivityContext enqueuedBy, string? linked, CancellationToken ct)
    {
        var decided = await DecideAsync(link, attempt.AttemptedAt, ended, input, discard, principal, caller, target, ct);
        if (decided is null)
        {
            attempt.Outcome(JobEndRow.Refused);
            return null;
        }
        if (decided.State == JobEndRow.Pending)
        {
            return await DeliverAsync(run, decided, principal, enqueuedBy, attempt.Outcome, snoozes: true, linked, ct);
        }
        attempt.Outcome(decided.State);
        return null;
    }

    private static Result<object> Read(OperationDescriptor descriptor, JsonElement input)
    {
        var read = ContractWire.ReadInput(descriptor, input, _ => { });
        return read.IsSuccess ? Result<object>.Success(read.Value) : read.Error!;
    }

    /// <summary>A process's input as its run reads it; refused when it no longer reads (its type changed under it).</summary>
    private static Result<object> Read(Type type, JsonElement input)
    {
        try
        {
            return input.Deserialize(type, LeveeJson.Options) is { } read
                ? Result<object>.Success(read)
                : Error.Validation(LeveeErrors.InvalidInput, $"{type.Name}'s stored input is empty.");
        }
        catch (Exception e)
        {
            return ContractWire.Refused(type.Name, e, refused: null);
        }
    }

    /// <summary>
    /// A run of a process whose input declares <paramref name="discard"/>: its end recorded once, as a job's is. The run that
    /// returns records its success, under its attempt's lock, as its caller in its scope; the last attempt that fails (a
    /// snooze is no attempt, a superseded one is its rescuer's), or one that's refused, records the end and sends the discard.
    /// </summary>
    /// <param name="process">Runs the process as the caller handed it, and says what Oxbow is told of the run: null when it returned.</param>
    public async Task<Exception?> ProcessAsync(IServiceProvider run, Type type, JsonElement input, JobEndCaller caller, JobEnding ending, Type discard,
        JobAttempt attempt, ActivityContext startedBy, Func<Principal, Task<Exception?>> process, string? linked, CancellationToken ct)
    {
        var link = new JobLink(table.Name, attempt.Id);
        var found = await AsLeveeAsync((ends, t) => ends.FindAsync(link, t), ct);
        if (found is { State: JobEndRow.Pending })
        {
            return await DeliverAsync(run, found, principal: null, startedBy, attempt.Outcome, snoozes: true, linked, ct);
        }
        if (found is not null)
        {
            attempt.Outcome(found.State);
            return null;
        }
        var target = ending.Scope;
        var restored = await RestoreAsync(run, caller, ct);
        if (restored.Waits)
        {
            return new JobSnoozeException(Wait);
        }
        try
        {
            if (restored.Principal is not { } principal)
            {
                await RefuseAsync(link, attempt.AttemptedAt, LeveeErrors.Unauthenticated, new JobDiscarded(JobEnd.Refused, LeveeErrors.Unauthenticated,
                    ErrorKind.Unauthenticated, attempt.Number - 1, MayHaveReached: false), caller, target, ct);
                attempt.Outcome(JobEndRow.Refused);
                return null;
            }
            JobDiscarded ended;
            if (attempt.Number > ending.Attempts)
            {
                ended = new JobDiscarded(JobEnd.AttemptsSpent, LastCode(attempt.Errors), ErrorKind.Internal, attempt.Number - 1, MayHaveReached: false);
            }
            else
            {
                var failed = await process(principal);
                // Its partition ended: refused for good under this attempt's lock, the discard not sent, since its scope opens to nothing now.
                if (failed is PartitionEndedRun partition)
                {
                    try
                    {
                        await RefuseAsync(link, attempt.AttemptedAt, partition.Error.Code, new JobDiscarded(JobEnd.Refused, partition.Error.Code, partition.Error.Kind,
                            partition.Ran ? attempt.Number : attempt.Number - 1, MayHaveReached: false), caller, target, ct);
                    }
                    // Recorded on a later run, spending no attempt: spent, the next would be taken for attempts run out.
                    catch (Exception e) when (Passing(e) && !ct.IsCancellationRequested)
                    {
                        return new JobSnoozeException(Wait);
                    }
                    attempt.Outcome(JobEndRow.Refused);
                    return null;
                }
                if (failed is null)
                {
                    var recorded = await dispatcher.InUnitOrRefusedAsync(target, principal, "a process's end",
                        async (sent, t) =>
                        {
                            await sent.GetRequiredService<IJobEnds>().SucceededAsync(link, attempt.AttemptedAt, t);
                            return true;
                        }, ct);
                    if (recorded.IsSuccess)
                    {
                        attempt.Outcome(JobEndRow.Succeeded);
                        return null;
                    }
                    // For now: a snooze, which spends no attempt, so the next run resumes past its recorded steps and records it then,
                    // its last attempt included.
                    if (recorded.Error!.Transient)
                    {
                        return new JobSnoozeException(recorded.Error.RetryAfter ?? Wait);
                    }
                    // For good (its caller can't open its scope now): the end is decided refused, as its discard would be.
                    ended = new JobDiscarded(JobEnd.Refused, recorded.Error.Code, recorded.Error.Kind, attempt.Number, MayHaveReached: false);
                    return await EndAsync(run, link, attempt, ended, () => Read(type, input), discard, principal, caller, target, startedBy, linked, ct);
                }
                if (failed is JobSnoozeException or JobAttemptSupersededException || (failed is not JobCancelException && attempt.Number < ending.Attempts))
                {
                    return failed;
                }
                ended = failed is JobCancelException
                    ? new JobDiscarded(JobEnd.Refused, LeveeErrors.Cancelled, ErrorKind.Conflict, attempt.Number, MayHaveReached: false)
                    : new JobDiscarded(JobEnd.AttemptsSpent, CodeOf(failed), ErrorKind.Internal, attempt.Number, MayHaveReached: false);
            }
            return await EndAsync(run, link, attempt, ended, () => Read(type, input), discard, principal, caller, target, startedBy, linked, ct);
        }
        catch (AttemptSuperseded)
        {
            return new JobAttemptSupersededException(attempt.Id);
        }
    }

    /// <summary>A process's failure by its code, as a run that fails on an error throws it (<c>"{code}: {message}"</c>); <c>internal</c> for anything else.</summary>
    private static string CodeOf(Exception failed) =>
        failed.Message.Split(':', 2)[0] is var code && Code().IsMatch(code) && failed.Message.Contains(':', StringComparison.Ordinal) ? code : LeveeErrors.Internal;

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$")]
    private static partial System.Text.RegularExpressions.Regex Code();

    /// <summary>
    /// The end recorded, once, in the job's scope as its caller, under the attempt's lock (none for an end Oxbow decided): its
    /// discard made from the input and the end's facts as recorded, so every delivery sends the same. Null when the input
    /// can't be read back, which is refused instead.
    /// </summary>
    private async Task<JobEndRow?> DecideAsync(JobLink link, DateTimeOffset? attempted, JobDiscarded ended, Func<Result<object>> input,
        Type discard, Principal principal, JobEndCaller caller, WorkScope target, CancellationToken ct)
    {
        var read = input();
        if (!read.IsSuccess)
        {
            await RefuseAsync(link, attempted, read.Error!.Code, ended, caller, target, ct);
            return null;
        }
        var discards = dispatcher.Catalog.Find(discard)!;
        var decided = await dispatcher.InUnitOrRefusedAsync(target, principal, "a job's end", async (sent, t) =>
        {
            var ends = sent.GetRequiredService<IJobEnds>();
            await ends.OwnAsync(t);
            var facts = ended with { MayHaveReached = await ends.ReachedAsync(link, attempted, t) };
            var made = JobDiscards.Make(read.Value, discard, facts);
            var written = JobDiscards.Written(discards, made).GetRawText();
            return await ends.DecideAsync(link, attempted, facts, discards.Name, options.SealSecrets ? Protector.ProtectStepResult(Purpose, written) : written,
                options.SealSecrets, caller, t);
        }, ct);
        // Its caller can't open the job's scope now (a member removed since): refused for good, recorded as Levee's own.
        if (!decided.IsSuccess)
        {
            await RefuseAsync(link, attempted, decided.Error.Code, ended, caller, target, ct);
            return null;
        }
        return decided.Value;
    }

    /// <summary>
    /// The discard sent, once: its unit holds the pending end from before its handler until it commits, and records it
    /// delivered as it does; one found delivered or refused since sends nothing. A durable refusal is recorded in a
    /// transaction of Levee's own; a transient failure waits, unrecorded, for the next run or settling.
    /// </summary>
    // linked: the call that enqueued the job, where the path knows it (from the job's row); the discard's own call is linked to it.
    private async Task<Exception?> DeliverAsync(IServiceProvider run, JobEndRow row, Principal? principal, ActivityContext enqueuedBy, Action<string> outcome,
        bool snoozes, string? linked, CancellationToken ct)
    {
        var facts = row.Discarded!;
        if (principal is null)
        {
            var restored = await RestoreAsync(run, row.Caller, ct);
            if (restored.Waits)
            {
                return snoozes ? new JobSnoozeException(Wait) : null;
            }
            if (restored.Principal is null)
            {
                await RefuseAsync(row.Job, attempted: null, LeveeErrors.Unauthenticated, facts, row.Caller, row.Target, ct);
                outcome(JobEndRow.Refused);
                return null;
            }
            principal = restored.Principal;
        }
        using var input = JsonDocument.Parse(row.Sealed ? Protector.UnprotectStepResult(Purpose, row.Input!) : row.Input!);
        Result<JsonElement> sent;
        try
        {
            sent = await dispatcher.SendJsonAsync(Entry.Job, row.Discard!, input.RootElement, principal, row.Caller.Scope, enqueuedBy, new JobRun
            {
                LinkedCall = linked,
                Link = row.Job,
                Discarding = true,
                // The job's holder, kept with its end (none for an end from before): its discard holds it too, and reaches every holder only where the job did.
                Target = row.Target,
                Open = async (unit, t) =>
                {
                    if (!await unit.GetRequiredService<IJobEnds>().TakeAsync(row.Job, t))
                    {
                        throw new DiscardSettled();
                    }
                },
                Committing = (unit, t) => unit.GetRequiredService<IJobEnds>().DeliveredAsync(row.Job, t),
            }, ct);
        }
        catch (DiscardSettled)
        {
            outcome(JobEndRow.Delivered);
            return null;
        }
        if (sent.IsSuccess)
        {
            outcome(JobEndRow.Delivered);
            return null;
        }
        // Only what may pass waits: a bug in the discard (internal) is refused, as no wait mends it.
        if (sent.Error.Kind == ErrorKind.Unavailable)
        {
            LogWaits(log, row.Job.Id, row.Discard!, sent.Error.Code);
            return snoozes ? new JobSnoozeException(sent.Error.RetryAfter ?? Wait) : null;
        }
        await RefuseAsync(row.Job, attempted: null, sent.Error.Code, facts, row.Caller, row.Target, ct);
        LogRefused(log, row.Job.Id, row.Discard!, sent.Error.Code);
        outcome(JobEndRow.Refused);
        return null;
    }

    /// <summary>
    /// Levee's periodic settling: the ends whose job's row is gone are swept, and a pending end no run of its job will deliver
    /// (it died after deciding, or the job was cancelled or pruned since) is delivered, or refused once its discard is no
    /// operation's now. Run wherever the schema keeps ends, whatever the catalog declares now: a job queued with a discard
    /// outlives the declaration. Nothing where it keeps none.
    /// </summary>
    public async Task SettleAsync(CancellationToken ct)
    {
        if (!await AsLeveeAsync((ends, t) => ends.InstalledAsync(t), ct))
        {
            return;
        }
        await AsLeveeAsync((ends, t) => ends.SweepAsync(table.Name, t), ct);
        var stranded = await AsLeveeAsync((ends, t) => ends.StrandedAsync(table.Name, t), ct);
        foreach (var row in stranded)
        {
            await using var run = OwnedScope.Of(scopes, log, "a job's discard");
            try
            {
                if (!used.Discards.Contains(row.Discard!))
                {
                    await UndeclaredAsync(row, ct);
                    continue;
                }
                // Levee's job-end row keeps no link to the enqueuer, and the job's own row may be pruned by now.
                await DeliverAsync(run.ServiceProvider, row, principal: null, default, _ => { }, snoozes: false, linked: null, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                LogUnsettled(log, e, row.Job.Id, row.Discard ?? "(none)");
            }
        }
    }

    /// <summary>
    /// A run of a job enqueued with a discard its operation no longer declares (removed, renamed, or another in its place):
    /// the end recorded stands, and a pending one is refused, since what it was decided with is no longer what the operation
    /// declares; either way the operation isn't run again. False with none recorded, when it runs as a job without one.
    /// </summary>
    public async Task<bool> EndedAsync(JobAttempt attempt, CancellationToken ct)
    {
        var found = await AsLeveeAsync((ends, t) => ends.FindAsync(new JobLink(table.Name, attempt.Id), t), ct);
        if (found is null)
        {
            return false;
        }
        attempt.Outcome(found.State == JobEndRow.Pending ? await UndeclaredAsync(found, ct) : found.State);
        return true;
    }

    private async Task<string> UndeclaredAsync(JobEndRow row, CancellationToken ct)
    {
        await RefuseAsync(row.Job, attempted: null, Undeclared, row.Discarded!, row.Caller, row.Target, ct);
        LogUndeclared(log, row.Job.Id, row.Discard!);
        return JobEndRow.Refused;
    }

    /// <summary>
    /// An end Oxbow decided with no worker of Levee's deciding (cancelled through its client, its crash margin spent, a unique
    /// key's conflict), told by Oxbow's discard hook, which is best-effort: recorded under the same end and delivered, as far
    /// as this node gets. A run that refused to run it (forged, unknown, no longer repeatable) decided it has no end.
    /// </summary>
    public async Task AbandonedAsync(JobDiscardContext ended, CancellationToken ct)
    {
        if ((used.Discarding.Count == 0 && used.Processes.Count == 0) || ended.Reason == JobDiscardReason.WorkerCancelled)
        {
            return;
        }
        if (Abandoned(ended) is not { } job)
        {
            return;
        }
        var link = new JobLink(table.Name, ended.Job.Id) { Ended = ended.Job.AttemptedAt };
        var linked = DevCapture.On ? JobCall.Read(ended.Job.Metadata) : null;
        await using var run = OwnedScope.Of(scopes, log, "a job's discard");
        var found = await AsLeveeAsync((ends, t) => ends.FindAsync(link, t), ct);
        if (found is { State: JobEndRow.Pending })
        {
            await DeliverAsync(run.ServiceProvider, found, principal: null, EnqueuedBy.Read(job.TraceParent), _ => { }, snoozes: false, linked, ct);
            return;
        }
        if (found is not null)
        {
            return;
        }
        LogAbandoned(log, ended.Job.Id, job.Name, ended.Reason.ToString());
        var restored = await RestoreAsync(run.ServiceProvider, job.Caller, ct);
        var facts = new JobDiscarded(JobEnd.Abandoned, LeveeErrors.Cancelled, ErrorKind.Unavailable, ended.Job.Attempt, MayHaveReached: false);
        if (restored.Principal is not { } principal)
        {
            if (!restored.Waits)
            {
                await RefuseAsync(link, attempted: null, LeveeErrors.Unauthenticated, facts, job.Caller, job.Ending.Scope, ct);
            }
            return;
        }
        JobEndRow? decided;
        try
        {
            decided = await DecideAsync(link, attempted: null, facts, job.Input, job.Discard, principal, job.Caller, job.Ending.Scope, ct);
        }
        catch (AttemptSuperseded)
        {
            // Staff ran the job again since Oxbow ended it: no end of this execution's, the new run's is its own to decide.
            return;
        }
        if (decided is { State: JobEndRow.Pending })
        {
            await DeliverAsync(run.ServiceProvider, decided, principal, EnqueuedBy.Read(job.TraceParent), _ => { }, snoozes: false, linked, ct);
        }
    }

    /// <summary>A job Oxbow ended, as its end is decided: an operation's or a process's whose discard is still the one it was enqueued with.</summary>
    private sealed record Ended(string Name, JobEndCaller Caller, JobEnding Ending, Type Discard, Func<Result<object>> Input, string? TraceParent);

    private Ended? Abandoned(JobDiscardContext ended)
    {
        var kind = ended.Job.Kind;
        if (kind is not ("levee_operation" or "levee_operation_sealed" or "levee_process" or "levee_process_sealed"))
        {
            return null;
        }
        var args = kind.EndsWith("_sealed", StringComparison.Ordinal) ? Protector.UnprotectArgs(ended.Job) : ended.Job.Args;
        var json = oxbow.Value.JsonSerializerOptions;
        if (kind.StartsWith("levee_operation", StringComparison.Ordinal))
        {
            var job = (kind == "levee_operation_sealed"
                ? JsonSerializer.Deserialize<SealedOperationJob>(args, json)?.Read()
                : JsonSerializer.Deserialize<OperationJob>(args, json)?.Read())!;
            return job.Ending is { } ending && Run.Forged(ended.Job.Id, ended.Job.Metadata, job.Subject, job.System, job.Scope, unscoped: false, job.Holder) is null
                && dispatcher.Catalog.Find(job.Operation) is { } descriptor && JobDiscards.StillDeclared(dispatcher.Catalog, descriptor, ending.Discard) is { } discard
                ? new Ended(job.Operation, job.Caller, ending, discard, () => Read(descriptor, job.Input), job.TraceParent)
                : null;
        }
        var process = kind == "levee_process_sealed"
            ? JsonSerializer.Deserialize<SealedProcessJob>(args, json) is { } sealedJob ? Envelope.Of(sealedJob) : null
            : JsonSerializer.Deserialize<ProcessJob>(args, json) is { } plain ? Envelope.Of(plain) : null;
        return process is { Ending: { } kept } && Run.Forged(ended.Job.Id, ended.Job.Metadata, process.Caller.Subject, process.Caller.System, process.Caller.Scope, process.Unscoped, process.Caller.Holder) is null
            && inputs.Find(process.Name) is { } type && JobDiscards.Of(type) is [var declared] && dispatcher.Catalog.Find(declared)?.Name == kept.Discard
            ? new Ended(type.Name, process.Caller, kept, declared, () => Read(type, process.Input), process.TraceParent)
            : null;
    }

    /// <summary>What a process's job stores, sealed or not, as its end reads it.</summary>
    internal sealed record Envelope(string Name, JsonElement Input, JobEndCaller Caller, bool Unscoped, JobEnding? Ending, string? TraceParent)
    {
        public static Envelope Of(ProcessJob job) => new(job.Process, job.Input, new(job.Subject, job.System, job.Scope, job.Credential, job.Kind, job.Member == true,
            job.Access, job.Guest == true, job.Bound, job.Holder), job.Unscoped, job.Ending, job.TraceParent);

        public static Envelope Of(SealedProcessJob job) => new(job.Process, job.Input, new(job.Subject, job.System, job.Scope, job.Credential, job.Kind, job.Member == true,
            job.Access, job.Guest == true, job.Bound, job.Holder), job.Unscoped, job.Ending, job.TraceParent);
    }

    // Resolved only where a job seals: one registered but unmade (no key ring) would otherwise fail every job's run.
    private IJobArgsProtector Protector => services.GetRequiredService<IJobArgsProtector>();

    private Task<T> AsLeveeAsync<T>(Func<IJobEnds, CancellationToken, Task<T>> run, CancellationToken ct) =>
        dispatcher.InUnitAsync(Platform, Ender, "a job's end", async (sent, t) =>
        {
            var ends = sent.GetRequiredService<IJobEnds>();
            await ends.OwnAsync(t);
            return await run(ends, t);
        }, ct);

    private async Task AsLeveeAsync(Func<IJobEnds, CancellationToken, Task> run, CancellationToken ct) =>
        await AsLeveeAsync(async (ends, t) =>
        {
            await run(ends, t);
            return true;
        }, ct);

    private Task RefuseAsync(JobLink link, DateTimeOffset? attempted, string code, JobDiscarded facts, JobEndCaller caller, WorkScope target, CancellationToken ct) =>
        AsLeveeAsync((ends, t) => ends.RefusedAsync(link, attempted, code, facts, caller, target, t), ct);

    /// <summary>
    /// The caller restored as the job's envelope names it. One the app's restorer rejects, or restores as another, is refused
    /// for good with no app code run; one it couldn't reach this time (the store, a timeout) waits.
    /// </summary>
    private static async Task<(Principal? Principal, bool Waits)> RestoreAsync(IServiceProvider run, JobEndCaller caller, CancellationToken ct)
    {
        try
        {
            var principal = await Run.RestoreAsync(run, caller.Subject, caller.System, caller.Scope, "enqueued", ct, caller.Member, caller.Access, caller.Guest, caller.Holder) with { };
            CredentialLimits.Keep(principal, CredentialLimits.Read(caller.Access), caller.Scope);
            Dispatcher.Credit(principal, caller.Credential);
            Dispatcher.RecordAs(principal, caller.Kind);
            caller.Bound?.Hold(principal);
            // The attempt runs as whoever it's restored as, on every path to its end: a discard sent after is a call of its own.
            DevCapture.Current?.As(principal);
            return (principal, false);
        }
        catch (Exception e) when (Passing(e) && !ct.IsCancellationRequested)
        {
            return (null, true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return (null, false);
        }
    }

    private static bool Passing(Exception e) => e switch
    {
        System.Data.Common.DbException { IsTransient: true } or TimeoutException or HttpRequestException => true,
        OperationFailedException failed => failed.Error.Transient,
        _ => e.InnerException is { } inner && Passing(inner),
    };

    /// <summary>The code the last attempt failed with; a crash leaves none.</summary>
    private static string LastCode(IReadOnlyList<AttemptError> errors) => Run.Told(errors) ?? LeveeErrors.Cancelled;

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {Job}'s discard {Discard} was refused for good ({Code}): its end is recorded refused, and nothing more is sent")]
    private static partial void LogRefused(ILogger logger, long job, string discard, string code);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {Job}'s pending discard {Discard} is no longer what its operation declares: its end is recorded refused ("
        + Undeclared + "), nothing is sent, and its operation isn't run again")]
    private static partial void LogUndeclared(ILogger logger, long job, string discard);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Job}'s discard {Discard} failed for now ({Code}): it's sent again later")]
    private static partial void LogWaits(ILogger logger, long job, string discard, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Job} ({Work}) was ended by Oxbow ({Reason}) with no run of Levee's deciding: its discard is sent best-effort")]
    private static partial void LogAbandoned(ILogger logger, long job, string work, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {Job}'s pending discard {Discard} couldn't be settled; it's tried again at the next settling")]
    private static partial void LogUnsettled(ILogger logger, Exception exception, long job, string discard);
}

/// <summary>Settles, every so often, the ends of jobs whose operations declare a discard: sweeps the settled, delivers the stranded.</summary>
[JobKind("levee_job_ends")]
internal sealed record SettleJobEnds : IJobArgs;

internal sealed class SettleJobEndsWorker(JobEndings endings) : IWorker<SettleJobEnds>
{
    public Task WorkAsync(Job<SettleJobEnds> job, CancellationToken cancellationToken) => endings.SettleAsync(cancellationToken);
}

/// <summary>Oxbow's best-effort hook, for the ends it decides without a run of Levee's.</summary>
internal sealed class JobEndHook(JobEndings endings) : IJobDiscardHandler
{
    public Task HandleAsync(JobDiscardContext context, CancellationToken cancellationToken) => endings.AbandonedAsync(context, cancellationToken);
}

/// <summary>Each process's input that declares a discard, as a Host starts: LEVEE123 again, for an assembly the build didn't judge.</summary>
internal sealed class ProcessDiscardsAtStart : ILeveeStartCheck
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([.. JobDiscards.ProcessRefusals(services.GetRequiredService<OperationCatalog>(), services.GetRequiredService<ProcessInputs>().Inputs)]);
}
