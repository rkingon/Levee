using Levee;

namespace Examples.Contracts;

// begin-snippet: webhooks-subscribe-contract
// A member points one of the tenant's endpoints at the events it wants: its id the caller's, so the write is never two
// endpoints; its URL a credential, kept out of the audit; its secret answered once.
[Operation("hooks.subscribe", "member", Summary = "Subscribes an endpoint of the tenant's to the platform's events.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts, Errors = [LeveeErrors.ProviderEndpointRefused, LeveeErrors.WebhookEventUnknown])]
public sealed record SubscribeEndpoint(Guid Endpoint, string Tenant, [property: Secret] string Url, IReadOnlyList<string> Events)
    : IOperation<SubscribedEndpoint>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record SubscribedEndpoint(Guid Endpoint, [property: Secret] string Secret); // whsec_..., answered this once
// end-snippet

// begin-snippet: webhooks-deliver-contract
// Each delivery Levee recorded, sent by Levee's job as the platform in the scope it was recorded in: internal, so no caller of
// the app's sends it, and it writes nothing.
[Operation("hooks.deliver", "webhooks", Summary = "Sends one recorded event to its endpoint.", Internal = true, Effects = Effects.External,
    Idempotency = Idempotency.Idempotent)]
public sealed record DeliverEvent(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}
// end-snippet

// begin-snippet: webhooks-manage-contract
[Operation("hooks.list", "member", Summary = "The tenant's endpoints, each with what it's sent and whether it's off.")]
public sealed record ListEndpoints(string Tenant) : IOperation<IReadOnlyList<EndpointView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Turned off by Levee after failing too often in a row; on again by the tenant, once it's fixed.
[Operation("hooks.turn_on", "member", Summary = "Turns an endpoint back on.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record TurnEndpointOn(Guid Endpoint, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Both secrets sign while the tenant moves to the new one.
[Operation("hooks.rotate", "member", Summary = "Issues an endpoint a new signing secret.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record RotateEndpointSecret(Guid Endpoint, string Tenant) : IOperation<RotatedSecret?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record RotatedSecret([property: Secret] string Secret);

[Operation("hooks.deliveries", "member", Summary = "What was sent to an endpoint, the latest first, and how each went.")]
public sealed record ListDeliveries(Guid Endpoint, string Tenant) : IOperation<IReadOnlyList<DeliveryView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The same event, under the same webhook-id, as it was recorded.
[Operation("hooks.replay", "member", Summary = "Sends a delivery again.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReplayDelivery(Guid Delivery, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("hooks.unsubscribe", "member", Summary = "Unsubscribes an endpoint: nothing written from now on is sent to it.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record UnsubscribeEndpoint(Guid Endpoint, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

public sealed record EndpointView(Guid Id, string Origin, IReadOnlyList<string> Events, DateTimeOffset? OffAt, string? OffReason);

public sealed record DeliveryView(Guid Id, string Event, string Message, DateTimeOffset RecordedAt, string State, int Attempts, string? LastOutcome);
