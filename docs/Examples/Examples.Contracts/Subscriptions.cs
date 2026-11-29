using Levee;

namespace Examples.Contracts;

[Operation("subscriptions.renew", "member", Summary = "Starts a subscription's next billing period and charges for it.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts, Errors = ["subscriptions.unknown"])]
public sealed record RenewSubscription(Guid Subscription, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("subscriptions.charge", "system", Summary = "Charges a subscription for one billing period.", Effects = Effects.Write | Effects.External,
    Idempotency = Idempotency.Idempotent, Internal = true, CallerScoped = true)]
public sealed record ChargeSubscription(Guid Subscription, decimal Amount, string SendId) : IOperation<Unit>;
