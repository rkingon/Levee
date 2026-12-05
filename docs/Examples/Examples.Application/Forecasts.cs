using Examples.Contracts;
using Examples.Kernel;
using Levee;

namespace Examples.Application;

// begin-snippet: derived-input-write
internal sealed class ReviseHouseholdHandler(IHouseholds households, IForecasts forecasts, IJobs jobs) : IOperationHandler<ReviseHousehold, ForecastView>
{
    public async Task<Result<ForecastView>> HandleAsync(ReviseHousehold operation, OperationContext context, CancellationToken ct)
    {
        if (await households.FindAsync(new HouseholdId(operation.Household), ct) is not { } household)
        {
            return Error.NotFound("household.missing", "There's no such household.");
        }
        var quick = ForecastEngine.Quick(operation.MonthlySavings, operation.Savings);
        if (household.Revise(operation.MonthlySavings, operation.Savings))
        {
            // The estimate a write can afford, in its own transaction, stamped with what it was computed from: the caller
            // sees a forecast at once, and it's never mistaken for the full one.
            await forecasts.AppendAsync(household.Id, household.Tenant, ForecastEngine.Fingerprint(household.InputsVersion), quick, quick: true, ct);
            // The full forecast runs for minutes: a process with a timeout of its own, queued only if this commits.
            await jobs.StartAsync(new ForecastDue(household.Id.Value, household.Tenant, household.InputsVersion, ForecastEngine.Version, ForecastEngine.Policy),
                new JobOptions(Queue: "forecasts", MaxAttempts: 5, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
        }
        return new ForecastView(quick, household.InputsVersion, Quick: true, Stale: false);
    }
}
// end-snippet

// begin-snippet: derived-read
internal sealed class CurrentForecastHandler(IForecasts forecasts) : IOperationHandler<CurrentForecast, ForecastView>
{
    public async Task<Result<ForecastView>> HandleAsync(CurrentForecast operation, OperationContext context, CancellationToken ct)
    {
        // The household's inputs version and its newest forecast in one snapshot: read apart, a revision committing between
        // them would mark the forecast of its own inputs stale.
        if (await forecasts.LatestAsync(new HouseholdId(operation.Household), ct) is not { } household)
        {
            return Error.NotFound("household.missing", "There's no such household.");
        }
        // The newest by what it was computed from, whenever it was written.
        if (household.Latest is not { } latest)
        {
            return Error.NotFound("forecast.none", "This household has no forecast yet.");
        }
        // Not what the household and the app are now: shown all the same, the last good one, marked stale.
        var stale = latest.Fingerprint != ForecastEngine.Fingerprint(household.InputsVersion);
        return new ForecastView(latest.InTenYears, latest.Fingerprint.Inputs, latest.Quick, stale);
    }
}
// end-snippet
