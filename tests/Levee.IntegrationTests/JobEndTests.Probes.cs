using System.Collections.Concurrent;
using Levee;
using Levee.Oxbow;
using Oxbow;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

public enum EndWork
{
    Succeeds,
    Transient,
    Refused,
    ReadsMeterThenRefuses,
    DiscardRefused,
    DiscardSendsBilled,
    DiscardWaitsOnce,
    DiscardWaitsUntilReleased,
    DiscardElsewhere,
    PinsThenRefuses,
    EchoesThenRefuses,
}

/// <summary>What each job's handler and its discard did, by the job's input's id.</summary>
internal static class Ends
{
    public static readonly ConcurrentDictionary<Guid, int> Ran = new();

    public static readonly ConcurrentDictionary<Guid, ConcurrentQueue<(JobEnd End, string Code, bool MayHaveReached)>> Delivered = new();

    public static readonly ConcurrentDictionary<Guid, int> DiscardTried = new();

    /// <summary>What an unbilled keyed send of the job's answered it: null once it succeeded.</summary>
    public static readonly ConcurrentDictionary<Guid, string?> Pinned = new();

    /// <summary>Run in the job's handler, before it answers, with the job's id: a billed send's row an earlier run left, say.</summary>
    public static readonly ConcurrentDictionary<Guid, Func<long, Task>> InHandler = new();

    /// <summary>Released when a discard that waits may go on.</summary>
    public static readonly ConcurrentDictionary<Guid, TaskCompletionSource> Release = new();

    public static IReadOnlyList<(JobEnd End, string Code, bool MayHaveReached)> Of(Guid id) =>
        Delivered.TryGetValue(id, out var delivered) ? [.. delivered] : [];

    public static TaskCompletionSource Gate(Guid id) => Release.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
}

/// <summary>A message to send, whose end, if it doesn't succeed, is recorded as the message failed.</summary>
[Operation("probe.send_message", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["probe.refused"])]
public sealed record SendMessage(Guid Id, string Tenant, EndWork Work) : IOperation<Unit>, IScopedOperation, IDiscardedAs<MarkMessageFailed>
{
    string IScopedOperation.ScopeKey => Tenant;

    public MarkMessageFailed Discarded(JobDiscarded discarded) =>
        new(Id, Work == EndWork.DiscardElsewhere ? "elsewhere" : Tenant, Work, discarded.End, discarded.ErrorCode, discarded.MayHaveReached);
}

[Operation("probe.mark_message_failed", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["probe.refused"])]
public sealed record MarkMessageFailed(Guid Id, string Tenant, EndWork Work, JobEnd End, string Code, bool MayHaveReached) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A job of the same kind with no discard: its deadline alone holds it.</summary>
[Operation("probe.send_reminder", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record SendReminder(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Enqueues a message or a reminder, with the attempts and deadline it's given; or starts a process with a deadline.</summary>
[Operation("probe.enqueue_message", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record EnqueueMessage(Guid Id, string Tenant, EndWork Work, int MaxAttempts, DateTimeOffset? Deadline, bool Reminder = false, bool Process = false)
    : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EnqueueMessageHandler(IJobs jobs) : IOperationHandler<EnqueueMessage, long>
{
    public async Task<Result<long>> HandleAsync(EnqueueMessage operation, OperationContext context, CancellationToken ct)
    {
        var options = new JobOptions(MaxAttempts: operation.MaxAttempts) { Deadline = operation.Deadline };
        if (operation.Process)
        {
            return (await jobs.StartAsync(new VendorProcessInput(operation.Id, operation.Tenant, VendorWork.ProcessReturnsAndCleanupThrows), options, ct)).JobId;
        }
        var queued = await jobs.EnqueueAsync(operation.Reminder
            ? new SendReminder(operation.Id, operation.Tenant)
            : new SendMessage(operation.Id, operation.Tenant, operation.Work), options, ct);
        return queued.IsSuccess ? queued.Value.JobId : queued.Error;
    }
}

internal sealed class SendReminderHandler : IOperationHandler<SendReminder, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendReminder operation, OperationContext context, CancellationToken ct)
    {
        Ends.Ran.AddOrUpdate(operation.Id, 1, (_, n) => n + 1);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class SendMessageHandler(INotes notes, MeterApi meter) : IOperationHandler<SendMessage, Unit>
{
    public async Task<Result<Unit>> HandleAsync(SendMessage operation, OperationContext context, CancellationToken ct)
    {
        Ends.Ran.AddOrUpdate(operation.Id, 1, (_, n) => n + 1);
        // What it writes goes with its success: rolled back with any failure, or a superseded attempt.
        notes.Add(Note.Create(operation.Id, operation.Tenant, NoteText.From("sent").Value, context.Now));
        if (Ends.InHandler.TryGetValue(operation.Id, out var act))
        {
            await act(context.Job!.Id);
        }
        if (operation.Work == EndWork.PinsThenRefuses)
        {
            // Whatever the meter made of it: the end says it may have reached it.
            Ends.Pinned[operation.Id] = (await meter.PinAsync("p-1", $"pin:{operation.Id}", ct)).Error?.Code;
        }
        if (operation.Work == EndWork.EchoesThenRefuses)
        {
            await meter.EchoAsync("p-1", ct);
        }
        if (operation.Work == EndWork.ReadsMeterThenRefuses)
        {
            var read = await meter.ReadAsync("p-1", ct);
            if (!read.IsSuccess)
            {
                return read.Error;
            }
        }
        return operation.Work switch
        {
            EndWork.Transient => Error.Unavailable(LeveeErrors.StoreUnavailable, "Try again."),
            EndWork.Succeeds => Unit.Value,
            _ => Error.Conflict("probe.refused", "Never."),
        };
    }
}

internal sealed class MarkMessageFailedHandler(MeterApi meter) : IOperationHandler<MarkMessageFailed, Unit>
{
    public async Task<Result<Unit>> HandleAsync(MarkMessageFailed operation, OperationContext context, CancellationToken ct)
    {
        var tried = Ends.DiscardTried.AddOrUpdate(operation.Id, 1, (_, n) => n + 1);
        switch (operation.Work)
        {
            case EndWork.DiscardRefused:
                return Error.Conflict("probe.refused", "Not this one.");
            case EndWork.DiscardSendsBilled:
                await meter.ReadAsync("p-1", ct);
                break;
            case EndWork.DiscardWaitsOnce when tried == 1:
                return Error.Unavailable(LeveeErrors.StoreUnavailable, "Later.", TimeSpan.FromMilliseconds(100));
            case EndWork.DiscardWaitsUntilReleased when !Ends.Gate(operation.Id).Task.IsCompleted:
                return Error.Unavailable(LeveeErrors.StoreUnavailable, "Later.", TimeSpan.FromMilliseconds(100));
        }
        Ends.Delivered.GetOrAdd(operation.Id, _ => new()).Enqueue((operation.End, operation.Code, operation.MayHaveReached));
        return Unit.Value;
    }
}

/// <summary>
/// Restores members as <see cref="RestoreMembers"/> does; one whose subject begins <c>gone@</c> is restored as someone else,
/// and the first restore of one beginning <c>slow@</c> waits until it's released; that of one beginning <c>late@</c> waits
/// too, then restores someone else.
/// </summary>
internal sealed class RestoreOrRefuse : IJobPrincipals
{
    public static readonly ConcurrentDictionary<string, TaskCompletionSource> Held = new();

    /// <summary>Set as a <c>late@</c> restore answers someone else.</summary>
    public static readonly ConcurrentDictionary<string, TaskCompletionSource> Refused = new();

    public async ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct)
    {
        if (job.Subject.StartsWith("gone@", StringComparison.Ordinal))
        {
            return new Member("someone-else@" + job.Subject[5..], job.Subject[5..]);
        }
        if (job.Subject.StartsWith("late@", StringComparison.Ordinal) && Held.TryRemove(job.Subject, out var late))
        {
            await late.Task.WaitAsync(ct);
            Refused.GetOrAdd(job.Subject, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
            return new Member("someone-else@" + job.Subject[5..], job.Subject[5..]);
        }
        if (job.Subject.StartsWith("slow@", StringComparison.Ordinal) && Held.TryRemove(job.Subject, out var held))
        {
            await held.Task.WaitAsync(ct);
        }
        return job;
    }
}

/// <summary>Holds an operation's job's first attempt after it returned, before Oxbow writes how it ended.</summary>
internal sealed class HoldOperationAfterRun : IJobWorkMiddleware
{
    public static readonly ConcurrentDictionary<Guid, TaskCompletionSource> Returned = new();

    public static readonly ConcurrentDictionary<Guid, TaskCompletionSource> Held = new();

    public async Task InvokeAsync(JobContext context, JobWorkDelegate next)
    {
        await next(context);
        if (context.Args is OperationJob { Input: var input } && context.Job.Attempt == 1 && input.TryGetProperty("id", out var named)
            && named.TryGetGuid(out var id) && Held.TryGetValue(id, out var held))
        {
            Returned.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
            await held.Task;
        }
    }
}
