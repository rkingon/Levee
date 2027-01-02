using System.Collections.Concurrent;
using Levee;
using Levee.Oxbow;

namespace Levee.IntegrationTests;

public enum EndedKind
{
    Job,
    JobWithDiscard,
    Process,
    ProcessWithDiscard,
    PlatformJob,
    PlatformProcess,
}

public enum EndedWork
{
    /// <summary>Runs through; a process ignores every refusal and goes on to its next step.</summary>
    Returns,

    /// <summary>Fails for now on its first run: a job's handler answers unavailable, a process throws.</summary>
    TransientOnce,

    /// <summary>A job's handler refuses for good, so its end is decided at once.</summary>
    Refused,

    /// <summary>A process's two long steps one after the other, no unit between them.</summary>
    Straddles,

    /// <summary>A process's second write answers <c>scope.ended</c> from its handler, in a partition that's live.</summary>
    AnswersEnded,

    /// <summary>A process sends its second write, then returns at once: no step after it to find the ending.</summary>
    SendsThenReturns,

    /// <summary>A process that swallows whatever its sends and steps after its long step throw, a snooze included.</summary>
    SwallowsFailures,
}

/// <summary>What each probe ran, by its input's id and what it is, and the gates a test holds them at.</summary>
internal static class EndedRuns
{
    private static readonly ConcurrentDictionary<string, int> Ran = new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, (TaskCompletionSource Reached, TaskCompletionSource Go)> Gates = new(StringComparer.Ordinal);

    public static int Count(Guid id, string what) => Ran.AddOrUpdate($"{id}:{what}", 1, (_, n) => n + 1);

    public static int Of(Guid id, string what) => Ran.TryGetValue($"{id}:{what}", out var n) ? n : 0;

    public static (TaskCompletionSource Reached, TaskCompletionSource Go) Gate(string name) =>
        Gates.GetOrAdd(name, _ => (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously)));

    public static async Task PassAsync(string? gate, CancellationToken ct)
    {
        if (gate is null)
        {
            return;
        }
        var (reached, go) = Gate(gate);
        reached.TrySetResult();
        await go.Task.WaitAsync(ct);
    }
}

/// <summary>A tenant closed by its own write: at a gate after the ending where asked, then failing where asked, which rolls it back.</summary>
[Operation("probe.ended_close", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true, Errors = ["probe.refused"])]
public sealed record CloseEndedTenant(string Tenant, string? Gate = null, bool Fails = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class CloseEndedTenantHandler(IMemberships memberships) : IOperationHandler<CloseEndedTenant, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CloseEndedTenant operation, OperationContext context, CancellationToken ct)
    {
        var ended = await memberships.EndAsync(ct);
        if (!ended.IsSuccess)
        {
            return ended.Error;
        }
        await EndedRuns.PassAsync(operation.Gate, ct);
        return operation.Fails ? Error.Conflict("probe.refused", "Kept open after all.") : Unit.Value;
    }
}

/// <summary>Enqueues or starts one of each kind of background work, from the tenant's write.</summary>
[Operation("probe.ended_enqueue", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record EnqueueEnded(Guid Id, string Tenant, EndedKind Kind, EndedWork Work, int MaxAttempts, DateTimeOffset? RunAt = null, string? Gate = null)
    : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EnqueueEndedHandler(IJobs jobs, IPlatformJobs platform) : IOperationHandler<EnqueueEnded, long>
{
    private static readonly SystemPrincipal Platform = new("ended-platform");

    public async Task<Result<long>> HandleAsync(EnqueueEnded operation, OperationContext context, CancellationToken ct)
    {
        var options = new JobOptions(MaxAttempts: operation.MaxAttempts) { RunAt = operation.RunAt };
        var (id, tenant, work, gate) = (operation.Id, operation.Tenant, operation.Work, operation.Gate);
        var queued = operation.Kind switch
        {
            EndedKind.Job => await jobs.EnqueueAsync(new EndedJob(id, tenant, work, gate), options, ct),
            EndedKind.JobWithDiscard => await jobs.EnqueueAsync(new EndedJobWithDiscard(id, tenant, work, gate), options, ct),
            EndedKind.Process => Result<Enqueued>.Success(await jobs.StartAsync(new EndedProcessInput(id, tenant, work, gate), options, ct)),
            EndedKind.ProcessWithDiscard => Result<Enqueued>.Success(await jobs.StartAsync(new EndedProcessWithDiscard(id, tenant, work, gate), options, ct)),
            EndedKind.PlatformJob => await platform.EnqueueAsAsync(Platform, new EndedPlatformJob(id), options, ct),
            _ => await platform.EnqueueAsAsync(Platform, new StartEndedPlatformProcess(id), options, ct),
        };
        return queued.IsSuccess ? queued.Value.JobId : queued.Error;
    }
}

internal static class EndedWorks
{
    public static async Task<Result<Unit>> RunAsync(Guid id, EndedWork work, string? gate, CancellationToken ct)
    {
        var ran = EndedRuns.Count(id, "job");
        await EndedRuns.PassAsync(gate, ct);
        return work switch
        {
            // Its retry after a second, well past the ending's next look for the partition.
            EndedWork.TransientOnce when ran == 1 => Error.Unavailable(LeveeErrors.StoreUnavailable, "Try again.", TimeSpan.FromSeconds(1)),
            EndedWork.Refused => Error.Conflict("probe.refused", "Never."),
            _ => Unit.Value,
        };
    }
}

[Operation("probe.ended_job", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["probe.refused"])]
public sealed record EndedJob(Guid Id, string Tenant, EndedWork Work, string? Gate) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EndedJobHandler : IOperationHandler<EndedJob, Unit>
{
    public Task<Result<Unit>> HandleAsync(EndedJob operation, OperationContext context, CancellationToken ct) => EndedWorks.RunAsync(operation.Id, operation.Work, operation.Gate, ct);
}

[Operation("probe.ended_job_discarding", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["probe.refused"])]
public sealed record EndedJobWithDiscard(Guid Id, string Tenant, EndedWork Work, string? Gate) : IOperation<Unit>, IScopedOperation, IDiscardedAs<EndedDiscarded>
{
    string IScopedOperation.ScopeKey => Tenant;

    public EndedDiscarded Discarded(JobDiscarded discarded) => new(Id, Tenant, discarded.End, discarded.ErrorCode);
}

internal sealed class EndedJobWithDiscardHandler : IOperationHandler<EndedJobWithDiscard, Unit>
{
    public Task<Result<Unit>> HandleAsync(EndedJobWithDiscard operation, OperationContext context, CancellationToken ct) =>
        EndedWorks.RunAsync(operation.Id, operation.Work, operation.Gate, ct);
}

/// <summary>A job's or a process's end, recorded: waits, for now, until its gate (<c>discard:{id}</c>) is let go.</summary>
[Operation("probe.ended_discarded", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record EndedDiscarded(Guid Id, string Tenant, JobEnd End, string Code) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EndedDiscardedHandler : IOperationHandler<EndedDiscarded, Unit>
{
    public Task<Result<Unit>> HandleAsync(EndedDiscarded operation, OperationContext context, CancellationToken ct)
    {
        EndedRuns.Count(operation.Id, "discard-tried");
        if (!EndedRuns.Gate($"discard:{operation.Id}").Go.Task.IsCompleted)
        {
            return Task.FromResult<Result<Unit>>(Error.Unavailable(LeveeErrors.StoreUnavailable, "Later.", TimeSpan.FromMilliseconds(100)));
        }
        EndedRuns.Count(operation.Id, "discarded");
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

[Operation("probe.ended_platform_job", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Platform = true)]
public sealed record EndedPlatformJob(Guid Id) : IOperation<Unit>;

internal sealed class EndedPlatformJobHandler : IOperationHandler<EndedPlatformJob, Unit>
{
    public Task<Result<Unit>> HandleAsync(EndedPlatformJob operation, OperationContext context, CancellationToken ct)
    {
        EndedRuns.Count(operation.Id, "platform-job");
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

[Operation("probe.ended_platform_process_start", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Platform = true)]
public sealed record StartEndedPlatformProcess(Guid Id) : IOperation<Unit>;

internal sealed class StartEndedPlatformProcessHandler(IJobs jobs) : IOperationHandler<StartEndedPlatformProcess, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartEndedPlatformProcess operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new EndedPlatformProcessInput(operation.Id), null, ct);
        return Unit.Value;
    }
}

public sealed record EndedPlatformProcessInput(Guid Id);

internal sealed class EndedPlatformProcess : IProcess<EndedPlatformProcessInput>
{
    public async Task RunAsync(EndedPlatformProcessInput input, ProcessContext context, CancellationToken ct)
    {
        if ((await context.SendAsync(new EndedPlatformJob(input.Id), ct)).IsSuccess)
        {
            EndedRuns.Count(input.Id, "platform-process");
        }
    }
}

/// <summary>A write that changes nothing, so an ending leaves none of its rows: counted as its handler runs.</summary>
[Operation("probe.ended_write", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record EndedWrite(Guid Id, string Tenant, string Name, bool AnswersEnded = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EndedWriteHandler : IOperationHandler<EndedWrite, Unit>
{
    public Task<Result<Unit>> HandleAsync(EndedWrite operation, OperationContext context, CancellationToken ct)
    {
        EndedRuns.Count(operation.Id, $"write:{operation.Name}");
        return Task.FromResult<Result<Unit>>(operation.AnswersEnded ? Error.Forbidden(LeveeErrors.PartitionEnded, "Said so by its handler.") : Unit.Value);
    }
}

/// <summary>Work outside the platform for minutes, at a gate where asked: counted by what it is.</summary>
[Port(RunsLong = true)]
public interface IEndedOutside
{
    Task<Result<int>> RunAsync(Guid id, string what, string? gate, CancellationToken ct);
}

[Adapter]
internal sealed class EndedOutside : IEndedOutside
{
    public async Task<Result<int>> RunAsync(Guid id, string what, string? gate, CancellationToken ct)
    {
        await EndedRuns.PassAsync(gate, ct);
        return EndedRuns.Count(id, what);
    }
}

public sealed record EndedProcessInput(Guid Id, string Tenant, EndedWork Work, string? Gate);

public sealed record EndedProcessWithDiscard(Guid Id, string Tenant, EndedWork Work, string? Gate) : IDiscardedAs<EndedDiscarded>
{
    public EndedDiscarded Discarded(JobDiscarded discarded) => new(Id, Tenant, discarded.End, discarded.ErrorCode);
}

/// <summary>
/// A process as an app writes one that ignores what its sends answer: a write in a step, a long step at a gate, a write, a write
/// through a helper holding its principal, a step, a long step; counted at each.
/// </summary>
internal static class EndedBody
{
    public static async Task RunAsync(Guid id, string tenant, EndedWork work, string? gate, ProcessContext context, Dispatcher dispatcher, CancellationToken ct)
    {
        var ran = EndedRuns.Count(id, "body");
        await context.StepAsync("first", t => context.SendAsync(new EndedWrite(id, tenant, "first"), t), ct);
        await context.LongStepAsync<IEndedOutside, int>("outside", (outside, t) => outside.RunAsync(id, "outside", gate, t), ct);
        if (work == EndedWork.Straddles)
        {
            await context.LongStepAsync<IEndedOutside, int>("long-after", (outside, t) => outside.RunAsync(id, "long-after", null, t), ct);
            return;
        }
        await context.SendAsync(new EndedWrite(id, tenant, "second", AnswersEnded: work == EndedWork.AnswersEnded), ct);
        if (work == EndedWork.SendsThenReturns)
        {
            return;
        }
        await Swallowing(work, () => dispatcher.SendAsync(new EndedWrite(id, tenant, "helper"), context.Principal, ct));
        await Swallowing(work, () => context.StepAsync("after", _ => Task.FromResult<Result<int>>(EndedRuns.Count(id, "step-after")), ct));
        await Swallowing(work, () => context.LongStepAsync<IEndedOutside, int>("long-after", (outside, t) => outside.RunAsync(id, "long-after", null, t), ct));
        if (work == EndedWork.TransientOnce && ran == 1)
        {
            throw new InvalidOperationException($"{LeveeErrors.StoreUnavailable}: Try again.");
        }
    }

    private static async Task Swallowing(EndedWork work, Func<Task> act)
    {
        try
        {
            await act();
        }
        catch (Exception e) when (work == EndedWork.SwallowsFailures && e is not OperationCanceledException)
        {
            EndedRuns.Count(Guid.Empty, "swallowed");
        }
    }
}

internal sealed class EndedProcess(Dispatcher dispatcher) : IProcess<EndedProcessInput>
{
    public Task RunAsync(EndedProcessInput input, ProcessContext context, CancellationToken ct) =>
        EndedBody.RunAsync(input.Id, input.Tenant, input.Work, input.Gate, context, dispatcher, ct);
}

internal sealed class EndedDiscardingProcess(Dispatcher dispatcher) : IProcess<EndedProcessWithDiscard>
{
    public Task RunAsync(EndedProcessWithDiscard input, ProcessContext context, CancellationToken ct) =>
        EndedBody.RunAsync(input.Id, input.Tenant, input.Work, input.Gate, context, dispatcher, ct);
}
