[assembly: Levee.AccessWord("levee.deliveries.read", "See every vendor delivery received and every webhook sent to a tenant, and how each went")]
[assembly: Levee.AccessWord("levee.deliveries.write", "Replay a vendor's delivery or a tenant's webhook, each call approved by a person")]

namespace Levee.Admin;

/// <summary>Every vendor's received deliveries, newest first: each one's binding and how it ended, never its payload or key.</summary>
[LeveeModuleOperation("inbound")]
[Operation("levee.inbound.list", "levee.deliveries.read", Summary = "The deliveries vendors sent, newest first: whose each is and how it ended.", Platform = true)]
public sealed record ListInboundDeliveries(string? Source = null, string? Scope = null, InboundState? State = null, string? Before = null, int Take = 50)
    : IOperation<AdminInboundDeliveriesPage>;

/// <summary>Processes a vendor's delivery that didn't process again, by its source, within the source's window, under the binding it was accepted with.</summary>
[LeveeModuleOperation("inbound")]
[Operation("levee.inbound.replay", "levee.deliveries.write", Summary = "Processes a vendor's delivery that didn't process again.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true)]
public sealed record ReplayInboundDelivery(Guid Delivery, string Source) : IOperation<InboundReplayOutcome>;

/// <summary>Every tenant's outbound webhook deliveries, newest first: each by its endpoint's origin, never its body.</summary>
[LeveeModuleOperation("webhooks")]
[Operation("levee.webhooks.list", "levee.deliveries.read", Summary = "The webhooks sent to tenants' endpoints, newest first, and how each went.", Platform = true)]
public sealed record ListWebhookDeliveries(string? Scope = null, Guid? Endpoint = null, WebhookDeliveryState? State = null, string? Before = null, int Take = 50)
    : IOperation<AdminWebhookDeliveriesPage>;

/// <summary>Sends a tenant's webhook delivery again, named with its tenant, as the tenant's own replay does.</summary>
[LeveeModuleOperation("webhooks")]
[Operation("levee.webhooks.replay", "levee.deliveries.write", Summary = "Sends a tenant's webhook again, under the same webhook-id.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true)]
public sealed record ReplayWebhookDelivery(string Scope, Guid Delivery) : IOperation<WebhookReplayOutcome>;

public sealed record AdminInboundDeliveriesPage(IReadOnlyList<AdminInboundDelivery> Deliveries, string? Next);

/// <summary>A vendor's delivery as staff see it: whose it is and how it ended, never its payload, its vendor's key or a hook's word.</summary>
public sealed record AdminInboundDelivery(Guid Id, string Source, string? Connection, AdminInboundKey KeyKind, InboundState State, string? Code, int Attempts,
    int MaxAttempts, AdminInboundVia Via, DateTimeOffset ReceivedAt, DateTimeOffset LastReceivedAt, DateTimeOffset? SettledAt, int Reopened, string? Scope,
    string? Parent, string? Partition, string? Holder, string? HandedTo, bool Replayable, DateTimeOffset? ReplayableUntil);

public enum AdminInboundKey
{
    Vendor,
    BodyHash,
}

public enum AdminInboundVia
{
    Webhook,
    Poll,
    Socket,
}

public enum InboundReplayOutcome
{
    NotFound,
    Replayed,
    Unfinished,
    Processed,
    Expired,
    UnknownSource,
}

public sealed record AdminWebhookDeliveriesPage(IReadOnlyList<AdminWebhookDelivery> Deliveries, string? Next);

/// <summary>A tenant's outbound delivery as staff see it: its endpoint by origin, never its body, path or a secret.</summary>
public sealed record AdminWebhookDelivery(Guid Id, Guid Endpoint, string? Origin, string Scope, string? Message, string? Event, DateTimeOffset RecordedAt,
    WebhookDeliveryState State, int Attempts, DateTimeOffset? NextAttemptAt, string? LastOutcome, DateTimeOffset? SentAt, bool ReplayPending, bool EndpointOff,
    bool EndpointRetired);

public enum WebhookReplayOutcome
{
    NotFound,
    Replayed,
    HeldOff,
    Retired,
}
