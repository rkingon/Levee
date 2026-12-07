using Levee;

namespace Examples.Contracts;

// begin-snippet: endpoint-intake-contract
// The tenant's endpoint, taken in once: a catch-hook's URL is itself a credential, so it's written, never answered back, kept out
// of the audit, and its path and query sealed where it's kept.
[Operation("webhooks.point", "member", Summary = "Points the tenant's webhook at its endpoint, signed by the secret it was issued.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = [LeveeErrors.ProviderEndpointRefused])]
public sealed record PointWebhook(Guid Webhook, string Tenant, [property: Secret] string Url, [property: Secret] string Secret)
    : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: endpoint-send-contract
// One event sent to the tenant's endpoint: its send id made where the platform decided to send, so every retry and rerun is one
// delivery the tenant deduplicates on.
[Operation("webhooks.send", "member", Summary = "Sends one event to the tenant's webhook.", Internal = true,
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Errors = ["webhooks.unknown"])]
public sealed record SendWebhook(Guid Webhook, string Tenant, string SendId, string Kind) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet
