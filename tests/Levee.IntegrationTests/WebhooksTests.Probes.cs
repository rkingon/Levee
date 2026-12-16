using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A context with no table of its own and no sealed column: webhooks' endpoints and secrets are the module's, sealed by it.</summary>
internal sealed class HooksDb(DbContextOptions<HooksDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit();
}

[Operation("hooks_probe.subscribe", "member", Summary = "Subscribes an endpoint.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record SubscribeHook(Guid Endpoint, string Tenant, [property: Secret] string Url, IReadOnlyList<string> Events) : IOperation<HookSubscribed>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record HookSubscribed(Guid Endpoint, [property: Secret] string Secret);

/// <summary>A tenant's write: tracks its declared event when asked, and fails after it when asked, so its transaction rolls back.</summary>
[Operation("hooks_probe.note", "member", Summary = "Notes a line.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NoteHook(Guid Id, string Tenant, string Body, bool Track = false, bool Fail = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[ProductEvent("Hook Noted")]
public sealed record HookNoted(string Body);

[ProductEvent("Hook Renamed")]
[Operation("hooks_probe.renamed", "member", Summary = "A write published under a name of its own.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RenamedHookWrite(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("hooks_probe.internal", "member", Summary = "An internal write.", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record InternalHookWrite(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("hooks_probe.count", "member", Summary = "A read.")]
public sealed record CountHooks(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("hooks_probe.deliver", "webhooks", Summary = "Sends one recorded event.", Internal = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record DeliverHookEvent(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

/// <summary>A delivery whose handler swallows what the endpoint answered.</summary>
[Operation("hooks_probe.deliver_quietly", "webhooks", Summary = "Sends one recorded event, answering success whatever.", Internal = true, Effects = Effects.External,
    Idempotency = Idempotency.Idempotent)]
public sealed record DeliverHookQuietly(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

/// <summary>A delivery whose handler never sends.</summary>
[Operation("hooks_probe.deliver_nothing", "webhooks", Summary = "Sends nothing.", Internal = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record DeliverNothing(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

[Operation("hooks_probe.rotate", "member", Summary = "Rotates an endpoint's secret.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record RotateHook(Guid Endpoint, string Tenant) : IOperation<HookRotated?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record HookRotated([property: Secret] string Secret);

[Operation("hooks_probe.turn_on", "member", Summary = "Turns an endpoint on.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record TurnHookOn(Guid Endpoint, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("hooks_probe.unsubscribe", "member", Summary = "Unsubscribes an endpoint.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record UnsubscribeHook(Guid Endpoint, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Internal, so no tenant subscribes to it: External alone, it runs writable for Levee's records and declares no write.
[Operation("hooks_probe.unsubscribe_outside", "member", Summary = "Unsubscribes an endpoint, declaring only a vendor's effect.", Internal = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record UnsubscribeHookOutside(Guid Endpoint, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("hooks_probe.replay", "member", Summary = "Replays a delivery.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReplayHook(Guid Delivery, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("hooks_probe.list", "member", Summary = "The tenant's endpoints.")]
public sealed record ListHooks(string Tenant) : IOperation<IReadOnlyList<HookView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record HookView(Guid Id, string Origin, IReadOnlyList<string> Events, DateTimeOffset? OffAt, string? OffReason);

[Operation("hooks_probe.deliveries", "member", Summary = "An endpoint's deliveries.")]
public sealed record ListHookDeliveries(Guid Endpoint, string Tenant) : IOperation<IReadOnlyList<HookDeliveryView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record HookDeliveryView(Guid Id, string Event, string Message, string State, int Attempts, string? LastOutcome);

internal sealed class SubscribeHookHandler(IWebhooks webhooks) : IOperationHandler<SubscribeHook, HookSubscribed>
{
    public async Task<Result<HookSubscribed>> HandleAsync(SubscribeHook operation, OperationContext context, CancellationToken ct)
    {
        var subscribed = await webhooks.SubscribeAsync(operation.Endpoint, operation.Url, operation.Events, ct);
        return subscribed.IsSuccess ? new HookSubscribed(subscribed.Value.Id, subscribed.Value.Secret) : subscribed.Error;
    }
}

internal sealed class NoteHookHandler : IOperationHandler<NoteHook, Unit>
{
    public Task<Result<Unit>> HandleAsync(NoteHook operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Track)
        {
            context.Track(new HookNoted(operation.Body));
        }
        return Task.FromResult<Result<Unit>>(operation.Fail ? Error.Validation(LeveeErrors.InvalidInput, "Asked to fail.") : Unit.Value);
    }
}

internal sealed class RenamedHookWriteHandler : IOperationHandler<RenamedHookWrite, Unit>
{
    public Task<Result<Unit>> HandleAsync(RenamedHookWrite operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class InternalHookWriteHandler : IOperationHandler<InternalHookWrite, Unit>
{
    public Task<Result<Unit>> HandleAsync(InternalHookWrite operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class CountHooksHandler : IOperationHandler<CountHooks, int>
{
    public Task<Result<int>> HandleAsync(CountHooks operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(0);
}

internal sealed class DeliverHookEventHandler(IWebhooks webhooks) : IOperationHandler<DeliverHookEvent, Unit>
{
    public Task<Result<Unit>> HandleAsync(DeliverHookEvent operation, OperationContext context, CancellationToken ct) => webhooks.SendAsync(operation.Delivery, ct);
}

internal sealed class DeliverHookQuietlyHandler(IWebhooks webhooks) : IOperationHandler<DeliverHookQuietly, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DeliverHookQuietly operation, OperationContext context, CancellationToken ct)
    {
        _ = await webhooks.SendAsync(operation.Delivery, ct);
        return Unit.Value;
    }
}

internal sealed class DeliverNothingHandler : IOperationHandler<DeliverNothing, Unit>
{
    public Task<Result<Unit>> HandleAsync(DeliverNothing operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class RotateHookHandler(IWebhooks webhooks) : IOperationHandler<RotateHook, HookRotated?>
{
    public async Task<Result<HookRotated?>> HandleAsync(RotateHook operation, OperationContext context, CancellationToken ct) =>
        await webhooks.RotateSecretAsync(operation.Endpoint, ct) is { } issued ? new HookRotated(issued.Secret) : Result<HookRotated?>.Success(null);
}

internal sealed class TurnHookOnHandler(IWebhooks webhooks) : IOperationHandler<TurnHookOn, bool>
{
    public async Task<Result<bool>> HandleAsync(TurnHookOn operation, OperationContext context, CancellationToken ct) => await webhooks.TurnOnAsync(operation.Endpoint, ct);
}

internal sealed class UnsubscribeHookHandler(IWebhooks webhooks) : IOperationHandler<UnsubscribeHook, bool>
{
    public async Task<Result<bool>> HandleAsync(UnsubscribeHook operation, OperationContext context, CancellationToken ct) =>
        await webhooks.UnsubscribeAsync(operation.Endpoint, ct);
}

internal sealed class UnsubscribeHookOutsideHandler(IWebhooks webhooks) : IOperationHandler<UnsubscribeHookOutside, bool>
{
    public async Task<Result<bool>> HandleAsync(UnsubscribeHookOutside operation, OperationContext context, CancellationToken ct) =>
        await webhooks.UnsubscribeAsync(operation.Endpoint, ct);
}

internal sealed class ReplayHookHandler(IWebhooks webhooks) : IOperationHandler<ReplayHook, bool>
{
    public async Task<Result<bool>> HandleAsync(ReplayHook operation, OperationContext context, CancellationToken ct) => await webhooks.ReplayAsync(operation.Delivery, ct);
}

internal sealed class ListHooksHandler(IWebhooks webhooks) : IOperationHandler<ListHooks, IReadOnlyList<HookView>>
{
    public async Task<Result<IReadOnlyList<HookView>>> HandleAsync(ListHooks operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<HookView>>.Success([.. (await webhooks.ListAsync(ct)).Select(e => new HookView(e.Id, e.Origin, e.Events, e.OffAt, e.OffReason))]);
}

internal sealed class ListHookDeliveriesHandler(IWebhooks webhooks) : IOperationHandler<ListHookDeliveries, IReadOnlyList<HookDeliveryView>>
{
    public async Task<Result<IReadOnlyList<HookDeliveryView>>> HandleAsync(ListHookDeliveries operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<HookDeliveryView>>.Success([.. (await webhooks.DeliveriesAsync(operation.Endpoint, ct))
            .Select(d => new HookDeliveryView(d.Id, d.Event, d.Message, d.State.ToString(), d.Attempts, d.LastOutcome))]);
}

[Operation("hooks_probe.platform", "staff", Summary = "A write of the platform's.", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformHookWrite(string Body) : IOperation<Unit>;

[Operation("hooks_probe.unscoped", "member", Summary = "A write in no one's scope.", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record UnscopedHookWrite(string Body) : IOperation<Unit>;

[Operation("hooks_probe.every_holder", "member", Summary = "A write reaching every holder's rows.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Holders = Holders.Any)]
public sealed record EveryHolderHookWrite(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("hooks_probe.parent", "member", Summary = "A write at a parent's level.", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ParentHookWrite(string Organization) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

/// <summary>Runs in its caller's scope and only acts outside the platform: still audited, so still the tenant's to be sent.</summary>
[Operation("hooks_probe.called", "member", Summary = "Calls a vendor in its caller's scope.", CallerScoped = true, Effects = Effects.External,
    Idempotency = Idempotency.Idempotent)]
public sealed record CalledHook(string Body) : IOperation<Unit>;

/// <summary>A delivery whose handler, on the call <see cref="HookGate"/> holds, waits after its send has been answered and before its attempt is recorded.</summary>
[Operation("hooks_probe.deliver_gated", "webhooks", Summary = "Sends one recorded event, held open once.", Internal = true, Effects = Effects.External,
    Idempotency = Idempotency.Idempotent)]
public sealed record DeliverHookGated(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

/// <summary>A delivery made held to a holder of the scope, which a webhook never is.</summary>
[Operation("hooks_probe.deliver_held", "webhooks", Summary = "Sends one recorded event as a holder.", Internal = true, Effects = Effects.External,
    Idempotency = Idempotency.Idempotent)]
public sealed record DeliverHookHeld(Guid Delivery, string Scope, string? Holder) : IOperation<Unit>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Scope;

    string? IHeldOperation.HolderKey => Holder;
}

[Operation("hooks_probe.deliver_every_holder", "webhooks", Summary = "Sends one recorded event reaching every holder.", Internal = true, Effects = Effects.External,
    Idempotency = Idempotency.Idempotent, Holders = Holders.Any)]
public sealed record DeliverHookEveryHolder(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

/// <summary>Holds the <see cref="DeliverHookGated"/> call it's set for, until the test lets it go.</summary>
internal static class HookGate
{
    private static int _calls;
    private static int _at;

    /// <summary>How long a test waits for the held call: a worker that faults before it fails the test rather than hanging it.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public static TaskCompletionSource Entered { get; private set; } = new();

    public static TaskCompletionSource Released { get; private set; } = new();

    public static void HoldCall(int at)
    {
        _calls = 0;
        _at = at;
        Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public static async Task PassAsync(CancellationToken ct)
    {
        if (Interlocked.Increment(ref _calls) == _at)
        {
            Entered.TrySetResult();
            await Released.Task.WaitAsync(ct);
        }
    }
}

internal sealed class PlatformHookWriteHandler : IOperationHandler<PlatformHookWrite, Unit>
{
    public Task<Result<Unit>> HandleAsync(PlatformHookWrite operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class UnscopedHookWriteHandler : IOperationHandler<UnscopedHookWrite, Unit>
{
    public Task<Result<Unit>> HandleAsync(UnscopedHookWrite operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class EveryHolderHookWriteHandler : IOperationHandler<EveryHolderHookWrite, Unit>
{
    public Task<Result<Unit>> HandleAsync(EveryHolderHookWrite operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class ParentHookWriteHandler : IOperationHandler<ParentHookWrite, Unit>
{
    public Task<Result<Unit>> HandleAsync(ParentHookWrite operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class CalledHookHandler : IOperationHandler<CalledHook, Unit>
{
    public Task<Result<Unit>> HandleAsync(CalledHook operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class DeliverHookGatedHandler(IWebhooks webhooks) : IOperationHandler<DeliverHookGated, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DeliverHookGated operation, OperationContext context, CancellationToken ct)
    {
        var sent = await webhooks.SendAsync(operation.Delivery, ct);
        await HookGate.PassAsync(ct);
        return sent;
    }
}

internal sealed class DeliverHookHeldHandler(IWebhooks webhooks) : IOperationHandler<DeliverHookHeld, Unit>
{
    public static int Entered;

    public Task<Result<Unit>> HandleAsync(DeliverHookHeld operation, OperationContext context, CancellationToken ct)
    {
        Interlocked.Increment(ref Entered);
        return webhooks.SendAsync(operation.Delivery, ct);
    }
}

internal sealed class DeliverHookEveryHolderHandler(IWebhooks webhooks) : IOperationHandler<DeliverHookEveryHolder, Unit>
{
    public Task<Result<Unit>> HandleAsync(DeliverHookEveryHolder operation, OperationContext context, CancellationToken ct) => webhooks.SendAsync(operation.Delivery, ct);
}
