using Levee;

namespace Examples.Contracts;

[Operation("plans.get", "member", Summary = "The tenant's plan.")]
public sealed record GetPlan(string Tenant) : IOperation<PlanView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("plans.change", "member", Summary = "Moves the tenant to another plan.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChangePlan(string Tenant, string Plan) : IOperation<PlanView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("plans.grant", "platform-admin", Summary = "An operator moves a tenant to another plan.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record GrantPlan(string Tenant, string Plan) : IOperation<PlanView>;

[Operation("homes.median", "member", Summary = "The median home price in an area, by the first three digits of its zip code.")]
public sealed record MedianHomePrice(string Tenant, string Area) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record PlanView(string Plan, int Seats);
