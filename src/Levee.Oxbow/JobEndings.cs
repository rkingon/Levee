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
    TimeProvider time, Microsoft.Extensions.Options.IOptions<OxbowOptions> oxbow, IServiceProvider services, ILogger<JobEndings> log)
{
    /// <summary>The attempts Oxbow keeps past the app's, for runs that crash before deciding.</summary>
    internal const int Margin = 3;

    /// <summary>How often a pending end no run will deliver is looked for.</summary>
    internal static readonly TimeSpan Settling = TimeSpan.FromMinutes(1);

    /// <summary>How long a delivery the store or a restorer couldn't make waits: a snooze, never an attempt.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // Its own purpose, apart from the kind's args and a process's results, so none is read as another.
    private const string Purpose = "levee_job_end.discard";

    /// <summary>What a pending end is refused with once its discard is no longer what its job's operation declares.</summary>
    internal const string Undeclared = "job.discard_undeclared";

    // Levee's own bookkeeping of ends: the platform's, as no app's caller.
    private static readonly SystemPrincipal Ender = new("levee.job-ends");

    private static readonly WorkScope Platform = new(null, ReadOnly: false);

    /// <summary>A run of a job whose operation declares <paramref name="discard"/>: what Oxbow is told, null for done.</summary>
    public async Task<Exception?> RunAsync(IServiceProvider run, OperationEnvelope job, JobEnding ending, OperationDescriptor descriptor, Type discard,
        JobAttempt attempt, ActivityContext enqueuedBy, CancellationToken ct)
    {
        var link = new JobLink(table.Name, attempt.Id);
        var found = await AsLeveeAsync((ends, t) => ends.FindAsync(link, t), ct);
        if (found is { State: JobEndRow.Pending })
        {
            return await DeliverAsync(run, found, principal: null, enqueuedBy, attempt.Outcome, snoozes: true, ct);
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
                    Deadline = job.Deadline,
                    Link = link,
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
            var decided = await DecideAsync(link, attempt.AttemptedAt, ended, job, descriptor, discard, principal, caller, target, ct);
            if (decided is null)
            {
                attempt.Outcome(JobEndRow.Refused);
                return null;
            }
            if (decided.State == JobEndRow.Pending)
            {
                return await DeliverAsync(run, decided, principal, enqueuedBy, attempt.Outcome, snoozes: true, ct);
            }
            attempt.Outcome(decided.State);
            return null;
        }
        catch (AttemptSuperseded)
        {
            // Its rescuer's run is the job now, and decides its end.
            return new JobAttemptSupersededException(attempt.Id);
        }
    }

    /// <summary>
    /// The end recorded, once, in the job's scope as its caller, under the attempt's lock (none for an end Oxbow decided): its
    /// discard made from the input and the end's facts as recorded, so every delivery sends the same. Null when the input
    /// can't be read back, which is refused instead.
    /// </summary>
    private async Task<JobEndRow?> DecideAsync(JobLink link, DateTimeOffset? attempted, JobDiscarded ended, OperationEnvelope job, OperationDescriptor descriptor,
        Type discard, Principal principal, JobEndCaller caller, WorkScope target, CancellationToken ct)
    {
        var read = ContractWire.ReadInput(descriptor, job.Input, _ => { });
        if (!read.IsSuccess)
        {
            await RefuseAsync(link, attempted, read.Error.Code, ended, caller, target, ct);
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
    private async Task<Exception?> DeliverAsync(IServiceProvider run, JobEndRow row, Principal? principal, ActivityContext enqueuedBy, Action<string> outcome,
        bool snoozes, CancellationToken ct)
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
                Link = row.Job,
                Discarding = true,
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
                await DeliverAsync(run.ServiceProvider, row, principal: null, default, _ => { }, snoozes: false, ct);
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
        if (used.Discarding.Count == 0 || ended.Reason == JobDiscardReason.WorkerCancelled
            || ended.Job.Kind is not ("levee_operation" or "levee_operation_sealed"))
        {
            return;
        }
        var args = ended.Job.Kind == "levee_operation_sealed" ? Protector.UnprotectArgs(ended.Job) : ended.Job.Args;
        var json = oxbow.Value.JsonSerializerOptions;
        var job = (ended.Job.Kind == "levee_operation_sealed"
            ? JsonSerializer.Deserialize<SealedOperationJob>(args, json)?.Read()
            : JsonSerializer.Deserialize<OperationJob>(args, json)?.Read())!;
        if (job.Ending is not { } ending || Run.Forged(ended.Job.Id, ended.Job.Metadata, job.Subject, job.System, job.Scope, unscoped: false) is not null
            || dispatcher.Catalog.Find(job.Operation) is not { } descriptor || JobDiscards.StillDeclared(dispatcher.Catalog, descriptor, ending.Discard) is not { } discard)
        {
            return;
        }
        var link = new JobLink(table.Name, ended.Job.Id);
        await using var run = OwnedScope.Of(scopes, log, "a job's discard");
        var found = await AsLeveeAsync((ends, t) => ends.FindAsync(link, t), ct);
        if (found is { State: JobEndRow.Pending })
        {
            await DeliverAsync(run.ServiceProvider, found, principal: null, EnqueuedBy.Read(job.TraceParent), _ => { }, snoozes: false, ct);
            return;
        }
        if (found is not null)
        {
            return;
        }
        LogAbandoned(log, ended.Job.Id, job.Operation, ended.Reason.ToString());
        var caller = job.Caller;
        var restored = await RestoreAsync(run.ServiceProvider, caller, ct);
        var facts = new JobDiscarded(JobEnd.Abandoned, LeveeErrors.Cancelled, ErrorKind.Unavailable, ended.Job.Attempt, MayHaveReached: false);
        if (restored.Principal is not { } principal)
        {
            if (!restored.Waits)
            {
                await RefuseAsync(link, attempted: null, LeveeErrors.Unauthenticated, facts, caller, ending.Scope, ct);
            }
            return;
        }
        var decided = await DecideAsync(link, attempted: null, facts, job, descriptor, discard, principal, caller, ending.Scope, ct);
        if (decided is { State: JobEndRow.Pending })
        {
            await DeliverAsync(run.ServiceProvider, decided, principal, EnqueuedBy.Read(job.TraceParent), _ => { }, snoozes: false, ct);
        }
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
            var principal = await Run.RestoreAsync(run, caller.Subject, caller.System, caller.Scope, "enqueued", ct, caller.Member, caller.Access, caller.Guest) with { };
            CredentialLimits.Keep(principal, CredentialLimits.Read(caller.Access), caller.Scope);
            Dispatcher.Credit(principal, caller.Credential);
            Dispatcher.RecordAs(principal, caller.Kind);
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

    /// <summary>The code the last attempt failed with, as Levee told Oxbow (<see cref="Run.Ending(Error)"/>); a crash leaves none.</summary>
    private static string LastCode(IReadOnlyList<AttemptError> errors)
    {
        var told = errors.Count == 0 ? "" : errors[^1].Error;
        var message = told.IndexOf(": ", StringComparison.Ordinal) is var at and >= 0 ? told[(at + 2)..] : told;
        var code = message.Split(' ', 2)[0];
        return System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$") ? code : LeveeErrors.Cancelled;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {Job}'s discard {Discard} was refused for good ({Code}): its end is recorded refused, and nothing more is sent")]
    private static partial void LogRefused(ILogger logger, long job, string discard, string code);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {Job}'s pending discard {Discard} is no longer what its operation declares: its end is recorded refused ("
        + Undeclared + "), nothing is sent, and its operation isn't run again")]
    private static partial void LogUndeclared(ILogger logger, long job, string discard);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Job}'s discard {Discard} failed for now ({Code}): it's sent again later")]
    private static partial void LogWaits(ILogger logger, long job, string discard, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Job} ({Operation}) was ended by Oxbow ({Reason}) with no run of Levee's deciding: its discard is sent best-effort")]
    private static partial void LogAbandoned(ILogger logger, long job, string operation, string reason);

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
