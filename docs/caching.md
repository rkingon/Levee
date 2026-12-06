# Caching

## Levee decides

A read is cached by declaring it, never by a cache the handler keeps: the dispatcher keeps its result after the access
policy and admissions allow each call, keyed to the caller, the scope's partition and the database it read, and drops it
the moment a write in that partition commits, in that write's own transaction. No key is written by hand, so none can
leave out the tenant, and no write has to remember to invalidate.

## You write

`[Cached]` on the read's operation, how long its result may be kept at most:

<!-- snippet: cached-read -->
```csharp
// Every dashboard asks for it as it opens: kept a minute, dropped as soon as a write in the tenant commits, and one result
// for whoever in the tenant asks.
[Operation("notes.summary", "member", Summary = "How many notes the tenant has, as its dashboard shows it.")]
[Cached(Seconds = 60, Shared = true)]
public sealed record NoteSummary(string Tenant) : IOperation<NoteSummaryView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

Its handler is the same as any read's, knowing nothing of caching:

<!-- snippet: cached-read-handler -->
```csharp
internal sealed class NoteSummaryHandler(INoteCounts counts) : IOperationHandler<NoteSummary, NoteSummaryView>
{
    public async Task<Result<NoteSummaryView>> HandleAsync(NoteSummary operation, OperationContext context, CancellationToken ct) =>
        new NoteSummaryView(await counts.CountAsync(ct));
}
```
<!-- end-snippet -->

Where the app runs more than one process, it registers the store every process shares, as .NET's caching does
(`builder.Services.AddStackExchangeRedisCache(...)`): kept results are written there and in each process's memory. With
none, each process keeps its own.

## What a result is kept under

- **Its input**, written canonically, so a dictionary in any order or a member added since with its default is the same
  read.
- **Its caller**, the whole principal as its public members write it, since two credentials of one subject may be
  answered differently; unless the read is `Shared = true`, which keeps one result for everyone in the scope (a tenant's
  totals, a price list) and is refused where its handler reads who's asking
  ([LEVEE041](rules.md#levee041-a-shared-cached-read-reads-nothing-of-its-caller)). A principal that can't be written as
  JSON keeps nothing, logged.
- **Its scope** and **the database it read**: the server, database, role and search path its transaction resolved, so a
  replica's result is never the primary's.
- **The build that answered it**: every assembly of the app's the process runs (its handler's, its contracts', its
  adapters'), and the app's version, so a deploy never answers what the release before computed. A deployment's settings
  aren't: one that changes what a read answers (another adapter chosen) is a deploy of its own, or waits out the seconds.
- **Its partition's generation**, and the one every scope shares: how many writes have committed there, as its
  transaction sees them.

The key is hashed: no input, subject or scope is in the store's keys.

## When it's dropped

Every committed write moves the generation of its scope's partition (what's before the first `:` of its scope key, a
tenant whose modes share it): a trigger on the audit adds a row for it in the write's own transaction, so it counts
exactly when the write commits. A write that rolls back counts nothing, and one whose commit's answer was lost counts if
it committed. Postgres makes commits visible in one order, so two transactions that count as many of a partition's
writes see the same ones: the count names what a read saw. A cached read counts first, in its own transaction, then runs
its handler, so what it keeps is at least as new as the generation it's kept under, and a result filled while a write
commits is kept under the generation that write left behind, where no reader looks again. The generation is read before
the admissions, so nothing they load (and the handler then finds tracked) is older than it. No write waits on another's
row; every sixteenth transaction folds the rows no other holds into one, so a read sums a few.

A billed send's record and its outcome count as they commit too: a handler reads them (`IBilledSends`), and they commit
apart from any audit. A read that sends another read beyond its own partition (another tenant's, every scope's) keeps
nothing, since its key holds no generation of what that one read.

A write of no tenant's (a platform operation's, an unscoped one's) and the owner's work across scopes
(`LeveeOwner.AcrossScopesAsync`) move the generation every scope shares, which every kept result holds too. A result is
also dropped once its seconds pass, whatever moved.

## What it costs

A hit still opens the read's transaction, runs the policy and admissions, and reads its generation: one round trip, in
place of the handler's. So cache a read that costs more than that (a report, a dashboard's totals, a vendor's answer),
never a lookup by key. Each write adds a row as it audits, which no other write waits on.

A result holding `[Personal]` data is kept in the process's memory alone, never the shared store. A result over the
store's largest entry (1 MB by default) is answered and not kept.

## In development

`dotnet levee dev` provisions no second store. A cache has no setup of Levee's, and `[Cached]` holds without a shared
one: each process keeps its results in its own memory, which only means fewer hits, never a stale answer. An app that
runs a store of its own (Valkey, Redis) for its processes to share brings it up in this order:

1. its service in the app's own compose file, published on the loopback;
2. its endpoint in each Host's `appsettings.Development.json`, where `dotnet watch` reads it, for the registration that
   reads it (`AddStackExchangeRedisCache`);
3. then `dotnet levee dev`, which runs the Hosts against it as it runs them against the database it provisions.

## What holds it

- [LEVEE038](rules.md#levee038-a-read-is-cached-by-the-dispatcher): no `IMemoryCache`, `IDistributedCache` or
  `HybridCache` where a handler or adapter runs.
- [LEVEE041](rules.md#levee041-a-shared-cached-read-reads-nothing-of-its-caller): a shared read reads nothing of its
  caller.
- [LEVEE121](rules.md#levee121-only-a-scopes-read-is-cached): only a scope's read, from a second to a day, and none
  whose input holds a `[Secret]`; the catalog refuses the same as it's made.
- The catalog: a `[Cached]` operation that isn't a scope's read refuses to be made, as LEVEE121 refuses it
  ([startup checks](reference/startup-checks.md#caching)).
- An installation from before 0.0.1-alpha.6.1, or a runtime role not granted `levee_read_generations()`, keeps nothing:
  each read runs its handler, and the Host logs once that nothing is kept, with the upgrade to run.
- The database: the runtime role reaches no generation at all but its own transaction's, through
  `levee_read_generations()`, and moves none; only the audit's trigger does.

## Your choice

How long each read's result may be kept, and the shared store every process writes to (`IDistributedCache`), registered
as .NET registers one.

## Not here

- [Dev provisioning a store](decisions/dev-provisions-no-second-store.md): the app's own, in the order above.
- [What Valkey may hold](decisions/what-valkey-may-hold-is-not-levees.md): the app's own store is a port and its adapter;
  kept reads go to the `IDistributedCache` the app registers.
