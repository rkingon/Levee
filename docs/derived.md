# A value derived from an aggregate

## Levee decides

Levee doesn't keep a derived value (a campaign's estimate, a team's roster): what it's stamped with and what a read shows when
it's stale are the domain's, kept in the app's own table, which the database holds append-only (`MakeAppendOnly`). Levee
holds the four things every such app gets wrong: a slow recompute landing over a newer one, or refused over a change it never
read (`IReadVersionedOperation<TId>` held to the inputs the model names, `HasInputs`), a long recompute killed at the node's
timeout (`JobOptions.Timeout`, `ProcessContext.HeartbeatAsync`), and a backfill that floods the queue or holds one
transaction over every row (`ProcessContext.EachPageAsync`).

## You write

A campaign's estimate: its cost over the periods to come, computed from its rate and its allowance. Its name isn't an input:

<!-- snippet: derived-root -->
```csharp
/// <summary>
/// A campaign: its rate and its allowance are what its estimate is computed from; its name isn't. The model names which are its
/// inputs, so the campaign keeps no count of its own of the changes its estimate depends on.
/// </summary>
public sealed class Campaign : IAggregateRoot
{
    private Campaign(CampaignId id, string tenant, string name, decimal rate, decimal allowance)
    {
        Id = id;
        Tenant = tenant;
        Name = name;
        Rate = rate;
        Allowance = allowance;
    }

    public CampaignId Id { get; private set; }

    public string Tenant { get; private set; }

    public string Name { get; private set; }

    public decimal Rate { get; private set; }

    public decimal Allowance { get; private set; }

    public uint Version { get; private set; }

    public static Campaign Open(CampaignId id, string tenant, string name, decimal rate, decimal allowance) => new(id, tenant, name, rate, allowance);

    public void Rename(string name) => Name = name;

    /// <summary>Whether the inputs changed: only then is there an estimate to recompute.</summary>
    public bool Revise(decimal rate, decimal allowance)
    {
        if (rate == Rate && allowance == Allowance)
        {
            return false;
        }
        Rate = rate;
        Allowance = allowance;
        return true;
    }
}
```
<!-- end-snippet -->

The model names what the estimate reads, so a write of anything else (a rename) moves the campaign's version and not its inputs:

<!-- snippet: derived-inputs -->
```csharp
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
```
<!-- end-snippet -->

Each estimate is a row of a table of the app's, stamped with its fingerprint: the inputs' fingerprint Levee answered, and
the versions of the app's engine and policy. The migration creates it beside the root's, isolated by tenant and append-only:

<!-- snippet: derived-migration -->
```csharp
// A campaign's estimates, each stamped with what it was computed from (its inputs' fingerprint, the engine and the
// policy): appended, once per fingerprint and kind, and never changed, whoever asks.
migrationBuilder.Sql($"""
    create table {CampaignModel.EstimatesTable} (campaign_id uuid not null, tenant text not null,
      inputs text not null, engine integer not null, policy integer not null, quick boolean not null,
      cost numeric not null, computed_at timestamptz not null default now(),
      primary key (campaign_id, inputs, engine, policy, quick));
    """);
migrationBuilder.EnableScopeIsolation(CampaignModel.EstimatesTable, "tenant");
migrationBuilder.MakeAppendOnly(CampaignModel.EstimatesTable);
```
<!-- end-snippet -->

The write that changes the inputs flushes, takes their fingerprint, computes the quick value inline and appends it, stamped,
in its own transaction, and starts the slow one as a process with a timeout of its own:

<!-- snippet: derived-input-write -->
```csharp
internal sealed class ReviseCampaignHandler(ICampaigns campaigns, IEstimates estimates, IJobs jobs, IFlush flush) : IOperationHandler<ReviseCampaign, EstimateView>
{
    public async Task<Result<EstimateView>> HandleAsync(ReviseCampaign operation, OperationContext context, CancellationToken ct)
    {
        if (await campaigns.FindAsync(new CampaignId(operation.Campaign), ct) is not { } campaign)
        {
            return Error.NotFound("campaign.missing", "There's no such campaign.");
        }
        var quick = EstimateEngine.Quick(operation.Rate, operation.Allowance);
        if (campaign.Revise(operation.Rate, operation.Allowance))
        {
            // Written first, so the inputs' fingerprint is of what this write leaves.
            await flush.FlushAsync(ct);
            var inputs = await campaigns.InputsOfAsync(campaign, ct);
            // The estimate a write can afford, in its own transaction, stamped with what it was computed from: the caller
            // sees an estimate at once, and it's never mistaken for the full one.
            await estimates.AppendAsync(campaign.Id, campaign.Tenant, EstimateEngine.Fingerprint(inputs), quick, quick: true, ct);
            // The full estimate runs for minutes: a process with a timeout of its own, queued only if this commits.
            await jobs.StartAsync(new EstimateDue(campaign.Id.Value, campaign.Tenant, inputs, EstimateEngine.Version, EstimateEngine.Policy),
                new JobOptions(Queue: "estimates", MaxAttempts: 5, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
        }
        return new EstimateView(quick, Quick: true, Stale: false);
    }
}
```
<!-- end-snippet -->

The process is asked for the inputs it's for and an engine and policy. It reads the campaign with its version and its inputs'
fingerprint, computes in a step that tells the queue it's alive and records the value with the engine and policy that
computed it, and publishes it under those, never the node's constants, through an operation held to the inputs it read. A
node of another deploy than the one that asked doesn't compute at all: one behind it snoozes, so a node of the new deploy
takes the run; one past it stops, since its own deploy's writes and backfill ask for its engine.

<!-- snippet: derived-process -->
```csharp
// What it's for is in its input, the inputs' fingerprint and the engine and policy that asked: Unique skips only a recompute
// of the same inputs by the same engine, never a newer one queued behind an older one still running, nor a new engine's
// backfill. A backfill asks for whatever the inputs are now (null).
internal sealed record EstimateDue(Guid Campaign, string Tenant, string? Inputs, int Engine, int Policy);

// The value with the engine and policy that computed it, recorded together and published under them, never the node's
// constants: a value is stamped only with the fingerprint that computed it.
internal sealed record ComputedEstimate(decimal Cost, int Engine, int Policy);

internal sealed class EstimateCampaign : IProcess<EstimateDue>
{
    public async Task RunAsync(EstimateDue due, ProcessContext context, CancellationToken ct)
    {
        // A node of another deploy than the one that asked, mid-rollout: one behind it leaves the run to a node of the new
        // deploy; one past it stops, since its own deploy's writes and backfill ask for its engine.
        var asked = (due.Engine, due.Policy).CompareTo((EstimateEngine.Version, EstimateEngine.Policy));
        if (asked > 0)
        {
            context.Snooze(TimeSpan.FromMinutes(1));
        }
        if (asked < 0)
        {
            return;
        }
        // The campaign with its version and its inputs' fingerprint: what the estimate is computed from, and what it's held to.
        var read = await context.StepAsync("read the campaign", t => context.SendAsync(new ReadCampaign(due.Campaign, due.Tenant), t), ct);
        if (!read.IsSuccess)
        {
            Fail(read.Error, context);
        }
        var campaign = read.Value;
        if (due.Inputs is { } inputs && campaign.Inputs != inputs)
        {
            return; // a newer write changed the inputs, and started a recompute of its own
        }
        var estimate = await context.StepAsync("compute the estimate", async t =>
        {
            var cost = campaign.Allowance;
            for (var period = 1; period <= EstimateEngine.Periods; period++)
            {
                // Minutes of arithmetic that sends nothing: the queue is told the run is alive, so it isn't rescued.
                if (period % 12 == 0)
                {
                    await context.HeartbeatAsync(t);
                }
                cost = EstimateEngine.Period(cost, campaign.Rate);
            }
            return Result<ComputedEstimate>.Success(new ComputedEstimate(decimal.Round(cost, 2), EstimateEngine.Version, EstimateEngine.Policy));
        }, ct);
        if (!estimate.IsSuccess)
        {
            Fail(estimate.Error, context);
        }
        // Held to the inputs it read: a rename since doesn't refuse it. Refused stale, the inputs moved, and the write that moved
        // them started its own recompute, so this one stops.
        var published = await context.StepAsync("publish", t => context.SendAsync(
            new PublishEstimate(due.Campaign, due.Tenant, campaign.Version, campaign.Inputs, estimate.Value.Engine, estimate.Value.Policy, estimate.Value.Cost), t), ct);
        if (!published.IsSuccess && published.Error.Code != LeveeErrors.Stale)
        {
            Fail(published.Error, context);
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
// Computed from the campaign's inputs as they were read: held to them, so a slower estimate of older inputs never lands over a
// newer one, and a write of the campaign that changes none of them (a rename) doesn't make it stale.
[Operation("campaigns.publish_estimate", "member", Summary = "Appends a campaign's estimate, as of the inputs read.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PublishEstimate(Guid Campaign, string Tenant, uint Version, string Inputs, int Engine, int Policy, decimal Cost)
    : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<CampaignId>
{
    string IScopedOperation.ScopeKey => Tenant;

    CampaignId IReadVersionedOperation<CampaignId>.ReadRootId => new(Campaign);

    uint IReadVersionedOperation<CampaignId>.ReadVersion => Version;

    string? IReadVersionedOperation<CampaignId>.ReadInputs => Inputs;
}
```
<!-- end-snippet -->

<!-- snippet: derived-publish-handler -->
```csharp
// It never loads the campaign: its commit takes it for share and, if its version moved, compares its inputs with the ones read,
// so the fingerprint it appends is the campaign's inputs' as it commits.
internal sealed class PublishEstimateHandler(IEstimates estimates) : IOperationHandler<PublishEstimate, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PublishEstimate operation, OperationContext context, CancellationToken ct)
    {
        await estimates.AppendAsync(new CampaignId(operation.Campaign), operation.Tenant,
            new EstimateFingerprint(operation.Inputs, operation.Engine, operation.Policy), operation.Cost, quick: false, ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

A read answers the estimate of the campaign's inputs as they are, and failing that the newest it has, marked stale: the last good
value, shown all the same:

<!-- snippet: derived-read -->
```csharp
internal sealed class CurrentEstimateHandler(ICampaigns campaigns, IEstimates estimates) : IOperationHandler<CurrentEstimate, EstimateView>
{
    public async Task<Result<EstimateView>> HandleAsync(CurrentEstimate operation, OperationContext context, CancellationToken ct)
    {
        if (await campaigns.FindAsync(new CampaignId(operation.Campaign), ct) is not { } campaign)
        {
            return Error.NotFound("campaign.missing", "There's no such campaign.");
        }
        // The estimate of the campaign's inputs as they are; failing that, its newest, of other inputs.
        var inputs = await campaigns.InputsOfAsync(campaign, ct);
        if (await estimates.LatestAsync(campaign.Id, inputs, ct) is not { } latest)
        {
            return Error.NotFound("estimate.none", "This campaign has no estimate yet.");
        }
        // Not what the campaign and the app are now: shown all the same, the last good one, marked stale.
        var stale = latest.Fingerprint != EstimateEngine.Fingerprint(inputs);
        return new EstimateView(latest.Cost, latest.Quick, stale);
    }
}
```
<!-- end-snippet -->

<!-- snippet: derived-estimates -->
```csharp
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
```
<!-- end-snippet -->

## The root it read, by its id

`IReadVersionedOperation<TId>` names the root by its id's type: the commit finds which aggregate to hold by `TId`, so `TId`
keys one root of the context. A `Guid` does only while one root is keyed by a `Guid`; once a second is, the Host refuses to
start, since which one was read can't be told. So a root a derived value is held to is keyed by a typed id of its own
(`CampaignId`, a `readonly record struct` over a `Guid` in Kernel, since the operation in Contracts names it and the aggregate in
Domain is keyed by it), mapped with `HasConversion(id => id.Value, value => new CampaignId(value))`. Its column stays `uuid`, so
no migration moves; what changes is the code that names its key. An app scaffolded without a Kernel adds the project,
referenced by Contracts and Domain. `IVersionedOperation<TId>` names the root it edits the same way.

## Its inputs

`HasInputs(name, r => new { r.A, r.B })` names columns of the root's own row; `.WithParts(r => r.Steps, s => new { s.Hours })`
names columns of its child rows, each row by its key, ordered by key, so a step added or removed moves the inputs too. Start
refuses a member that isn't a mapped column of the row (its version, a navigation, a value inside a complex type), a
collection that isn't the root's child rows, and one name declared twice on a root.

The repository answers the fingerprint of the inputs the model names, by the name it declared them under:

<!-- snippet: derived-inputs-of -->
```csharp
internal sealed class EfCampaigns(AppDbContext db) : ICampaigns
{
    public void Add(Campaign campaign) => db.Set<Campaign>().Add(campaign);

    public Task<Campaign?> FindAsync(CampaignId id, CancellationToken ct) => db.Set<Campaign>().SingleOrDefaultAsync(p => p.Id == id, ct);

    public Task<string> InputsOfAsync(Campaign campaign, CancellationToken ct) => db.InputsOfAsync(campaign, CampaignModel.EstimateInputs, ct);
}
```
<!-- end-snippet -->

- **The fingerprint** (`InputsOfAsync(root, name, ct)`) is taken in one statement with the root's version and its child
  rows' keys and versions: a root that moved since it loaded is `store.stale`; child rows other than the ones tracked under
  it (a filtered include) are a bug, `internal`. It's of the values as stored, rendered alike whatever the session: a number
  at its least scale, a time at UTC, an interval as its months, days and time. It's opaque, compared for equality, never ordered.
- **The hold.** Where the root's version is the one read, nothing more is asked. Where it moved, the commit takes the root
  `for share` and, in a statement after, fingerprints its inputs as they're stored then: the same, the write commits; moved,
  it's `store.stale` and nothing it wrote commits. A root seen at another version as the call loads it isn't refused there:
  the commit decides.
- **What it doesn't cover.** A value that reads anything beyond its named inputs (another table, a member left out, a
  market's data) is held to them alone, so a change of what it also read isn't seen: keep `ReadVersion` alone (no
  `ReadInputs`) for such a value, or name what it reads.

## What a stale refusal means

`store.stale` on the publish says the campaign's inputs moved after the process read them; nothing the publish wrote committed.
It isn't transient, and it isn't a failure of the recompute: the write that moved them appended its own quick value and
started its own process, which reads the new inputs, so this one stops. The process's input names the inputs it's for, so
`Unique` never skips that newer one behind this one while it runs. A write of the campaign that changes none of its inputs (a
rename) isn't a refusal at all: the publish lands at the version it's at now.

## Which estimate is the newest

The newest row isn't the newest value: rows commit out of the order their fingerprints say (a node still on the old engine in
a rolling deploy publishes after one on the new; a full estimate and the quick one of the same inputs are both kept; a
timestamp is the clock of whichever node wrote it). So the read asks for the campaign's inputs as they are first, then the newest
engine and policy, a full one before a quick one, the order the domain means, written in the one query that reads it
(`LatestAsync`), with the table's key on the same columns; only when there's none of the inputs as they are does it fall back
to the newest written, marked stale.

## The backfill

A new engine or policy makes every estimate stale at once. Raise `EstimateEngine.Version` or `Policy`, deploy, and start the
backfill: a process that walks the campaigns a page at a time, each page queuing a recompute of those with no full estimate by the
current engine and policy, on a queue of its own whose workers set the rate
([A backfill, a page at a time](jobs.md#a-backfill-a-page-at-a-time)):

<!-- snippet: backfill-page -->
```csharp
internal sealed class QueueStaleEstimatesHandler(IEstimates estimates, IJobs jobs) : IOperationHandler<QueueStaleEstimates, EstimatesQueued>
{
    private const int Page = 500;

    public async Task<Result<EstimatesQueued>> HandleAsync(QueueStaleEstimates operation, OperationContext context, CancellationToken ct)
    {
        // Keyset: past the cursor, by id, so a page reads only its own rows and one transaction holds no more than a page.
        var stale = await estimates.StaleAsync(operation.After, operation.Engine, operation.Policy, Page, ct);
        var queued = 0;
        foreach (var campaign in stale)
        {
            // One job per campaign, the same recompute its own writes start, for its inputs as they are, on the backfill's queue,
            // whose workers set the pace. Unique skips one still queued or running.
            var started = await jobs.StartAsync(new EstimateDue(campaign.Id.Value, campaign.Tenant, Inputs: null, operation.Engine, operation.Policy),
                new JobOptions(Queue: "backfill", MaxAttempts: 5, Unique: true) { Timeout = TimeSpan.FromMinutes(30) }, ct);
            queued += started.Duplicate ? 0 : 1;
        }
        return new EstimatesQueued(queued, stale.Count == 0 ? operation.After : stale[^1].Id.Value, Done: stale.Count < Page);
    }
}
```
<!-- end-snippet -->

Each recompute is the same process a campaign's own write starts, asked for the walk's engine and policy (from its input, never
the page's constants, so a page replayed after a deploy queues what it queued before) and for the inputs as they are (null),
held the same way: a campaign revised while the backfill's recompute of it runs is refused `store.stale` there, and stops; its own
write's recompute lands. Until a campaign's recompute lands, its read answers the last good estimate, marked stale.

## Cost

- **A write of the inputs:** a flush, the inputs' fingerprint (one statement), the quick computation, one insert into the
  estimates' table and one job, in its transaction.
- **A recompute:** a process of three steps (a read, the computation, the publish), each recorded; the publish is a
  transaction of one insert, which takes the campaign `for share` as it commits, and fingerprints its inputs again only where its
  version moved, so a write of the campaign waits on it for that long and no longer.
- **The history:** a row per inputs per engine and policy, two where the quick one was kept. Append-only, so the app's role
  never prunes it; the owner does, if ever, in a migration.
- **A read:** the campaign by its key, its inputs' fingerprint, and its estimate by an index on its key's columns.
- **A backfill:** a transaction per page, and a job per stale campaign, run at the rate its queue allows.

## Coming from elsewhere

- **A materialized view** recomputes all of it, on a refresh someone schedules, as one query in the database: no slow
  computation of the app's own, no per-row fingerprint to say which rows are stale, nothing appended, and a read between
  refreshes doesn't know it's stale. Row-level security doesn't hold one, so Levee refuses one the app's role reads.
- **An event-sourced projection** is rebuilt by replaying events, and lags its stream without saying so per row. Levee
  keeps state, not events: an aggregate's history is its audit, and a derived value is computed from the root as it is,
  stamped with the fingerprint of the inputs it was computed from.
- **A counter of the app's own** on the root (an inputs version, moved by each method that changes an input) is a column
  every such method must remember to move, and one that forgets lands a stale value as fresh. The model names the inputs
  once instead, and the store fingerprints them.
- **A column on the root**, written by the recompute, makes the recompute an edit of the root: it moves the version every
  write of the inputs is held to, contends with each of them, and overwrites the last good value instead of keeping it.

## What holds it

- **The build:** an `IReadVersionedOperation<TId>` declares a write (LEVEE114: a read held to a version lands over
  nothing); what a process keeps, its input and each step's result, is in the contract language (LEVEE115).
- **At start:** a read-versioned operation's id keys one root, and a scope's isn't held to a root only platform operations
  write (shared, a parent's, the platform's alone); a root's inputs name mapped columns of its row and of its child rows, once
  each, or the Host doesn't start.
- **At run time:** inputs fingerprinted over child rows loaded in part, or over a root that isn't tracked, are refused; a
  timeout that isn't finite and positive is refused as it's asked; a backfill's page that isn't done and doesn't move its
  cursor is thrown ([Run-time checks](reference/run-time-checks.md)).
- **The database:** the publish's commit takes the campaign `for share` and compares its version, then its inputs, so no write of
  it lands between the compare and the commit; a child row written however it's written moves its root's version; the
  estimates' table refuses every update and delete, whoever asks; each table is held to its tenant by row-level security; and
  a step's write is kept under its key, so a rerun never publishes or queues a page twice.

## Your choice

What the value reads (`HasInputs`, and `WithParts` for its child rows), what else its fingerprint holds (an engine, a policy, a
market's data), what stale means and what a read shows then, whether a write keeps a quick value, how long a recompute may
take (`JobOptions.Timeout`), and the queues' workers and rate (`QueueOptions.MaxWorkers`, Oxbow's `RateLimit`).

## Not here

- [A derived value kept by Levee](decisions/a-derived-value-kept-by-levee.md): the value and its staleness in the app's own
  table and code, written to this page's pattern, with the pieces above.
- [A version-held operation naming a root keyed by a shared `Guid`](decisions/a-roots-id-of-its-own-type.md), or
  [kinds of root sharing one id](decisions/a-held-root-named-by-its-entity-type.md): key each root by a typed id of its own.
- [A shared id refused at the build](decisions/a-typed-id-asked-at-the-build.md): which roots an id keys is the model's,
  so the Host refuses it at start, its fix the typed id.
- [A second version on the root](decisions/a-write-held-to-a-root-it-only-reads.md): the root keeps one; what a value reads
  is named in the model and fingerprinted ([its decision](decisions/a-recompute-held-to-the-inputs-it-read.md)).
- [A complex type's columns among a root's inputs](decisions/a-complex-types-columns-among-a-roots-inputs.md):
  `ReadVersion` alone.
