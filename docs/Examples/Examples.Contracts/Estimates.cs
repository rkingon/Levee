using Levee;

namespace Examples.Contracts;

/// <summary>A campaign's estimate: its cost, whether it was the quick one, and whether it's still of the campaign's inputs.</summary>
public sealed record EstimateView(decimal Cost, bool Quick, bool Stale);

[Operation("campaigns.revise", "member", Summary = "Changes a campaign's rate and allowance, and answers its estimate at once.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["campaign.missing"])]
public sealed record ReviseCampaign(Guid Campaign, string Tenant, decimal Rate, decimal Allowance) : IOperation<EstimateView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("campaigns.estimate", "member", Summary = "A campaign's latest estimate, marked stale if it's no longer of the campaign's inputs.",
    Errors = ["campaign.missing", "estimate.none"])]
public sealed record CurrentEstimate(Guid Campaign, string Tenant) : IOperation<EstimateView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
