# A value derived from an aggregate

## Levee decides

Levee doesn't keep a derived value (a household's forecast, a plan's projection): what it depends on, the fingerprint it's
stamped with and when it's stale are the domain's, kept in the app's own table, which the database holds append-only
(`MakeAppendOnly`). Levee holds the three things every such app gets wrong: a slow recompute landing over a newer one
(`IReadVersionedOperation<TId>`), a long recompute killed at the node's timeout (`JobOptions.Timeout`,
`ProcessContext.HeartbeatAsync`), and a backfill that floods the queue or holds one transaction over every row
(`ProcessContext.EachPageAsync`).

## You write

A household's forecast: its savings in ten years, computed from what it saves. The root counts the changes the forecast
depends on, its inputs version, moved by its own method and by nothing else:

<!-- snippet: derived-root -->
```csharp
/// <summary>
/// A household's finances, what its forecast is computed from. <see cref="InputsVersion"/> counts the changes the forecast
/// depends on, and nothing else: a rename moves the household's <see cref="Version"/>, not it.
/// </summary>
public sealed class Household : IAggregateRoot
{
    private Household(HouseholdId id, string tenant, string name, decimal monthlySavings, decimal savings)
    {
        Id = id;
        Tenant = tenant;
        Name = name;
        MonthlySavings = monthlySavings;
        Savings = savings;
        InputsVersion = 1;
    }

    public HouseholdId Id { get; private set; }

    public string Tenant { get; private set; }

    public string Name { get; private set; }

    public decimal MonthlySavings { get; private set; }

    public decimal Savings { get; private set; }

    public int InputsVersion { get; private set; }

    public uint Version { get; private set; }

    public static Household Open(HouseholdId id, string tenant, string name, decimal monthlySavings, decimal savings) =>
        new(id, tenant, name, monthlySavings, savings);

    public void Rename(string name) => Name = name;

    /// <summary>Whether the inputs changed: only then is there a forecast to recompute.</summary>
    public bool Revise(decimal monthlySavings, decimal savings)
    {
        if (monthlySavings == MonthlySavings && savings == Savings)
        {
            return false;
        }
        MonthlySavings = monthlySavings;
        Savings = savings;
        InputsVersion++;
        return true;
    }
}
```
<!-- end-snippet -->

Each forecast is a row of a table of the app's, stamped with its fingerprint: the inputs version, and the versions of the
app's engine and policy. The migration creates it beside the root's, isolated by tenant and append-only:

<!-- snippet: derived-migration -->
```csharp
// A household's forecasts, each stamped with what it was computed from: appended, once per fingerprint and kind,
// and never changed, whoever asks.
migrationBuilder.Sql($"""
    create table {HouseholdModel.ForecastsTable} (household_id uuid not null, tenant text not null,
      inputs_version integer not null, engine integer not null, policy integer not null, quick boolean not null,
      in_ten_years numeric not null, computed_at timestamptz not null default now(),
      primary key (household_id, inputs_version, engine, policy, quick));
    """);
migrationBuilder.EnableScopeIsolation(HouseholdModel.ForecastsTable, "tenant");
migrationBuilder.MakeAppendOnly(HouseholdModel.ForecastsTable);
```
<!-- end-snippet -->

The write that changes the inputs computes the quick value inline and appends it, stamped, in its own transaction, and
starts the slow one as a process with a timeout of its own:

<!-- snippet: derived-input-write -->
```csharp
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
```
<!-- end-snippet -->

The process is asked for an inputs version and an engine and policy. It reads the household with its version (its
`xmin`, the view's `Version`) and its inputs version, computes in a step that tells the queue it's alive and records the
value with the engine and policy that computed it, and publishes it under those, never the node's constants, through an
operation held to the version it read: a value is stamped only with the fingerprint that computed it, which the
append-only table keeps for good. A node of another deploy than the one that asked doesn't compute at all: one behind it
snoozes, so a node of the new deploy takes the run; one past it stops, since its own deploy's writes and backfill ask
for its engine.

<!-- snippet: derived-process -->
```csharp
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
```
<!-- end-snippet -->

<!-- snippet: derived-publish -->
```csharp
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
```
<!-- end-snippet -->

<!-- snippet: derived-publish-handler -->
```csharp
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
```
<!-- end-snippet -->

A read answers the newest forecast by what it was computed from, and judges it stale by comparing its fingerprint with
the household's and the app's now; a stale one is still shown, the last good value, marked. The household's inputs
version and the forecast are read in one statement, one snapshot: read apart, a revision committing between them would
mark the forecast of its own inputs stale:

<!-- snippet: derived-read -->
```csharp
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
```
<!-- end-snippet -->

<!-- snippet: derived-forecasts -->
```csharp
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
```
<!-- end-snippet -->

## Why not insertion order

The newest row isn't the newest value. The hold refuses a publish from a household that moved, but rows still commit out
of the order their fingerprints say: a node still on the old engine in a rolling deploy publishes after one on the new;
a full forecast and the quick one of the same inputs are both kept; a timestamp is the clock of whichever node wrote it.
So the latest is the highest inputs version, then engine and policy, a full one before a quick one: the order the domain
means, written in the one query that reads it (`LatestAsync`), with the table's key on the same columns.

## What a stale refusal means

`store.stale` on the publish says the household moved after the process read it; nothing the publish wrote committed.
It isn't transient, and it isn't a failure of the recompute: what it means is the app's, because only the app knows what
the forecast depends on.

- **Read it again.** A step of its own, named for the attempt (`read again:1`), so a rerun gets the same answer back.
- **The inputs version unchanged** (a rename, any write of the household that isn't an input): the forecast still holds.
  Publish again, at the version it's at now.
- **The inputs version moved:** stop. The write that moved it appended its own quick value and started its own process,
  which reads the new inputs; the process's input names the inputs version it's for, so `Unique` never skips that newer
  one behind this one while it runs.

A process that ignores the refusal and returns leaves the household with no full forecast of its inputs until the next
write or the next backfill; one that fails on it is retried until its attempts run out, stale every time.

## The backfill

A new engine or policy makes every forecast stale at once. Raise `ForecastEngine.Version` or `Policy`, deploy, and start
the backfill: a process that walks the households a page at a time, each page queuing a recompute of those whose newest
full forecast isn't of the current fingerprint, on a queue of its own whose workers set the rate
([A backfill, a page at a time](jobs.md#a-backfill-a-page-at-a-time)):

<!-- snippet: backfill-page -->
```csharp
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
```
<!-- end-snippet -->

Each recompute is the same process a household's own write starts, asked for the walk's engine and policy (from its
input, never the page's constants, so a page replayed after a deploy queues what it queued before), held the same way:
a household revised while the backfill's recompute of it runs is refused `store.stale` there, and stops. Until a
household's recompute lands, its read answers the last good forecast, marked stale.

## Cost

- **A write of the inputs:** the quick computation, one insert into the forecasts' table and one job, in its transaction.
- **A recompute:** a process of three steps (a read, the computation, the publish), each recorded; the publish is a
  transaction of one insert, which takes the household `for share` as it commits, so a write of the household waits on
  it for that long and no longer.
- **The history:** a row per inputs version per engine and policy, two where the quick one was kept. Append-only, so
  the app's role never prunes it; the owner does, if ever, in a migration.
- **A read:** one statement, the household by its key and its newest forecast by an index on its key's columns.
- **A backfill:** a transaction per page, and a job per stale household, run at the rate its queue allows.

## Coming from elsewhere

- **A materialized view** recomputes all of it, on a refresh someone schedules, as one query in the database: no slow
  computation of the app's own, no per-row fingerprint to say which rows are stale, nothing appended, and a read between
  refreshes doesn't know it's stale. Row-level security doesn't hold one, so Levee refuses one the app's role reads.
- **An event-sourced projection** is rebuilt by replaying events, and lags its stream without saying so per row. Levee
  keeps state, not events: an aggregate's history is its audit, and a derived value is computed from the root as it is,
  stamped with the version of it that it was computed from.
- **A column on the root**, written by the recompute, makes the recompute an edit of the root: it moves the version every
  write of the inputs is held to, contends with each of them, and overwrites the last good value instead of keeping it.

## What holds it

- **The build:** an `IReadVersionedOperation<TId>` declares a write (LEVEE114: a read held to a version lands over
  nothing); what a process keeps, its input and each step's result, is in the contract language (LEVEE115).
- **At start:** a read-versioned operation's id keys one root, and a scope's isn't held to a root only platform
  operations write (shared, a parent's), or the Host doesn't start.
- **At run time:** a timeout that isn't finite and positive is refused as it's asked; a backfill's page that isn't done and
  doesn't move its cursor is thrown ([Run-time checks](reference/run-time-checks.md#jobs)).
- **The database:** the publish's commit takes the household `for share` and compares its `xmin`, so no write of it lands
  between the compare and the commit; the forecasts' table refuses every update and delete, whoever asks; each table is
  held to its tenant by row-level security; and a step's write is kept under its key, so a rerun never publishes or
  queues a page twice.

## Your choice

What the value depends on (the inputs version's members), what its fingerprint holds (an engine, a policy, a market's
data), what stale means and what a read shows then, whether a write keeps a quick value, how long a recompute may take
(`JobOptions.Timeout`), and the queues' workers and rate (`QueueOptions.MaxWorkers`, Oxbow's `RateLimit`).

## Not here

- [A derived value kept by Levee](decisions/a-derived-value-kept-by-levee.md): the value, its fingerprint and its
  staleness in the app's own table and code, written to this page's pattern, with the three pieces above.
