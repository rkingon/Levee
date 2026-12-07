using Examples.Application;
using Examples.Domain;
using Examples.Kernel;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

/// <summary>A plan in the store, and its estimates: rows of a table of the owner's, appended through SQL, never mapped.</summary>
internal static class PlanModel
{
    public const string PlansTable = "plans";

    public const string EstimatesTable = "plan_estimates";

    /// <summary>What a plan's estimate reads of it.</summary>
    public const string EstimateInputs = "estimate";

    // begin-snippet: derived-inputs
    public static void MapPlans(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Plan>(e =>
        {
            e.ToTable(PlansTable);
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasConversion(id => id.Value, value => new PlanId(value));
            // What the estimate is computed from: a write held to them isn't stale over a change of anything else (a rename).
            // Child rows it reads are named too: .WithParts(p => p.<YourChildRows>, c => new { c.<YourMember> }).
            e.HasInputs(EstimateInputs, p => new { p.Rate, p.Budget });
        });
    // end-snippet
}

internal sealed class EfPlans(AppDbContext db) : IPlans
{
    public void Add(Plan plan) => db.Set<Plan>().Add(plan);

    public Task<Plan?> FindAsync(PlanId id, CancellationToken ct) => db.Set<Plan>().SingleOrDefaultAsync(p => p.Id == id, ct);

    public Task<string> InputsOfAsync(Plan plan, CancellationToken ct) => db.InputsOfAsync(plan, PlanModel.EstimateInputs, ct);
}

// begin-snippet: derived-estimates
internal sealed class SqlEstimates(AppDbContext db) : IEstimates
{
    public Task AppendAsync(PlanId plan, string tenant, EstimateFingerprint fingerprint, decimal cost, bool quick, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            insert into plan_estimates (plan_id, tenant, inputs, engine, policy, quick, cost)
            values ({plan.Value}, {tenant}, {fingerprint.Inputs}, {fingerprint.Engine}, {fingerprint.Policy}, {quick}, {cost})
            on conflict do nothing
            """, ct);

    // Of the inputs as they are first, then the newest: a full estimate before a quick one, by the newest engine and policy.
    // An estimate's commit order isn't its inputs' order, so "newest" is only the fallback, marked stale.
    public async Task<Estimate?> LatestAsync(PlanId plan, string inputs, CancellationToken ct) =>
        (await db.Database.SqlQuery<EstimateRow>($"""
            select e.inputs as "Inputs", e.engine as "Engine", e.policy as "Policy", e.cost as "Cost", e.quick as "Quick"
            from plan_estimates e where e.plan_id = {plan.Value}
            order by e.inputs = {inputs} desc, e.engine desc, e.policy desc, e.quick, e.computed_at desc limit 1
            """).ToListAsync(ct)).Select(r => new Estimate(new(r.Inputs, r.Engine, r.Policy), r.Cost, r.Quick)).SingleOrDefault();

    public async Task<IReadOnlyList<StalePlan>> StaleAsync(Guid after, int engine, int policy, int take, CancellationToken ct) =>
        (await db.Database.SqlQuery<StaleRow>($"""
            select p."Id", p."Tenant" from plans p
            where p."Id" > {after} and not exists (
              select 1 from plan_estimates e where e.plan_id = p."Id" and e.engine = {engine} and e.policy = {policy} and not e.quick)
            order by p."Id" limit {take}
            """).ToListAsync(ct)).Select(r => new StalePlan(new(r.Id), r.Tenant)).ToList();

    private sealed record EstimateRow(string Inputs, int Engine, int Policy, decimal Cost, bool Quick);

    private sealed record StaleRow(Guid Id, string Tenant);
}
// end-snippet
