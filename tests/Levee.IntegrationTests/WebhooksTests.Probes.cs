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
