using System.Diagnostics.CodeAnalysis;
using Examples.Contracts;
using Examples.Domain;
using Examples.Kernel;
using Levee;

namespace Examples.Application;

public interface IHouseholds : IRepository<Household>
{
    void Add(Household household);

    Task<Household?> FindAsync(HouseholdId id, CancellationToken ct);
}

/// <summary>A forecast as it was appended: what it was computed from, and whether it was the quick estimate.</summary>
public sealed record Forecast(ForecastFingerprint Fingerprint, decimal InTenYears, bool Quick);

/// <summary>A household's inputs version as it is now, and its newest forecast, if it has one: read together, one snapshot.</summary>
public sealed record HouseholdForecast(int InputsVersion, Forecast? Latest);

public sealed record StaleHousehold(HouseholdId Id, string Tenant, int InputsVersion);

/// <summary>A household's forecasts, appended and never changed: the table refuses an update or a delete.</summary>
[Port]
public interface IForecasts
{
    /// <summary>Once per fingerprint and kind: appended again, it changes nothing.</summary>
    Task AppendAsync(HouseholdId household, string tenant, ForecastFingerprint fingerprint, decimal inTenYears, bool quick, CancellationToken ct);

    /// <summary>
    /// The household's inputs version now, beside its newest forecast by what it was computed from (its inputs, then its
    /// engine and policy, a full one before a quick one), in one statement; null if there's no such household.
    /// </summary>
    Task<HouseholdForecast?> LatestAsync(HouseholdId household, CancellationToken ct);

    /// <summary>Households past <paramref name="after"/>, by id, with no full forecast of their inputs as they are, by this engine and policy.</summary>
    Task<IReadOnlyList<StaleHousehold>> StaleAsync(Guid after, int engine, int policy, int take, CancellationToken ct);
}

/// <summary>The app's forecast: how it's computed, and which version of it and of its assumptions a forecast was made by.</summary>
public static class ForecastEngine
{
    /// <summary>Raised when the computation changes: every forecast stamped with an older one is stale.</summary>
    public const int Version = 4;

    /// <summary>The assumptions it computes with (a rate of return), versioned apart from the code.</summary>
    public const int Policy = 2;

    public const int Months = 120;

    private const decimal MonthlyReturn = 0.004m;

    public static ForecastFingerprint Fingerprint(int inputs) => new(inputs, Version, Policy);

    /// <summary>The estimate a write can afford: the savings to come, with no return on them.</summary>
    public static decimal Quick(decimal monthlySavings, decimal savings) => savings + (monthlySavings * Months);

    public static decimal Month(decimal balance, decimal monthlySavings) => (balance * (1 + MonthlyReturn)) + monthlySavings;
}

// begin-snippet: derived-process
// What it's for is in its input, the inputs version and the engine and policy that asked: Unique skips only a recompute of
// the same inputs by the same engine, never a newer one queued behind an older one still running, nor a new engine's backfill.
internal sealed record ForecastDue(Guid Household, string Tenant, int InputsVersion, int Engine, int Policy);

// The value with the engine and policy that computed it, recorded together and published under them, never the node's
// constants: a value is stamped only with the fingerprint that computed it.
internal sealed record ComputedForecast(decimal InTenYears, int Engine, int Policy);

internal sealed class ForecastHousehold : IProcess<ForecastDue>
{
    public async Task RunAsync(ForecastDue due, ProcessContext context, CancellationToken ct)
    {
        // A node of another deploy than the one that asked, mid-rollout: one behind it leaves the run to a node of the new
        // deploy; one past it stops, since its own deploy's writes and backfill ask for its engine.
        var asked = (due.Engine, due.Policy).CompareTo((ForecastEngine.Version, ForecastEngine.Policy));
        if (asked > 0)
        {
            context.Snooze(TimeSpan.FromMinutes(1));
        }
        if (asked < 0)
        {
            return;
        }
        // The household with its version: what the forecast is computed from, and what its publish is held to.
        var read = await context.StepAsync("read the household", t => context.SendAsync(new ReadHousehold(due.Household, due.Tenant), t), ct);
        if (!read.IsSuccess)
        {
            Fail(read.Error, context);
        }
        var household = read.Value;
        if (household.InputsVersion != due.InputsVersion)
        {
            return; // a newer write changed the inputs, and started a recompute of its own
        }
        var forecast = await context.StepAsync("compute the forecast", async t =>
        {
            var balance = household.Savings;
            for (var month = 1; month <= ForecastEngine.Months; month++)
            {
                // Minutes of arithmetic that sends nothing: the queue is told the run is alive, so it isn't rescued.
                if (month % 12 == 0)
                {
                    await context.HeartbeatAsync(t);
                }
                balance = ForecastEngine.Month(balance, household.MonthlySavings);
            }
            return Result<ComputedForecast>.Success(new ComputedForecast(decimal.Round(balance, 2), ForecastEngine.Version, ForecastEngine.Policy));
        }, ct);
        if (!forecast.IsSuccess)
        {
            Fail(forecast.Error, context);
        }
        for (var attempt = 1; ; attempt++)
        {
            var at = household;
            var published = await context.StepAsync($"publish:{attempt}", t => context.SendAsync(
                new PublishForecast(due.Household, due.Tenant, at.Version, at.InputsVersion, forecast.Value.Engine, forecast.Value.Policy, forecast.Value.InTenYears), t), ct);
            if (published.IsSuccess)
            {
                return;
            }
            if (published.Error.Code != LeveeErrors.Stale)
            {
                Fail(published.Error, context);
            }
            // The household moved since it was read. If its inputs didn't (a rename), the forecast still holds: published again
            // at the version it's at now. If they did, the write that changed them started its own recompute, so this one stops.
            var again = await context.StepAsync($"read again:{attempt}", t => context.SendAsync(new ReadHousehold(due.Household, due.Tenant), t), ct);
            if (!again.IsSuccess)
            {
                Fail(again.Error, context);
            }
            if (again.Value.InputsVersion != at.InputsVersion)
            {
                return;
            }
            household = again.Value;
        }
    }

    [DoesNotReturn]
    private static void Fail(Error error, ProcessContext context)
    {
        if (error.Kind == ErrorKind.Unavailable)
        {
            context.Snooze(error.RetryAfter ?? TimeSpan.FromMinutes(5));
        }
        throw new InvalidOperationException($"{error.Code}: {error.Message}");
    }
}
// end-snippet

internal sealed class ReadHouseholdHandler(IHouseholds households) : IOperationHandler<ReadHousehold, HouseholdView>
{
    public async Task<Result<HouseholdView>> HandleAsync(ReadHousehold operation, OperationContext context, CancellationToken ct) =>
        await households.FindAsync(new HouseholdId(operation.Household), ct) is { } household
            ? new HouseholdView(household.Id.Value, household.MonthlySavings, household.Savings, household.InputsVersion, household.Version)
            : Error.NotFound("household.missing", "There's no such household.");
}

// begin-snippet: derived-publish-handler
// It never loads the household: its commit takes it for share and compares its version with the one read, so the
// fingerprint it appends is the household's as it commits.
internal sealed class PublishForecastHandler(IForecasts forecasts) : IOperationHandler<PublishForecast, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PublishForecast operation, OperationContext context, CancellationToken ct)
    {
        await forecasts.AppendAsync(new HouseholdId(operation.Household), operation.Tenant,
            new ForecastFingerprint(operation.InputsVersion, operation.Engine, operation.Policy), operation.InTenYears, quick: false, ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: backfill-start
internal sealed class StartForecastBackfillHandler(IJobs jobs) : IOperationHandler<StartForecastBackfill, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartForecastBackfill operation, OperationContext context, CancellationToken ct)
    {
        // One walk per engine and policy: started again while it's queued or running, it's skipped. Each run resumes at its
        // next page, so its timeout is a run's, not the whole walk's; it needs at least one page.
        await jobs.StartAsync(new ForecastBackfillDue(ForecastEngine.Version, ForecastEngine.Policy),
            new JobOptions(MaxAttempts: 10, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: backfill-process
internal sealed record ForecastBackfillDue(int Engine, int Policy);

internal sealed class ForecastBackfill : IProcess<ForecastBackfillDue>
{
    public async Task RunAsync(ForecastBackfillDue due, ProcessContext context, CancellationToken ct)
    {
        // Each page a step: a run that ends between pages resumes at the next, and a page's jobs are queued once.
        var queued = await context.EachPageAsync("stale households", Guid.Empty, after => new QueueStaleForecasts(after, due.Engine, due.Policy), ct);
        if (!queued.IsSuccess)
        {
            if (queued.Error.Kind == ErrorKind.Unavailable)
            {
                context.Snooze(queued.Error.RetryAfter ?? TimeSpan.FromMinutes(5));
            }
            throw new InvalidOperationException($"{queued.Error.Code}: {queued.Error.Message}");
        }
    }
}
// end-snippet

// begin-snippet: backfill-page
internal sealed class QueueStaleForecastsHandler(IForecasts forecasts, IJobs jobs) : IOperationHandler<QueueStaleForecasts, ForecastsQueued>
{
    private const int Page = 500;

    public async Task<Result<ForecastsQueued>> HandleAsync(QueueStaleForecasts operation, OperationContext context, CancellationToken ct)
    {
        // Keyset: past the cursor, by id, so a page reads only its own rows and one transaction holds no more than a page.
        var stale = await forecasts.StaleAsync(operation.After, operation.Engine, operation.Policy, Page, ct);
        var queued = 0;
        foreach (var household in stale)
        {
            // One job per household, the same recompute its own writes start, on the backfill's queue, whose workers set the
            // pace. Unique skips one still queued or running.
            var started = await jobs.StartAsync(new ForecastDue(household.Id.Value, household.Tenant, household.InputsVersion, operation.Engine, operation.Policy),
                new JobOptions(Queue: "backfill", MaxAttempts: 5, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
            queued += started.Duplicate ? 0 : 1;
        }
        return new ForecastsQueued(queued, stale.Count == 0 ? operation.After : stale[^1].Id.Value, Done: stale.Count < Page);
    }
}
// end-snippet
