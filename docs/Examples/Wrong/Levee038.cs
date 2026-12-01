// fires: LEVEE038
// role: Adapter
using Examples.Application;
using Examples.Contracts;
using Microsoft.Extensions.Caching.Memory;

namespace Examples.Wrong.Levee038;

// begin-snippet: levee038-wrong
internal sealed class CachedPlans(IPlans plans, IMemoryCache cache) : IPlans
{
    // The same string in every tenant's operation: the first tenant's plan is the next one's.
    public async Task<PlanView> FindAsync(string tenant, CancellationToken ct) =>
        (await cache.GetOrCreateAsync("plan", _ => plans.FindAsync(tenant, ct)))!;

    public Task<PlanView> ChangeAsync(string tenant, string plan, CancellationToken ct) => plans.ChangeAsync(tenant, plan, ct);
}
// end-snippet
