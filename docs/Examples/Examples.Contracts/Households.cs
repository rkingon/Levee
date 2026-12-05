using Examples.Kernel;
using Levee;

namespace Examples.Contracts;

public sealed record HouseholdView(Guid Id, decimal MonthlySavings, decimal Savings, int InputsVersion, uint Version);

[Operation("households.read", "member", Summary = "A household's inputs, with its version.", Internal = true, Errors = ["household.missing"])]
public sealed record ReadHousehold(Guid Household, string Tenant) : IOperation<HouseholdView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: derived-publish
// Computed from the household as it was read: held to that version, so a slower forecast from older inputs never lands
// over a newer one. Its fingerprint is the app's, stamped on the row.
[Operation("households.publish_forecast", "member", Summary = "Appends a household's forecast, as of the version read.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PublishForecast(Guid Household, string Tenant, uint Version, int InputsVersion, int Engine, int Policy, decimal InTenYears)
    : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<HouseholdId>
{
    string IScopedOperation.ScopeKey => Tenant;

    HouseholdId IReadVersionedOperation<HouseholdId>.ReadRootId => new(Household);

    uint IReadVersionedOperation<HouseholdId>.ReadVersion => Version;
}
// end-snippet

[Operation("households.start_backfill", "system", Summary = "Recomputes every household's forecast that isn't the current engine's and policy's.",
    Internal = true, Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartForecastBackfill : IOperation<Unit>;

// begin-snippet: backfill-page-operation
// One page of the walk: what it read past the cursor, queued. Its answer is the app's record, recorded as the step's result.
[Operation("households.queue_stale_forecasts", "system", Summary = "Queues the recompute of a page of households whose forecast isn't current.",
    Internal = true, Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record QueueStaleForecasts(Guid After, int Engine, int Policy) : IOperation<ForecastsQueued>;

public sealed record ForecastsQueued(int Queued, Guid Next, bool Done) : IPageQueued<Guid>;
// end-snippet
