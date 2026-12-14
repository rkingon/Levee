using Levee;

namespace WebSample.Contracts;

[Operation("things.connect", "member", Summary = "Starts connecting the tenant's account at a vendor.", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record ConnectThing(string Tenant) : IOperation<OAuthConsentRequest>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("things.consent", "member", Summary = "Finishes connecting the tenant's account at a vendor.", Effects = Effects.Write | Effects.External,
    Idempotency = Idempotency.Idempotent)]
public sealed record ConsentThing(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Callback.Scope;
}
