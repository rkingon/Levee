using Examples.Application;
using Examples.Domain;
using Examples.Kernel;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

/// <summary>A campaign in the store, and its estimates: rows of a table of the owner's, appended through SQL, never mapped.</summary>
internal static class CampaignModel
{
    public const string CampaignsTable = "campaigns";

    public const string EstimatesTable = "campaign_estimates";

    /// <summary>What a campaign's estimate reads of it.</summary>
    public const string EstimateInputs = "estimate";

    // begin-snippet: derived-inputs
    public static void MapCampaigns(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Campaign>(e =>
        {
            e.ToTable(CampaignsTable);
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasConversion(id => id.Value, value => new CampaignId(value));
            // What the estimate is computed from: a write held to them isn't stale over a change of anything else (a rename).
            // Child rows it reads are named too: .WithParts(p => p.<YourChildRows>, c => new { c.<YourMember> }).
            e.HasInputs(EstimateInputs, p => new { p.Rate, p.Allowance });
        });
    // end-snippet
}

// begin-snippet: derived-inputs-of
internal sealed class EfCampaigns(AppDbContext db) : ICampaigns
{
    public void Add(Campaign campaign) => db.Set<Campaign>().Add(campaign);

    public Task<Campaign?> FindAsync(CampaignId id, CancellationToken ct) => db.Set<Campaign>().SingleOrDefaultAsync(p => p.Id == id, ct);

    public Task<string> InputsOfAsync(Campaign campaign, CancellationToken ct) => db.InputsOfAsync(campaign, CampaignModel.EstimateInputs, ct);
}
// end-snippet

// begin-snippet: derived-estimates
internal sealed class SqlEstimates(AppDbContext db) : IEstimates
{
    public Task AppendAsync(CampaignId campaign, string tenant, EstimateFingerprint fingerprint, decimal cost, bool quick, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            insert into campaign_estimates (campaign_id, tenant, inputs, engine, policy, quick, cost)
            values ({campaign.Value}, {tenant}, {fingerprint.Inputs}, {fingerprint.Engine}, {fingerprint.Policy}, {quick}, {cost})
            on conflict do nothing
            """, ct);

    // Of the inputs as they are first, then the newest: a full estimate before a quick one, by the newest engine and policy.
    // An estimate's commit order isn't its inputs' order, so "newest" is only the fallback, marked stale.
    public async Task<Estimate?> LatestAsync(CampaignId campaign, string inputs, CancellationToken ct) =>
        (await db.Database.SqlQuery<EstimateRow>($"""
            select e.inputs as "Inputs", e.engine as "Engine", e.policy as "Policy", e.cost as "Cost", e.quick as "Quick"
            from campaign_estimates e where e.campaign_id = {campaign.Value}
            order by e.inputs = {inputs} desc, e.engine desc, e.policy desc, e.quick, e.computed_at desc limit 1
            """).ToListAsync(ct)).Select(r => new Estimate(new(r.Inputs, r.Engine, r.Policy), r.Cost, r.Quick)).SingleOrDefault();

    public async Task<IReadOnlyList<StaleCampaign>> StaleAsync(Guid after, int engine, int policy, int take, CancellationToken ct) =>
        (await db.Database.SqlQuery<StaleRow>($"""
            select p."Id", p."Tenant" from campaigns p
            where p."Id" > {after} and not exists (
              select 1 from campaign_estimates e where e.campaign_id = p."Id" and e.engine = {engine} and e.policy = {policy} and not e.quick)
            order by p."Id" limit {take}
            """).ToListAsync(ct)).Select(r => new StaleCampaign(new(r.Id), r.Tenant)).ToList();

    private sealed record EstimateRow(string Inputs, int Engine, int Policy, decimal Cost, bool Quick);

    private sealed record StaleRow(Guid Id, string Tenant);
}
// end-snippet
