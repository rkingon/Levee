using Levee;

namespace Examples.Contracts;

[Operation("subscriptions.renew", "member", Summary = "Pays a subscription's billing period, named by its month (2026-11), and charges for it once.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["subscriptions.unknown", "subscriptions.period_ahead"])]
public sealed record RenewSubscription(Guid Subscription, string Tenant, string Period) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("subscriptions.charge", "system", Summary = "Charges a subscription for one billing period.", Effects = Effects.Write | Effects.External,
    Idempotency = Idempotency.Idempotent, Internal = true, CallerScoped = true)]
public sealed record ChargeSubscription(Guid Subscription, decimal Amount, string SendId) : IOperation<Unit>;
