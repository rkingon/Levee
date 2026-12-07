using Examples.Kernel;
using Levee;

namespace Examples.Contracts;

/// <summary>A plan's inputs, with its version and their fingerprint as it was read.</summary>
public sealed record PlanView(Guid Id, decimal Rate, decimal Budget, uint Version, string Inputs);

[Operation("plans.read", "member", Summary = "A plan's inputs, with its version and their fingerprint.", Internal = true, Errors = ["plan.missing"])]
public sealed record ReadPlan(Guid Plan, string Tenant) : IOperation<PlanView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: derived-publish
// Computed from the plan's inputs as they were read: held to them, so a slower estimate of older inputs never lands over a
// newer one, and a write of the plan that changes none of them (a rename) doesn't make it stale.
[Operation("plans.publish_estimate", "member", Summary = "Appends a plan's estimate, as of the inputs read.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PublishEstimate(Guid Plan, string Tenant, uint Version, string Inputs, int Engine, int Policy, decimal Cost)
    : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<PlanId>
{
    string IScopedOperation.ScopeKey => Tenant;

    PlanId IReadVersionedOperation<PlanId>.ReadRootId => new(Plan);

    uint IReadVersionedOperation<PlanId>.ReadVersion => Version;

    string? IReadVersionedOperation<PlanId>.ReadInputs => Inputs;
}
// end-snippet

[Operation("plans.start_backfill", "system", Summary = "Recomputes every plan's estimate that isn't the current engine's and policy's.",
    Internal = true, Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartEstimateBackfill : IOperation<Unit>;

// begin-snippet: backfill-page-operation
// One page of the walk: what it read past the cursor, queued. Its answer is the app's record, recorded as the step's result.
[Operation("plans.queue_stale_estimates", "system", Summary = "Queues the recompute of a page of plans whose estimate isn't current.",
    Internal = true, Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record QueueStaleEstimates(Guid After, int Engine, int Policy) : IOperation<EstimatesQueued>;

public sealed record EstimatesQueued(int Queued, Guid Next, bool Done) : IPageQueued<Guid>;
// end-snippet
