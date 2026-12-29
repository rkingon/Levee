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

**Held:** no cache of a handler's or an adapter's own ([LEVEE038](rules.md#levee038-a-read-is-cached-by-the-dispatcher)),
nothing of its caller read by a shared read ([LEVEE041](rules.md#levee041-a-shared-cached-read-reads-nothing-of-its-caller)),
only a scope's read kept ([LEVEE121](rules.md#levee121-only-a-scopes-read-is-cached)); the key holds the caller, the scope
and the database, and a write's commit in the partition drops it, counted by Postgres in that write's transaction.
**You decide:** how many seconds a result stays true, whether one result answers the whole tenant (`Shared`), and the
store every process shares.

## What a result is kept under

- **Its input**, written canonically, so a dictionary in any order or a member added since with its default is the same
  read.
- **Its caller**, the whole principal as its public members write it, since two credentials of one subject may be
  answered differently; unless the read is `Shared = true`, which keeps one result for everyone in the scope (a tenant's
  totals, a price list) and is refused where its handler reads who's asking
  ([LEVEE041](rules.md#levee041-a-shared-cached-read-reads-nothing-of-its-caller)). A principal that can't be written as
  JSON keeps nothing, logged.
- **A vendor's delivery's binding**, a shared read's too: what another caller's read reached (a nested read in no one's
  scope) isn't answered to a delivery its binding would refuse it.
- **Its scope** and **the database it read**: the server, database, role and search path its transaction resolved, so a
  replica's result is never the primary's.
- **The build that answered it**: every assembly of the app's the process runs (its handler's, its contracts', its
  adapters'), and the app's version, so a deploy never answers what the release before computed. A deployment's settings
  aren't: one that changes what a read answers (another adapter chosen) is a deploy of its own, or waits out the seconds.
- **Its partition's generation**, and the one every scope shares: how many writes have committed there, as its
  transaction sees them; none for a read [kept for every tenant](#kept-for-every-tenant).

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

A billed send's record and its outcome count in no generation: they commit apart from any write, so a kept read that
bills a vendor isn't dropped by its own send, nor drops another. A read of them (`IBilledSends`) keeps nothing, nor does
any read it's part of, however many sends, admissions or streams up. A read beyond a partition (another tenant's, every
scope's), sent from a handler, an admission, a stream's handler or the access policy checking a call sent from inside
one, or a stream there opened or read, keeps nothing of each read above it whose key holds no generation of that
partition. What an outcome recorder sends is no read's: it's detached from the call it records. A feed's page that says
rows are held back ([`Pending`](postgres.md#a-feed)) keeps nothing of any read it's part of: they show once the older
transaction ends, and one that rolls back moves no generation.

A write of no tenant's (a platform operation's, an unscoped one's) and the owner's work across scopes
(`LeveeOwner.AcrossScopesAsync`) move the generation every scope shares, which every kept result holds too. A result is
also dropped once its seconds pass, whatever moved.

## Kept for every tenant

A read of what no tenant owns (a market rate, a public search) answers every tenant alike, and its vendor bills each
send. `[Cached(Seconds = n, Shared = true, AcrossScopes = true)]`, on an `Unscoped = true` read alone
([LEVEE121](rules.md#levee121-only-a-scopes-read-is-cached)), keeps one result for every caller in every scope, under no
generation: it's kept its seconds whatever commits, so they're how long the vendor's answer stays true. What it answers
is everyone's, so while it fills:

- what it sends to a vendor goes with the provider's own credential, or one sealed on a connection the platform holds:
  a row of a table `ShareAcrossScopes` keeps, which only a platform operation writes, in the column its entity maps
  there ([Connections](connections.md#the-platforms-own-connection)). A signed send's rotation is sent where every key in it
  is. A send under it carrying anything else (a connection's credential on any other table, `EnablePlatformOnly`'s
  and `EnableScopePartitionReadOnly`'s included, its own OAuth client, a rotation with any key that isn't, an exchange whatever it hands back, an `Authorization`, `Proxy-Authorization` or `Cookie`
  header set by `WithHeader`, a tenant's endpoint), however many sends down, is refused before anything is opened, had
  or sent ([run-time checks](reference/run-time-checks.md#vendor-calls));
- a stream isn't opened or read under it: a stream runs as a call of its own, which nothing above holds;
- a kept read it sends (a tenant's own) is neither answered from what's kept nor kept: it runs, held as above;
- a read it sends beyond what every scope shares keeps nothing, as any read's.

Every kept result holds the billed sends its fill made, and a call it answers is told each as a product event,
`outcome: saved`, `saved_from` that send's id, under the call it answered: the cost a hit didn't pay shows beside the
sends that were made ([Product events](events.md#a-vendors-sends)). Nothing is written for it. A key holds the format its
value is kept in, so a store holding an earlier release's never answers this one.

## When many ask at once

A read that's popular the moment its result expires is asked by many callers before any has kept it. In one process,
those misses under one key wait on one run of its handler: the first runs it; the rest, each past its own policy,
admissions and quota, let go of their transaction and connection and wait, then are answered what it kept as a hit is,
each told the billed sends it saved, whether or not the store then keeps it. A fill that keeps nothing (its handler
refused or failed, its caller cancelled, a read beyond its partition) leaves each waiter to run the read itself, checked
again from its scope on and counted once in all. A caller whose own admissions read beyond its partition neither waits
nor is answered from what's kept. A caller holds what it's in while it waits, so a read sent from another call (a
handler, an admission, what a fill's handler sends) never waits: it runs, as does a read counted under its parent's
quota. Across processes, each may fill once
([decision](decisions/one-fill-per-kept-read.md), [held](decisions/one-fill-across-replicas.md)).

## What it costs

A hit still opens the read's transaction, runs the policy and admissions, and reads its generation: one round trip, in
place of the handler's. So cache a read that costs more than that (a report, a dashboard's totals, a vendor's answer),
never a lookup by key. Each write adds a row as it audits, which no other write waits on.

A result holding `[Personal]` data is kept in the process's memory alone, never the shared store. A result over the
store's largest entry (1 MB by default) is answered and not kept.

## A read's result, or a vendor's answer

`[Cached]` keeps what a read answers, for its seconds (a day at most), until a write in its partition commits: right for
what's computed from the app's own rows (a dashboard's totals), which a write changes. A vendor's answer doesn't change
when the tenant writes, is often good for weeks, and is paid for per send: keep it at the provider action instead,
`Keeps = true` with each answer's `KeepFor` ([Vendor calls](providers.md#a-vendors-answer-kept)). That one is looked up at
the send, after the handler chose its connection, so a connection the app disabled or replaced is never answered;
it's kept per scope and credential row (or for every scope with that row, `KeepsAcrossScopes`), sealed in the shared store
HybridCache keeps in whatever it holds (this process's memory where it has none), and dropped by its own time or a
forget, never by a write. A read whose handler both reads the app's rows and asks a vendor can do both: the kept answer
inside, the read's result cached outside, and a hit of the kept answer inside a `[Cached]` fill is told as the send it
saved to each later hit of the read.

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
- [LEVEE121](rules.md#levee121-only-a-scopes-read-is-cached): only a scope's read, from a second to a day, none whose
  input holds a `[Secret]`, and one kept across scopes `Unscoped` and `Shared` alone; the catalog refuses the same as it's
  made.
- The send: a tenant's credential under a read kept across scopes is refused before anything leaves
  ([run-time checks](reference/run-time-checks.md#vendor-calls)).
- The catalog: a `[Cached]` operation that isn't a scope's read refuses to be made, as LEVEE121 refuses it
  ([startup checks](reference/startup-checks.md#caching)).
- An installation from before 0.0.1-alpha.6.1, or a runtime role not granted `levee_read_generations()`, keeps nothing:
  each read runs its handler, and the Host logs once that nothing is kept, with the upgrade to run.
- The database: the runtime role reaches no generation at all but its own transaction's, through
  `levee_read_generations()`, and moves none; only the audit's trigger does.

## Your choice

How long each read's result may be kept, whether a read of what no tenant owns is kept for every tenant, and the shared
store every process writes to (`IDistributedCache`), registered as .NET registers one. Whether a vendor's terms let its
answer be kept and handed to every tenant is the app's to read in its contract: Levee holds whose credential it's had
with, never whether the licence allows keeping it.

## Not here

- [Dev provisioning a store](decisions/dev-provisions-no-second-store.md): the app's own, in the order above.
- [What Valkey may hold](decisions/what-valkey-may-hold-is-not-levees.md): the app's own store is a port and its adapter;
  kept reads go to the `IDistributedCache` the app registers.
