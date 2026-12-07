using Levee;

namespace Examples.Contracts;

/// <summary>A plan's estimate: its cost, whether it was the quick one, and whether it's still of the plan's inputs.</summary>
public sealed record EstimateView(decimal Cost, bool Quick, bool Stale);

[Operation("plans.revise", "member", Summary = "Changes a plan's rate and budget, and answers its estimate at once.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["plan.missing"])]
public sealed record RevisePlan(Guid Plan, string Tenant, decimal Rate, decimal Budget) : IOperation<EstimateView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("plans.estimate", "member", Summary = "A plan's latest estimate, marked stale if it's no longer of the plan's inputs.",
    Errors = ["plan.missing", "estimate.none"])]
public sealed record CurrentEstimate(Guid Plan, string Tenant) : IOperation<EstimateView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
