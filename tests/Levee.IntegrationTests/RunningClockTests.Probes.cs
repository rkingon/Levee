using System.Collections.Concurrent;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>Starts a reply drafted, then sent once <c>Minutes</c> have passed on the Host's clock.</summary>
[Operation("probe.start_timed_reply", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartTimedReply(string Tenant, int Minutes) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StartTimedReplyHandler(IJobs jobs) : IOperationHandler<StartTimedReply, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartTimedReply operation, OperationContext context, CancellationToken ct)
    {
        // Longer than the wait: a skip fires the job's timeout too, as real time would.
        await jobs.StartAsync(new TimedReplyInput(operation.Tenant, operation.Minutes), new JobOptions(MaxAttempts: 1) { Timeout = TimeSpan.FromMinutes(operation.Minutes * 3) }, ct);
        return Unit.Value;
    }
}

public sealed record TimedReplyInput(string Tenant, int Minutes);

internal sealed class TimedReplyProcess(TimeProvider time) : IProcess<TimedReplyInput>
{
    /// <summary>Set once the wait's timer is made, so a skip the test makes after it passes the wait's due time.</summary>
    public static readonly ConcurrentDictionary<string, TaskCompletionSource> Waiting = new();

    public async Task RunAsync(TimedReplyInput input, ProcessContext context, CancellationToken ct)
    {
        var drafted = await context.StepAsync("drafted", c => context.SendAsync(new CreateNote(Guid.CreateVersion7(), input.Tenant, "drafted"), c), ct);
        if (!drafted.IsSuccess)
        {
            throw new InvalidOperationException(drafted.Error.Message);
        }
        var wait = Task.Delay(TimeSpan.FromMinutes(input.Minutes), time, ct);
        Waiting.GetOrAdd(input.Tenant, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        await wait;
        var sent = await context.SendAsync(new CreateNote(Guid.CreateVersion7(), input.Tenant, "sent"), ct);
        if (!sent.IsSuccess)
        {
            throw new InvalidOperationException(sent.Error.Message);
        }
    }
}
