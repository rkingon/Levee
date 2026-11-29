using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public enum Child
{
    Reads,
    Writes,
    WritesOnce,
    ActsOutside,
}

/// <summary>Sends <see cref="Child"/> from its handler, answering the child's error code, or <c>ok</c>.</summary>
[Operation("probe.sends_from_read", "member", Platform = true)]
public sealed record SendsFromRead(Child Sends) : IOperation<string>;

/// <summary>The same, from a write declared harmless to repeat.</summary>
[Operation("probe.sends_from_write", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SendsFromWrite(Child Sends) : IOperation<string>;

[Operation("probe.child_reads", "member", Platform = true)]
public sealed record ChildReads(Guid Id) : IOperation<Unit>;

[Operation("probe.child_writes", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChildWrites(Guid Id) : IOperation<Unit>;

[Operation("probe.child_writes_once", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record ChildWritesOnce(Guid Id) : IOperation<Unit>;

[Operation("probe.child_acts_outside", "member", Platform = true, Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record ChildActsOutside(Guid Id) : IOperation<Unit>;

/// <summary>Which children's handlers ran, by the id they were sent with.</summary>
internal static class ChildrenRan
{
    public static readonly ConcurrentDictionary<Guid, string> Of = new();

    public static Task<Result<Unit>> Ran(Guid id, string name)
    {
        Of[id] = name;
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class ChildReadsHandler : IOperationHandler<ChildReads, Unit>
{
    public Task<Result<Unit>> HandleAsync(ChildReads operation, OperationContext context, CancellationToken ct) => ChildrenRan.Ran(operation.Id, "reads");
}

internal sealed class ChildWritesHandler : IOperationHandler<ChildWrites, Unit>
{
    public Task<Result<Unit>> HandleAsync(ChildWrites operation, OperationContext context, CancellationToken ct) => ChildrenRan.Ran(operation.Id, "writes");
}

internal sealed class ChildWritesOnceHandler : IOperationHandler<ChildWritesOnce, Unit>
{
    public Task<Result<Unit>> HandleAsync(ChildWritesOnce operation, OperationContext context, CancellationToken ct) => ChildrenRan.Ran(operation.Id, "writes once");
}

internal sealed class ChildActsOutsideHandler : IOperationHandler<ChildActsOutside, Unit>
{
    public Task<Result<Unit>> HandleAsync(ChildActsOutside operation, OperationContext context, CancellationToken ct) => ChildrenRan.Ran(operation.Id, "acts outside");
}

internal static class Senders
{
    public static async Task<Result<string>> SendAsync(Dispatcher dispatcher, Child child, Guid id, OperationContext context, CancellationToken ct)
    {
        var sent = child switch
        {
            Child.Reads => await dispatcher.SendAsync(new ChildReads(id), context.Principal, ct),
            Child.Writes => await dispatcher.SendAsync(new ChildWrites(id), context.Principal, ct),
            Child.WritesOnce => await dispatcher.SendAsync(new ChildWritesOnce(id), context.Principal, ct),
            _ => await dispatcher.SendAsync(new ChildActsOutside(id), context.Principal, ct),
        };
        return sent.IsSuccess ? "ok" : sent.Error.Code;
    }
}

internal sealed class SendsFromReadHandler(Dispatcher dispatcher) : IOperationHandler<SendsFromRead, string>
{
    public Task<Result<string>> HandleAsync(SendsFromRead operation, OperationContext context, CancellationToken ct) =>
        Senders.SendAsync(dispatcher, operation.Sends, SentEffectsTests.Id.Value, context, ct);
}

internal sealed class SendsFromWriteHandler(Dispatcher dispatcher) : IOperationHandler<SendsFromWrite, string>
{
    public Task<Result<string>> HandleAsync(SendsFromWrite operation, OperationContext context, CancellationToken ct) =>
        Senders.SendAsync(dispatcher, operation.Sends, SentEffectsTests.Id.Value, context, ct);
}

/// <summary>A read whose admission sends <see cref="Child"/> as it checks it.</summary>
[Operation("probe.checked", "member", Platform = true)]
public sealed record Checked(Guid Id, Child Sends) : IOperation<Unit>;

internal sealed class CheckedHandler : IOperationHandler<Checked, Unit>
{
    public Task<Result<Unit>> HandleAsync(Checked operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>Sends what a <see cref="Checked"/> names as it admits it, and keeps what the send was answered, by its id.</summary>
internal sealed class SendsAsItAdmits(Dispatcher dispatcher) : IAdmission
{
    public static readonly ConcurrentDictionary<Guid, string> Answered = new();

    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is Checked { Id: var id, Sends: var child })
        {
            Answered[id] = await Senders.SendAsync(dispatcher, child, id, context, ct) is { IsSuccess: true } said ? said.Value : "failed";
        }
        return null;
    }
}

/// <summary>A read whose admission, or whose handler, leaves a task running that sends once the call has ended.</summary>
[Operation("probe.lingers", "member", Platform = true)]
public sealed record Lingers(Guid Id, bool FromItsAdmission) : IOperation<Unit>;

/// <summary>The tasks a <see cref="Lingers"/> left running, by its id, and what each was answered once released.</summary>
internal static class Lingered
{
    public static readonly ConcurrentDictionary<Guid, (TaskCompletionSource Release, Task<string> Sent)> Of = new();

    public static void Leave(Dispatcher dispatcher, Guid id, Child child, OperationContext context)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Of[id] = (release, Task.Run(async () =>
        {
            await release.Task;
            var sent = await Senders.SendAsync(dispatcher, child, id, context, CancellationToken.None);
            return sent.IsSuccess ? sent.Value : "failed";
        }, CancellationToken.None));
    }
}

internal sealed class LingersHandler(Dispatcher dispatcher) : IOperationHandler<Lingers, Unit>
{
    public Task<Result<Unit>> HandleAsync(Lingers operation, OperationContext context, CancellationToken ct)
    {
        if (!operation.FromItsAdmission)
        {
            Lingered.Leave(dispatcher, operation.Id, Child.Reads, context);
        }
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class LingersAsItAdmits(Dispatcher dispatcher) : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is Lingers { FromItsAdmission: true, Id: var id })
        {
            Lingered.Leave(dispatcher, id, Child.Writes, context);
        }
        return Task.FromResult<Error?>(null);
    }
}

/// <summary>A read whose admission leaves a task that sends a read, which its own handler releases and waits on.</summary>
[Operation("probe.released_by_its_handler", "member", Platform = true)]
public sealed record ReleasedByItsHandler(Guid Id) : IOperation<string>;

internal sealed class ReleasedByItsHandlerHandler : IOperationHandler<ReleasedByItsHandler, string>
{
    public async Task<Result<string>> HandleAsync(ReleasedByItsHandler operation, OperationContext context, CancellationToken ct)
    {
        var (release, sent) = Lingered.Of[operation.Id];
        release.SetResult();
        return await sent;
    }
}

internal sealed class LeavesAReadAsItAdmits(Dispatcher dispatcher) : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is ReleasedByItsHandler { Id: var id })
        {
            Lingered.Leave(dispatcher, id, Child.Reads, context);
        }
        return Task.FromResult<Error?>(null);
    }
}

/// <summary>A scoped service of the operation's whose disposal throws, as the operation's scope is disposed.</summary>
internal sealed class DisposesBadly : IDisposable
{
    public void Dispose() => throw new InvalidOperationException("a cleanup, failing");
}

/// <summary>What an operation sends from its handler is held to what it declares; and what's told of a call never changes it.</summary>
public sealed class SentEffectsTests
{
    private static readonly Member Ada = new("ada", "acme", Admin: true);

    internal static readonly AsyncLocal<Guid> Id = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dispatcher Build() => DispatcherTests.Services(new Store(), new Outcomes()).GetRequiredService<Dispatcher>();

    [Theory]
    [InlineData(Child.Writes)]
    [InlineData(Child.WritesOnce)]
    [InlineData(Child.ActsOutside)]
    public async Task A_read_sends_nothing_that_writes_or_acts_outside_and_what_it_sent_never_runs(Child child)
    {
        Id.Value = Guid.CreateVersion7();

        var said = await Build().SendAsync(new SendsFromRead(child), Ada, Ct);

        Assert.Equal(LeveeErrors.Internal, said.Value);
        Assert.False(ChildrenRan.Of.ContainsKey(Id.Value));
    }

    [Theory]
    [InlineData(Child.WritesOnce)]
    [InlineData(Child.ActsOutside)]
    public async Task A_write_harmless_to_repeat_sends_nothing_its_repeat_would_do_twice_nor_anything_it_doesnt_declare(Child child)
    {
        Id.Value = Guid.CreateVersion7();

        var said = await Build().SendAsync(new SendsFromWrite(child), Ada, Ct);

        Assert.Equal(LeveeErrors.Internal, said.Value);
        Assert.False(ChildrenRan.Of.ContainsKey(Id.Value));
    }

    [Theory]
    [InlineData(Child.Writes)]
    [InlineData(Child.ActsOutside)]
    public async Task A_check_sends_nothing_with_effects_and_what_it_sent_never_runs(Child child)
    {
        var id = Guid.CreateVersion7();
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s.AddScoped<IAdmission, SendsAsItAdmits>())
            .GetRequiredService<Dispatcher>();

        var checkedOne = await dispatcher.SendAsync(new Checked(id, child), Ada, Ct);

        Assert.True(checkedOne.IsSuccess);
        Assert.Equal(LeveeErrors.Internal, SendsAsItAdmits.Answered[id]);
        Assert.False(ChildrenRan.Of.ContainsKey(id));
    }

    [Fact]
    public async Task A_check_that_sends_a_read_has_it_answered()
    {
        var id = Guid.CreateVersion7();
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s.AddScoped<IAdmission, SendsAsItAdmits>())
            .GetRequiredService<Dispatcher>();

        var checkedOne = await dispatcher.SendAsync(new Checked(id, Child.Reads), Ada, Ct);

        Assert.True(checkedOne.IsSuccess);
        Assert.Equal("ok", SendsAsItAdmits.Answered[id]);
        Assert.Equal("reads", ChildrenRan.Of[id]);
        Assert.Null(AmbientOperation.Current);
    }

    [Theory]
    [InlineData(false, Child.Reads, "reads")]
    [InlineData(true, Child.Reads, "reads")]
    [InlineData(true, Child.Writes, "writes")]
    public async Task What_an_operation_sends_within_what_it_declares_runs(bool writes, Child child, string ran)
    {
        Id.Value = Guid.CreateVersion7();
        var dispatcher = Build();

        var said = writes
            ? await dispatcher.SendAsync(new SendsFromWrite(child), Ada, Ct)
            : await dispatcher.SendAsync(new SendsFromRead(child), Ada, Ct);

        Assert.Equal("ok", said.Value);
        Assert.Equal(ran, ChildrenRan.Of[Id.Value]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_a_check_or_a_handler_left_running_sends_once_the_call_ended_never_runs(bool fromItsAdmission)
    {
        var id = Guid.CreateVersion7();
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s.AddScoped<IAdmission, LingersAsItAdmits>())
            .GetRequiredService<Dispatcher>();

        var lingered = await dispatcher.SendAsync(new Lingers(id, fromItsAdmission), Ada, Ct);
        var (release, sent) = Lingered.Of[id];
        release.SetResult();

        Assert.True(lingered.IsSuccess);
        Assert.Equal(LeveeErrors.Internal, await sent);
        Assert.False(ChildrenRan.Of.ContainsKey(id));
    }

    [Fact]
    public async Task An_outcome_recorder_keeps_what_it_keeps_by_a_write_of_its_own_whatever_ran_before_it()
    {
        var id = Guid.CreateVersion7();
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s.AddScoped<IOperationOutcome, KeepsByAWrite>())
            .GetRequiredService<Dispatcher>();

        var read = await dispatcher.SendAsync(new ChildReads(id), Ada, Ct);

        Assert.True(read.IsSuccess);
        Assert.Equal("ok", KeepsByAWrite.Kept[id]);
        Assert.Equal("writes", ChildrenRan.Of[id]);
    }

    [Fact]
    public async Task What_a_check_left_running_acts_for_no_call_once_the_check_returned_though_its_call_goes_on()
    {
        var id = Guid.CreateVersion7();
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s.AddScoped<IAdmission, LeavesAReadAsItAdmits>())
            .GetRequiredService<Dispatcher>();

        var answered = await dispatcher.SendAsync(new ReleasedByItsHandler(id), Ada, Ct);

        Assert.Equal(LeveeErrors.Internal, answered.Value);
        Assert.False(ChildrenRan.Of.ContainsKey(id));
    }

    [Fact]
    public async Task A_process_sends_only_what_may_run_again()
    {
        var id = Guid.CreateVersion7();
        var run = new Member("ada", "acme", Admin: true);
        Dispatcher.HoldToAttempt(run, new ProcessRun("jobs", 1, (_, _) => Task.CompletedTask, seal: null));
        var dispatcher = Build();

        var once = await dispatcher.SendAsync(new ChildWritesOnce(id), run, Ct);
        var again = await dispatcher.SendAsync(new ChildWrites(id), run, Ct);

        Assert.Equal(ErrorKind.Internal, once.Error!.Kind);
        Assert.True(again.IsSuccess, again.Error?.Code);
        Assert.Equal("writes", ChildrenRan.Of[id]);
    }

    [Fact]
    public async Task A_superseded_attempt_is_told_so_whatever_the_cleanup_of_the_operation_it_sent_does()
    {
        var run = new Member("ada", "acme", Admin: true);
        Dispatcher.HoldToAttempt(run, new ProcessRun("jobs", 1, (services, _) =>
        {
            services.GetRequiredService<DisposesBadly>();
            throw new AttemptSuperseded(new InvalidOperationException("Oxbow's own: the attempt was superseded"));
        }, seal: null));
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s.AddScoped<DisposesBadly>()).GetRequiredService<Dispatcher>();

        await Assert.ThrowsAsync<AttemptSuperseded>(() => dispatcher.SendAsync(new ChildWrites(Guid.CreateVersion7()), run, Ct));
    }

    public enum Told
    {
        Started,
        Stopped,
        Measured,
    }

    [Theory]
    [InlineData(Told.Started)]
    [InlineData(Told.Stopped)]
    [InlineData(Told.Measured)]
    public async Task A_listener_that_throws_never_changes_how_a_call_ended(Told told)
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();
        using var root = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var throwing = new Throwing(root.TraceId, told);
        var principal = new Member("ada", "acme");

        var written = await dispatcher.SendAsync(new Remember("acme", "milk", "1234"), principal, Ct);
        var refused = await dispatcher.SendAsync(new Remember("globex", "milk", "1234"), principal, Ct);

        Assert.True(written.IsSuccess, written.Error?.Code);
        Assert.Equal(1, store.Commits);
        Assert.Equal("access.tenant", refused.Error!.Code);
        Assert.Same(root, Activity.Current);
        Assert.True(throwing.Threw);
    }

    [Fact]
    public async Task A_listener_told_a_call_sent_from_a_handler_started_or_stopped_never_sees_the_senders_operation()
    {
        using var root = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
        var seen = new ConcurrentQueue<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == LeveeTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = span => Saw(span, "started"),
            ActivityStopped = span => Saw(span, "stopped"),
        };
        ActivitySource.AddActivityListener(listener);
        void Saw(Activity span, string what)
        {
            if (span.TraceId == root.TraceId)
            {
                seen.Enqueue($"{what}:{AmbientOperation.Current?.Descriptor.Name ?? "none"}");
            }
        }

        var said = await Build().SendAsync(new Ambient(Nested: true, Linger: false, Authorize: false), Ada, Ct);

        Assert.Equal("probe.ambient:True/probe.ambient:True/True", said.Value);
        Assert.Equal(["started:none", "started:none", "stopped:none", "stopped:none"], seen);
    }

    /// <summary>A listener of spans or of the meter that throws as it's told, for the test's own trace alone.</summary>
    private sealed class Throwing : IDisposable
    {
        private readonly ActivityListener _spans;
        private readonly MeterListener _metrics = new();
        private int _threw;

        public Throwing(ActivityTraceId trace, Told told)
        {
            void Throw()
            {
                Interlocked.Exchange(ref _threw, 1);
                throw new InvalidOperationException("a listener, failing");
            }
            _spans = new ActivityListener
            {
                ShouldListenTo = source => source.Name == LeveeTelemetry.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStarted = span =>
                {
                    if (told == Told.Started && span.TraceId == trace)
                    {
                        Throw();
                    }
                },
                ActivityStopped = span =>
                {
                    if (told == Told.Stopped && span.TraceId == trace)
                    {
                        Throw();
                    }
                },
            };
            ActivitySource.AddActivityListener(_spans);
            _metrics.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == LeveeTelemetry.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _metrics.SetMeasurementEventCallback<double>((_, _, _, _) =>
            {
                if (told == Told.Measured && Activity.Current?.TraceId == trace)
                {
                    Throw();
                }
            });
            _metrics.Start();
        }

        public bool Threw => Volatile.Read(ref _threw) == 1;

        public void Dispose()
        {
            _spans.Dispose();
            _metrics.Dispose();
        }
    }
}

/// <summary>Keeps that a read ended by dispatching a write of its own, as <see cref="IOperationOutcome"/> says a recorder does.</summary>
internal sealed class KeepsByAWrite(Dispatcher dispatcher) : IOperationOutcome
{
    public static readonly ConcurrentDictionary<Guid, string> Kept = new();

    public async Task RecordAsync(OperationOutcome outcome, CancellationToken ct)
    {
        if (outcome.Operation.Name != "probe.child_reads")
        {
            return;
        }
        var id = System.Text.Json.JsonDocument.Parse(outcome.Input).RootElement.GetProperty("id").GetGuid();
        var kept = await dispatcher.SendAsync(new ChildWrites(id), outcome.Principal, ct);
        Kept[id] = kept.IsSuccess ? "ok" : kept.Error.Code;
    }
}
