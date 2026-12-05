using Examples.Application;
using Examples.Domain;
using Examples.Kernel;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

/// <summary>A household in the store, and its forecasts: rows of a table of the owner's, appended through SQL, never mapped.</summary>
internal static class HouseholdModel
{
    public const string HouseholdsTable = "households";

    public const string ForecastsTable = "household_forecasts";

    public static void MapHouseholds(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Household>(e =>
        {
            e.ToTable(HouseholdsTable);
            e.HasKey(h => h.Id);
            e.Property(h => h.Id).HasConversion(id => id.Value, value => new HouseholdId(value));
        });
}

internal sealed class EfHouseholds(AppDbContext db) : IHouseholds
{
    public void Add(Household household) => db.Set<Household>().Add(household);

    public Task<Household?> FindAsync(HouseholdId id, CancellationToken ct) => db.Set<Household>().SingleOrDefaultAsync(h => h.Id == id, ct);
}

// begin-snippet: derived-forecasts
internal sealed class SqlForecasts(AppDbContext db) : IForecasts
{
    public Task AppendAsync(HouseholdId household, string tenant, ForecastFingerprint fingerprint, decimal inTenYears, bool quick, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            insert into household_forecasts (household_id, tenant, inputs_version, engine, policy, quick, in_ten_years)
            values ({household.Value}, {tenant}, {fingerprint.Inputs}, {fingerprint.Engine}, {fingerprint.Policy}, {quick}, {inTenYears})
            on conflict do nothing
            """, ct);

    // One statement, so the household and its forecast are of one snapshot. The newest by what it was computed from, never
    // by when it was written: a forecast's commit order isn't its inputs' order.
    public async Task<HouseholdForecast?> LatestAsync(HouseholdId household, CancellationToken ct) =>
        (await db.Database.SqlQuery<ForecastRow>($"""
            select h."InputsVersion" as "Current", f.inputs_version as "Inputs", f.engine as "Engine", f.policy as "Policy",
              f.in_ten_years as "InTenYears", f.quick as "Quick"
            from households h left join lateral (
              select * from household_forecasts f where f.household_id = h."Id"
              order by f.inputs_version desc, f.engine desc, f.policy desc, f.quick limit 1) f on true
            where h."Id" = {household.Value}
            """).ToListAsync(ct)).Select(r => new HouseholdForecast(r.Current, r.Inputs is { } inputs
                ? new Forecast(new(inputs, r.Engine!.Value, r.Policy!.Value), r.InTenYears!.Value, r.Quick!.Value)
                : null)).SingleOrDefault();

    public async Task<IReadOnlyList<StaleHousehold>> StaleAsync(Guid after, int engine, int policy, int take, CancellationToken ct) =>
        (await db.Database.SqlQuery<StaleRow>($"""
            select h."Id", h."Tenant", h."InputsVersion" from households h
            where h."Id" > {after} and not exists (
              select 1 from household_forecasts f
              where f.household_id = h."Id" and f.inputs_version = h."InputsVersion" and f.engine = {engine} and f.policy = {policy} and not f.quick)
            order by h."Id" limit {take}
            """).ToListAsync(ct)).Select(r => new StaleHousehold(new(r.Id), r.Tenant, r.InputsVersion)).ToList();

    private sealed record ForecastRow(int Current, int? Inputs, int? Engine, int? Policy, decimal? InTenYears, bool? Quick);

    private sealed record StaleRow(Guid Id, string Tenant, int InputsVersion);
}
// end-snippet
