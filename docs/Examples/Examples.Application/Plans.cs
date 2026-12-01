using Examples.Contracts;
using Levee;

namespace Examples.Application;

[Port]
public interface IPlans
{
    Task<PlanView> FindAsync(string tenant, CancellationToken ct);

    Task<PlanView> ChangeAsync(string tenant, string plan, CancellationToken ct);
}

// begin-snippet: cache-keys
// The plan depends on its tenant alone, and the tenant is the scope Levee adds to every key: nothing else to name.
internal sealed record PlanOf : ICacheKey<PlanView>;

// A vendor's answer no tenant owns, so every scope shares it: declared, never the default.
[CacheKey(Shared = true, ExpirySeconds = 3600)]
internal sealed record MedianPriceOf(Zip3 Area) : ICacheKey<HomePrice>;
// end-snippet

// begin-snippet: cache-read
internal sealed class GetPlanHandler(IPlans plans, ICache cache) : IOperationHandler<GetPlan, PlanView>
{
    // The tenant's own entry: another tenant's read of PlanOf is its own, made from its own rows.
    public async Task<Result<PlanView>> HandleAsync(GetPlan operation, OperationContext context, CancellationToken ct) =>
        await cache.GetOrCreateAsync(new PlanOf(), c => plans.FindAsync(operation.Tenant, c), ct);
}
// end-snippet

// begin-snippet: cache-invalidate
internal sealed class ChangePlanHandler(IPlans plans, ICache cache) : IOperationHandler<ChangePlan, PlanView>
{
    public async Task<Result<PlanView>> HandleAsync(ChangePlan operation, OperationContext context, CancellationToken ct)
    {
        var changed = await plans.ChangeAsync(operation.Tenant, operation.Plan, ct);
        // Dropped once this commits, before its caller is answered; never if it rolls back.
        cache.Invalidate(new PlanOf());
        return changed;
    }
}
// end-snippet

// begin-snippet: cache-platform
internal sealed class GrantPlanHandler(IPlans plans, ICache cache) : IOperationHandler<GrantPlan, PlanView>
{
    public async Task<Result<PlanView>> HandleAsync(GrantPlan operation, OperationContext context, CancellationToken ct)
    {
        var changed = await plans.ChangeAsync(operation.Tenant, operation.Plan, ct);
        // Across every scope, so it names the one whose entry it changed.
        cache.Invalidate(new PlanOf(), inScope: operation.Tenant);
        return changed;
    }
}
// end-snippet

// begin-snippet: cache-shared
internal sealed class MedianHomePriceHandler(IHomePrices prices, ICache cache) : IOperationHandler<MedianHomePrice, decimal>
{
    public async Task<Result<decimal>> HandleAsync(MedianHomePrice operation, OperationContext context, CancellationToken ct)
    {
        var area = new Zip3(operation.Area);
        // A failure (the vendor down, an area it doesn't know) is answered, never kept.
        var price = await cache.GetOrCreateAsync(new MedianPriceOf(area), c => prices.FindAsync(area, c), ct);
        return price.IsSuccess ? price.Value.Median : price.Error;
    }
}
// end-snippet
