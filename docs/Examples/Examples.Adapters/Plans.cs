using Examples.Application;
using Examples.Contracts;

namespace Examples.Adapters;

/// <summary>Every tenant on the plan it asks for, kept nowhere: what the caching guide's handlers compile against.</summary>
internal sealed class StandardPlans : IPlans
{
    public Task<PlanView> FindAsync(string tenant, CancellationToken ct) => Task.FromResult(new PlanView("standard", 5));

    public Task<PlanView> ChangeAsync(string tenant, string plan, CancellationToken ct) => Task.FromResult(new PlanView(plan, plan == "team" ? 25 : 5));
}
