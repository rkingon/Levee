using Examples.Kernel;
using Levee;

namespace Examples.Contracts;

/// <summary>A campaign's inputs, with its version and their fingerprint as it was read.</summary>
public sealed record CampaignView(Guid Id, decimal Rate, decimal Allowance, uint Version, string Inputs);

[Operation("campaigns.read", "member", Summary = "A campaign's inputs, with its version and their fingerprint.", Internal = true, Errors = ["campaign.missing"])]
public sealed record ReadCampaign(Guid Campaign, string Tenant) : IOperation<CampaignView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: derived-publish
// Computed from the campaign's inputs as they were read: held to them, so a slower estimate of older inputs never lands over a
// newer one, and a write of the campaign that changes none of them (a rename) doesn't make it stale.
[Operation("campaigns.publish_estimate", "member", Summary = "Appends a campaign's estimate, as of the inputs read.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PublishEstimate(Guid Campaign, string Tenant, uint Version, string Inputs, int Engine, int Policy, decimal Cost)
    : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<CampaignId>
{
    string IScopedOperation.ScopeKey => Tenant;

    CampaignId IReadVersionedOperation<CampaignId>.ReadRootId => new(Campaign);

    uint IReadVersionedOperation<CampaignId>.ReadVersion => Version;

    string? IReadVersionedOperation<CampaignId>.ReadInputs => Inputs;
}
// end-snippet

[Operation("campaigns.start_backfill", "system", Summary = "Recomputes every campaign's estimate that isn't the current engine's and policy's.",
    Internal = true, Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartEstimateBackfill : IOperation<Unit>;

// begin-snippet: backfill-page-operation
// One page of the walk: what it read past the cursor, queued. Its answer is the app's record, recorded as the step's result.
[Operation("campaigns.queue_stale_estimates", "system", Summary = "Queues the recompute of a page of campaigns whose estimate isn't current.",
    Internal = true, Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record QueueStaleEstimates(Guid After, int Engine, int Policy) : IOperation<EstimatesQueued>;

public sealed record EstimatesQueued(int Queued, Guid Next, bool Done) : IPageQueued<Guid>;
// end-snippet
