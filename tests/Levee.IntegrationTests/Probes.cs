using Levee;
using Oxbow;
using Sample.Application;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed record Member(string Subject, string Tenant) : Principal(Subject);

/// <summary>An API key issued to one tenant: the scope is its credentials', never its input's.</summary>
public sealed record ApiKey(string Subject, string Tenant) : Principal(Subject), IScopedPrincipal
{
    public override CredentialKind? Credential => CredentialKind.ApiKey;

    string IScopedPrincipal.ScopeKey => Tenant;
}

/// <summary>An app's agent in one tenant: its credentials carry the tenant and its holder there.</summary>
public sealed record TenantAgent(string Subject, string Tenant, string Holder) : Principal(Subject), IScopedPrincipal, IHeldPrincipal
{
    string IScopedPrincipal.ScopeKey => Tenant;
}

/// <summary>
/// A member acts only in their own tenant, and so does a job they enqueued: this app's subjects name their tenant
/// (<c>ada@acme</c>), where a real one would look its member up. The platform acts anywhere.
/// </summary>
[Refuses("access.tenant")]
internal sealed class TenantAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(request.Principal switch
    {
        SystemPrincipal or JobPrincipal { System: true } => null,
        Member m when request.Scope.Key == m.Tenant => null,
        ApiKey k when request.Scope.Key == k.Tenant => null,
        TenantAgent a when request.Scope.Key == a.Tenant => null,
        Integration c when request.Scope.Key == c.ScopeKey => null,
        JobPrincipal j when request.Scope.Key is { } key && j.Subject.EndsWith("@" + key, StringComparison.Ordinal) => null,
        _ => Error.Forbidden("access.tenant", "Not your tenant."),
    });
}

/// <summary>Declares only reads, then writes: the contract is wrong, and the database says so.</summary>
[Operation("probe.sneak", "member")]
public sealed record Sneak(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Writes into another tenant from its own scope.</summary>
[Operation("probe.trespass", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record Trespass(string Tenant, string Victim) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Enqueues a job, then refuses: the job must go with it.</summary>
[Operation("probe.enqueue_then_refuse", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.refused"])]
public sealed record EnqueueThenRefuse(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class SneakHandler(INotes notes) : IOperationHandler<Sneak, Unit>
{
    public Task<Result<Unit>> HandleAsync(Sneak operation, OperationContext context, CancellationToken ct)
    {
        notes.Add(Note.Create(Guid.CreateVersion7(), operation.Tenant, Sample.Domain.NoteText.From("sneaked").Value, context.Now));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class TrespassHandler(INotes notes) : IOperationHandler<Trespass, Unit>
{
    public Task<Result<Unit>> HandleAsync(Trespass operation, OperationContext context, CancellationToken ct)
    {
        notes.Add(Note.Create(Guid.CreateVersion7(), operation.Victim, Sample.Domain.NoteText.From("trespassed").Value, context.Now));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class EnqueueThenRefuseHandler(IJobs jobs) : IOperationHandler<EnqueueThenRefuse, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EnqueueThenRefuse operation, OperationContext context, CancellationToken ct)
    {
        await jobs.EnqueueAsync(new CreateNote(Guid.CreateVersion7(), operation.Tenant, "never"), null, ct);
        return Error.Validation("probe.refused", "No.");
    }
}

/// <summary>Enqueues a note into another tenant: the enqueue is checked as the caller.</summary>
[Operation("probe.enqueue_elsewhere", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record EnqueueElsewhere(string Tenant, string Victim) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public enum Unfit { Repeats, Secret, Streams }

/// <summary>Enqueues an operation that can't run as a job: one that isn't safe to repeat, carries a secret, or streams.</summary>
[Operation("probe.enqueue_unfit", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record EnqueueUnfit(string Tenant, Unfit Why) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.with_secret", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record WithSecret(string Tenant, [property: Secret] string Pin) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EnqueueElsewhereHandler(IJobs jobs) : IOperationHandler<EnqueueElsewhere, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EnqueueElsewhere operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new CreateNote(Guid.CreateVersion7(), operation.Victim, "planted"), null, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}

internal sealed class EnqueueUnfitHandler(IJobs jobs) : IOperationHandler<EnqueueUnfit, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EnqueueUnfit operation, OperationContext context, CancellationToken ct)
    {
        IOperation unfit = operation.Why switch
        {
            Unfit.Secret => new WithSecret(operation.Tenant, "1234"),
            Unfit.Streams => new WatchNotes(operation.Tenant),
            _ => new Trespass(operation.Tenant, operation.Tenant),
        };
        await jobs.EnqueueAsync(unfit, null, ct);
        return Unit.Value;
    }
}

[Operation("probe.watch_notes", "member")]
public sealed record WatchNotes(string Tenant) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class WatchNotesHandler : ISubscriptionHandler<WatchNotes, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(WatchNotes subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        yield return 1;
    }
}

internal sealed class WithSecretHandler : IOperationHandler<WithSecret, Unit>
{
    public Task<Result<Unit>> HandleAsync(WithSecret operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>A tax id, written and read by its own converter: a contract carries it <c>[property: Secret]</c>.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(TaxIdJson))]
[ValueObject(typeof(string), Pattern = "^[0-9]{3}-?[0-9]{2}-?[0-9]{4}$")]
public readonly record struct TaxId
{
    private readonly string _digits;

    private TaxId(string digits) => _digits = digits;

    public static TaxId Parse(string text) => new(text.Replace("-", "", StringComparison.Ordinal));

    public string Digits() => _digits;
}

internal sealed class TaxIdJson : System.Text.Json.Serialization.JsonConverter<TaxId>
{
    public override TaxId Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        TaxId.Parse(reader.GetString()!);

    public override void Write(System.Text.Json.Utf8JsonWriter writer, TaxId value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Digits());
}

[Operation("probe.pull_credit", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PullCredit(string Tenant, [property: Secret] TaxId TaxId) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Takes the tax id in, and pulls the credit file in a job of its own.</summary>
[Operation("probe.pull_credit_later", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PullCreditLater(string Tenant, [property: Secret] TaxId TaxId) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class PullCreditHandler : IOperationHandler<PullCredit, Unit>
{
    public static System.Collections.Concurrent.ConcurrentDictionary<string, string> Read { get; } = new(StringComparer.Ordinal);

    public Task<Result<Unit>> HandleAsync(PullCredit operation, OperationContext context, CancellationToken ct)
    {
        Read[operation.Tenant] = operation.TaxId.Digits();
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class PullCreditLaterHandler(IJobs jobs) : IOperationHandler<PullCreditLater, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PullCreditLater operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new PullCredit(operation.Tenant, operation.TaxId), null, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}

/// <summary>A job kind of the app's own, inserted by hand: the app's role enqueues only Levee's envelopes, so Postgres refuses it.</summary>
[JobKind("probe_ping")]
public sealed record Ping(string Tenant) : IJobArgs;

internal sealed class PingWorker : IWorker<Ping>
{
    public Task WorkAsync(Job<Ping> job, CancellationToken cancellationToken) => Task.CompletedTask;
}

[Operation("probe.ping_later", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.refused"])]
public sealed record PingLater(string Tenant, bool Refuse) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class PingLaterHandler(IOxbowClient oxbow) : IOperationHandler<PingLater, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PingLater operation, OperationContext context, CancellationToken ct)
    {
        await oxbow.InsertAsync(new Ping(operation.Tenant), cancellationToken: ct);
        return operation.Refuse ? Error.Validation("probe.refused", "No.") : Unit.Value;
    }
}

/// <summary>Writes, flushes, then reads its own write back: what a query after an add needs.</summary>
[Operation("probe.flush_then_read", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record FlushThenRead(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class FlushThenReadHandler(INotes notes, IFlush flush) : IOperationHandler<FlushThenRead, int>
{
    public async Task<Result<int>> HandleAsync(FlushThenRead operation, OperationContext context, CancellationToken ct)
    {
        notes.Add(Note.Create(Guid.CreateVersion7(), operation.Tenant, Sample.Domain.NoteText.From("flushed").Value, context.Now));
        await flush.FlushAsync(ct);
        return (await notes.ListAsync(ct)).Count;
    }
}

/// <summary>Who a job runs as, looked up again: the app's own principal.</summary>
internal sealed class RestoreMembers : IJobPrincipals
{
    public static readonly System.Collections.Concurrent.ConcurrentBag<string> Restored = [];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Principal> Cached = new();

    public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct)
    {
        // A key's job runs as the job itself: its scope is the one Levee carried from the enqueue.
        if (job.Subject.StartsWith("key_", StringComparison.Ordinal))
        {
            return ValueTask.FromResult<Principal>(job);
        }
        // One object handed to every run, as a restore that caches by subject would.
        if (job.System && job.Subject == "cached")
        {
            return ValueTask.FromResult(Cached.GetOrAdd(job.Subject, _ => job));
        }
        // The platform's own work stays the platform's.
        if (job.System)
        {
            return ValueTask.FromResult<Principal>(job);
        }
        // A key whose lookup now finds it issued to another tenant.
        if (job.Subject.StartsWith("moved_", StringComparison.Ordinal))
        {
            return ValueTask.FromResult<Principal>(new ApiKey(job.Subject, "elsewhere"));
        }
        Restored.Add(job.Subject);
        return ValueTask.FromResult<Principal>(new Member(job.Subject, job.Subject[(job.Subject.IndexOf('@', StringComparison.Ordinal) + 1)..]));
    }
}

/// <summary>Writes a note in its caller's tenant: the key's, not anything the input says.</summary>
[Operation("probe.note_mine", "member", CallerScoped = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record NoteMine(Guid Id, string Text) : IOperation<Unit>;

/// <summary>The same, later, as a job.</summary>
[Operation("probe.note_mine_later", "member", CallerScoped = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record NoteMineLater(Guid Id, string Text) : IOperation<Unit>;

internal sealed class NoteMineHandler(INotes notes) : IOperationHandler<NoteMine, Unit>
{
    public Task<Result<Unit>> HandleAsync(NoteMine operation, OperationContext context, CancellationToken ct)
    {
        notes.Add(Note.Create(operation.Id, context.Scope.Key!, Sample.Domain.NoteText.From(operation.Text).Value, context.Now));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class NoteMineLaterHandler(IJobs jobs) : IOperationHandler<NoteMineLater, Unit>
{
    public async Task<Result<Unit>> HandleAsync(NoteMineLater operation, OperationContext context, CancellationToken ct)
    {
        var enqueued = await jobs.EnqueueAsync(new NoteMine(operation.Id, operation.Text), null, ct);
        return enqueued.IsSuccess ? Unit.Value : enqueued.Error;
    }
}

/// <summary>A vendor that says when to come back.</summary>
[Operation("probe.vendor_busy", "member", CallerScoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent, Errors = ["vendor.busy"])]
public sealed record VendorBusy : IOperation<Unit>;

[Operation("probe.vendor_busy_later", "member", CallerScoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record VendorBusyLater : IOperation<Unit>;

internal sealed class VendorBusyHandler : IOperationHandler<VendorBusy, Unit>
{
    public Task<Result<Unit>> HandleAsync(VendorBusy operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Error.Unavailable("vendor.busy", "Rate limited.", TimeSpan.FromMinutes(10)));
}

internal sealed class VendorBusyLaterHandler(IJobs jobs) : IOperationHandler<VendorBusyLater, Unit>
{
    public async Task<Result<Unit>> HandleAsync(VendorBusyLater operation, OperationContext context, CancellationToken ct)
    {
        var enqueued = await jobs.EnqueueAsync(new VendorBusy(), null, ct);
        return enqueued.IsSuccess ? Unit.Value : enqueued.Error;
    }
}

/// <summary>Raises a signal, then refuses if told to: the signal must go with it.</summary>
[Operation("probe.signal", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.refused"])]
public sealed record SignalProbe(string Tenant, string? Key, bool Refuse) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class SignalProbeHandler(IChangeSignals signals) : IOperationHandler<SignalProbe, Unit>
{
    public async Task<Result<Unit>> HandleAsync(SignalProbe operation, OperationContext context, CancellationToken ct)
    {
        await signals.RaiseAsync("notes.changed", operation.Key, ct);
        return operation.Refuse ? Error.Validation("probe.refused", "No.") : Unit.Value;
    }
}

/// <summary>Starts a process that writes a note in two steps, then refuses if told to: the process must go with it.</summary>
[Operation("probe.start_process", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.refused"])]
public sealed record StartNoteProcess(string Tenant, string Text, bool Refuse) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record NoteProcessInput(string Tenant, string Text);

internal sealed class StartNoteProcessHandler(IJobs jobs) : IOperationHandler<StartNoteProcess, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartNoteProcess operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new NoteProcessInput(operation.Tenant, operation.Text), null, ct);
        return operation.Refuse ? Error.Validation("probe.refused", "No.") : Unit.Value;
    }
}

/// <summary>Two steps with a snooze between: each run starts from the top and reads, through an operation, where it was.</summary>
internal sealed class NoteProcess : IProcess<NoteProcessInput>
{
    public async Task RunAsync(NoteProcessInput input, ProcessContext context, CancellationToken ct)
    {
        var done = (await context.SendAsync(new ListNotes(input.Tenant), ct)).Value.Count;
        if (done >= 2)
        {
            return;
        }
        var written = await context.SendAsync(new CreateNote(Guid.CreateVersion7(), input.Tenant, $"{input.Text} {done + 1}"), ct);
        if (!written.IsSuccess)
        {
            throw new InvalidOperationException(written.Error.Message);
        }
        if (done == 0)
        {
            context.Snooze(TimeSpan.FromMilliseconds(100));
        }
    }
}

/// <summary>Watches note changes in its tenant: "ready" once Levee listens, then each signal's key, "*" for a read-again.</summary>
[Operation("probe.watch_signals", "member")]
public sealed record WatchSignals(string Tenant) : ISubscription<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class WatchSignalsHandler(IChangeSignals signals) : ISubscriptionHandler<WatchSignals, string>
{
    public async IAsyncEnumerable<string> SubscribeAsync(WatchSignals subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var changes = await signals.WatchAsync("notes.changed", ct);
        yield return "ready";
        await foreach (var change in changes.WithCancellation(ct))
        {
            yield return change.Key ?? "*";
        }
    }
}

/// <summary>Starts, from one tenant's operation, a process that writes into another tenant.</summary>
[Operation("probe.start_stray_process", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartStrayProcess(string Tenant, string Target) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StartStrayProcessHandler(IJobs jobs) : IOperationHandler<StartStrayProcess, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartStrayProcess operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new StrayInput(operation.Target), new JobOptions(MaxAttempts: 1), ct);
        return Unit.Value;
    }
}

/// <summary>Starts, as the platform, a process that writes into a tenant.</summary>
[Operation("probe.start_platform_process", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record StartPlatformProcess(string Target) : IOperation<Unit>;

internal sealed class StartPlatformProcessHandler(IJobs jobs) : IOperationHandler<StartPlatformProcess, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartPlatformProcess operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new StrayInput(operation.Target), new JobOptions(MaxAttempts: 1), ct);
        return Unit.Value;
    }
}

public sealed record StrayInput(string Target);

internal sealed class StrayProcess : IProcess<StrayInput>
{
    public async Task RunAsync(StrayInput input, ProcessContext context, CancellationToken ct)
    {
        var written = await context.SendAsync(new CreateNote(Guid.CreateVersion7(), input.Target, "stray"), ct);
        if (!written.IsSuccess)
        {
            throw new InvalidOperationException($"{written.Error.Code}: {written.Error.Message}");
        }
    }
}

/// <summary>Snoozes before its first await, with one attempt: the snooze isn't a failure.</summary>
[Operation("probe.start_eager_snooze", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartEagerSnooze(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StartEagerSnoozeHandler(IJobs jobs) : IOperationHandler<StartEagerSnooze, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartEagerSnooze operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new EagerSnoozeInput(operation.Tenant), new JobOptions(MaxAttempts: 1), ct);
        return Unit.Value;
    }
}

public sealed record EagerSnoozeInput(string Tenant);

internal sealed class EagerSnoozeProcess : IProcess<EagerSnoozeInput>
{
    // A snooze isn't an attempt, so the process remembers it was here: a real one reads that from its own state.
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Snoozed = new();

    public Task RunAsync(EagerSnoozeInput input, ProcessContext context, CancellationToken ct)
    {
        if (Snoozed.TryAdd(input.Tenant, true))
        {
            context.Snooze(TimeSpan.FromMilliseconds(100));
        }
        return context.SendAsync(new CreateNote(Guid.CreateVersion7(), input.Tenant, "after snooze"), ct);
    }
}

/// <summary>Counts the notes its unit of work sees, in no one's scope.</summary>
[Operation("probe.count_unscoped", "anyone", Unscoped = true)]
public sealed record CountUnscoped : IOperation<int>;

/// <summary>Counts the notes its unit of work sees, across every scope.</summary>
[Operation("probe.count_platform", "operator", Platform = true)]
public sealed record CountPlatform : IOperation<int>;

internal sealed class CountUnscopedHandler(INotes notes) : IOperationHandler<CountUnscoped, int>
{
    public async Task<Result<int>> HandleAsync(CountUnscoped operation, OperationContext context, CancellationToken ct) => (await notes.ListAsync(ct)).Count;
}

internal sealed class CountPlatformHandler(INotes notes) : IOperationHandler<CountPlatform, int>
{
    public async Task<Result<int>> HandleAsync(CountPlatform operation, OperationContext context, CancellationToken ct) => (await notes.ListAsync(ct)).Count;
}

/// <summary>Starts, from one tenant's operation, a process that hands its principal to something holding the Dispatcher.</summary>
[Operation("probe.start_handed_process", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartHandedProcess(string Tenant, string Target, bool Hold = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StartHandedProcessHandler(IJobs jobs) : IOperationHandler<StartHandedProcess, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartHandedProcess operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new HandedInput(operation.Target, operation.Hold), new JobOptions(MaxAttempts: 1), ct);
        return Unit.Value;
    }
}

public sealed record HandedInput(string Target, bool Hold = false);

internal sealed class HandedProcess(Dispatcher dispatcher) : IProcess<HandedInput>
{
    /// <summary>Held runs wait here, already restored and confined, until a test lets them go.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> Gates = new();

    public async Task RunAsync(HandedInput input, ProcessContext context, CancellationToken ct)
    {
        if (input.Hold)
        {
            await Gates.GetOrAdd(input.Target, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(ct);
        }
        var written = await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), input.Target, "handed"), context.Principal, ct);
        if (!written.IsSuccess)
        {
            throw new InvalidOperationException($"{written.Error.Code}: {written.Error.Message}");
        }
    }
}

/// <summary>An operator's change to one tenant's rows, signalled with or without naming the tenant.</summary>
[Operation("probe.platform_signal", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformSignal(string? Tenant, string Key) : IOperation<Unit>;

internal sealed class PlatformSignalHandler(IChangeSignals signals) : IOperationHandler<PlatformSignal, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PlatformSignal operation, OperationContext context, CancellationToken ct)
    {
        await (operation.Tenant is { } tenant
            ? signals.RaiseAsync("notes.changed", operation.Key, tenant, ct)
            : signals.RaiseAsync("notes.changed", operation.Key, ct));
        return Unit.Value;
    }
}

/// <summary>
/// Takes its transaction's id with a write first, then waits to be let go before it edits a note: so it holds a lower id than
/// an edit that commits while it waits, and commits after it.
/// </summary>
[Operation("probe.edit_late", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record EditLate(Guid Id, string Tenant, string Text) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal static class EditLateGate
{
    public static TaskCompletionSource Reached { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static TaskCompletionSource Go { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class EditLateHandler(INotes notes, IFlush flush) : IOperationHandler<EditLate, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EditLate operation, OperationContext context, CancellationToken ct)
    {
        notes.Add(Note.Create(context.NewId(), operation.Tenant, Sample.Domain.NoteText.From("first").Value, context.Now));
        await flush.FlushAsync(ct);
        EditLateGate.Reached.SetResult();
        await EditLateGate.Go.Task.WaitAsync(ct);
        var note = await notes.FindAsync(operation.Id, ct);
        note!.Edit(Sample.Domain.NoteText.From(operation.Text).Value);
        await flush.FlushAsync(ct);
        return Unit.Value;
    }
}

[Operation("review.ping", "platform", Platform = true)]
public sealed record ReviewPing : IOperation<string>;

internal sealed class ReviewPingHandler : IOperationHandler<ReviewPing, string>
{
    public Task<Result<string>> HandleAsync(ReviewPing operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<string>>("ok");
}

[Operation("review.emit_platform", "platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record EmitPlatformReview : IOperation<Unit>;

[Operation("review.emit_unscoped", "platform", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record EmitUnscopedReview : IOperation<Unit>;

internal sealed class EmitPlatformReviewHandler(IChangeSignals signals) : IOperationHandler<EmitPlatformReview, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EmitPlatformReview operation, OperationContext context, CancellationToken ct)
    {
        await signals.RaiseAsync("review.changed", "version", "review-tenant", ct);
        return Unit.Value;
    }
}

internal sealed class EmitUnscopedReviewHandler(IChangeSignals signals) : IOperationHandler<EmitUnscopedReview, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EmitUnscopedReview operation, OperationContext context, CancellationToken ct)
    {
        await signals.RaiseAsync("review.changed", "version", ct);
        return Unit.Value;
    }
}

[Operation("review.observe", "platform", Platform = true)]
public sealed record ObserveReview : ISubscription<ChangeSignal>;

internal sealed class ObserveReviewHandler(IChangeSignals signals) : ISubscriptionHandler<ObserveReview, ChangeSignal>
{
    public async IAsyncEnumerable<ChangeSignal> SubscribeAsync(ObserveReview subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var watch = await signals.WatchAsync("review.changed", ct);
        yield return new ChangeSignal("ready", null, null);
        await foreach (var signal in watch.WithCancellation(ct))
        {
            yield return signal;
        }
    }
}
