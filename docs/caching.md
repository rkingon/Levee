# Caching

## Levee decides

A value is kept in .NET's `HybridCache` (this process's memory, then a distributed store such as Valkey), reached through
Levee's `ICache`, never directly. A key is a declared record, every entry is held to the scope and database of the operation
that reads it, and a read keeps what it read only once it commits, unless a write invalidated it meanwhile: so what one
tenant's handler read is never answered to another, and nothing a rolled-back transaction or a later commit contradicts is.

## You write

A key, in Application beside the handler that reads it: a record of what the value depends on beyond its scope, which Levee
adds. One that every scope shares says so.

<!-- snippet: cache-keys -->
```csharp
// The plan depends on its tenant alone, and the tenant is the scope Levee adds to every key: nothing else to name.
internal sealed record PlanOf : ICacheKey<PlanView>;

// A vendor's answer no tenant owns, so every scope shares it: declared, never the default.
[CacheKey(Shared = true, ExpirySeconds = 3600)]
internal sealed record MedianPriceOf(Zip3 Area) : ICacheKey<HomePrice>;
```
<!-- end-snippet -->

The read, in the handler, its factory reading through a port:

<!-- snippet: cache-read -->
```csharp
internal sealed class GetPlanHandler(IPlans plans, ICache cache) : IOperationHandler<GetPlan, PlanView>
{
    // The tenant's own entry: another tenant's read of PlanOf is its own, made from its own rows.
    public async Task<Result<PlanView>> HandleAsync(GetPlan operation, OperationContext context, CancellationToken ct) =>
        await cache.GetOrCreateAsync(new PlanOf(), c => plans.FindAsync(operation.Tenant, c), ct);
}
```
<!-- end-snippet -->

The write that changes it invalidates the key:

<!-- snippet: cache-invalidate -->
```csharp
internal sealed class ChangePlanHandler(IPlans plans, ICache cache) : IOperationHandler<ChangePlan, PlanView>
{
    public async Task<Result<PlanView>> HandleAsync(ChangePlan operation, OperationContext context, CancellationToken ct)
    {
        var changed = await plans.ChangeAsync(operation.Tenant, operation.Plan, ct);
        // Dropped once this commits, before its caller is answered; never if it rolls back.
        cache.Invalidate(new PlanOf());
        return changed;
    }
}
```
<!-- end-snippet -->

And the cache, where the app composes, with `Levee.Caching`'s package:

<!-- snippet: cache-registration -->
```csharp
// ICache over HybridCache: this process's memory, and the distributed store when one is registered (Valkey, by
// AddStackExchangeRedisCache). Another process keeps what it holds in memory until LocalCacheExpiration: invalidation reaches
// the store and this process alone.
builder.Services.AddLeveeCaching(o => o.DefaultEntryOptions = new()
{
    Expiration = TimeSpan.FromMinutes(5),
    LocalCacheExpiration = TimeSpan.FromSeconds(30),
});
```
<!-- end-snippet -->

## The key and its scope

A key is a positional record in the contract language, its members written as the contract wire writes them, canonically
(a map's entries in any order are one key), and hashed with where the entry is held and the shape of its value: a value
object reads through its own converter, no member's text (a tenant's name, an email) is written into the store's key space,
and a release whose value has another shape (a member added, renamed or retyped) reads none of what an earlier release
wrote. Two call sites make one key one way, and a member's type renamed fails the build where the key is made. A member the
wire would drop (a tuple's fields) is refused as the key is first used.

Where an entry is held is the database the reading operation's transaction resolves names in (its server, database, role
and search path, so a connection chosen per call reads its own entries), then the operation's scope: its tenant's (an
input's, or the caller's, `CallerScoped`), the platform's for a `Platform = true` operation, which sees every tenant's
rows, or no one's for an `Unscoped` one. A read sees only entries made where it could have read the same rows. What else the value depends on is a member of the key: a
handler that filters by its caller (my notes) names the caller.

A scope key of two parts, a tenant and its mode (`acme:live`), keys an entry by the whole key, as `Isolation` holds a row
to it: one mode's entry is never another's. A value read from tables isolated by partition
(`EnableScopePartitionIsolation`), which every mode of a tenant shares, is declared so, `[CacheKey(ByPartition = true)]`:
one entry for the partition's every mode, so a write in one drops what all of them read.

A key `[CacheKey(Shared = true)]` is one entry for every scope: what no tenant owns, a vendor's answer or a row every scope
shares. It's declared, never the default, since what a scope read, kept under a shared key, is answered to every scope.

<!-- snippet: cache-shared -->
```csharp
internal sealed class MedianHomePriceHandler(IHomePrices prices, ICache cache) : IOperationHandler<MedianHomePrice, decimal>
{
    public async Task<Result<decimal>> HandleAsync(MedianHomePrice operation, OperationContext context, CancellationToken ct)
    {
        var area = new Zip3(operation.Area);
        // A failure (the vendor down, an area it doesn't know) is answered, never kept.
        var price = await cache.GetOrCreateAsync(new MedianPriceOf(area), c => prices.FindAsync(area, c), ct);
        return price.IsSuccess ? price.Value.Median : price.Error;
    }
}
```
<!-- end-snippet -->

## A read, and what it keeps

The factory runs in the reading operation, as the handler's own code: its scope, its transaction, its services, whatever
token it's sent with. What it answers is kept once that operation commits, before its caller is answered, so a value its
COMMIT refuses (a change to what it loaded, flushed by a read that may not write) is never kept. A failure isn't kept
either: it's answered, and the next read asks again. Each value is kept as the bytes the wire writes, so every read is a
copy of its own, and one over HybridCache's `MaximumPayloadBytes` is answered and not kept.

Concurrent misses each run their own factory, in their own transactions: no read is answered what another transaction
read, so there's no stampede protection, and a cold key is read once per caller that misses it.

A write reads what's kept, but keeps nothing it read: its transaction sees its own rows before they commit, and may never
commit them.

## Invalidation

`Invalidate(key)` moves the key's entry on, `InvalidateAll<TKey>()` every entry of the key type, in the operation's scope;
in another scope, the platform's entries of the same key move on too, since they read every scope's rows. Both are applied
once the operation's unit of work commits, before its caller is answered, so the caller's next read misses; if it rolls
back, nothing moves. A commit whose answer was lost may have committed, so it invalidates as if it had: moving on for
nothing costs a read. One that fails to apply (the store down) is logged, never the caller's: the write committed, and
answering a failure would have it sent again. A key the operation invalidated reads through to its factory for the rest of
the operation.

An invalidation doesn't remove anything: each key, and each key type in a scope, has a generation, and an invalidation
writes a new one. A read reads the generations before its factory runs and keeps what it read under them, so a read that
began before a write committed, and keeps after, keeps it where no read looks once the write's invalidation lands, however
the store orders the two. A read also keeps nothing when a generation it read was made by an invalidation from shortly
before its own operation began: what its factory answered may come from a read the operation made earlier (an aggregate
already loaded). "Shortly" is two seconds, so it leans on the nodes' clocks agreeing that closely; the generation in the key
holds the race whatever they say.

A platform operation reaches every tenant's rows, so an operator's change to a tenant's data names the scope whose entry
it changed. Only a platform operation may.

<!-- snippet: cache-platform -->
```csharp
internal sealed class GrantPlanHandler(IPlans plans, ICache cache) : IOperationHandler<GrantPlan, PlanView>
{
    public async Task<Result<PlanView>> HandleAsync(GrantPlan operation, OperationContext context, CancellationToken ct)
    {
        var changed = await plans.ChangeAsync(operation.Tenant, operation.Plan, ct);
        // Across every scope, so it names the one whose entry it changed.
        cache.Invalidate(new PlanOf(), inScope: operation.Tenant);
        return changed;
    }
}
```
<!-- end-snippet -->

## Across processes

An invalidation's generation reaches the distributed store and this process's memory. Another process reads the generations
it knows until its local expiry, then the store's, since HybridCache has no backplane: `LocalCacheExpiration` (or a key's
`LocalExpirySeconds`) is how long another process may answer what was invalidated, `InvalidateAll` included, and short is
what most apps want. Without a distributed store registered, each process's cache is its own.

A subscription caches nothing: it holds no transaction, so nothing commits to keep what it read. It reads through an
operation, whose handler caches.

## What may be cached

What's cached is in plain text in memory and in the store, answered to every read of the key until it expires. So a value
holding a `[Secret]` is never cached, and one holding `[Personal]` data is cached only by a key that says how long:
`[CacheKey(ExpirySeconds = 300)]`. The build reads the value's type; the cache reads the value too, as it's written, so a
member whose own type marks it (behind an interface, or `object`) is held to the same.

## Counted

Every read is counted on Levee's meter, `levee.cache.lookups`, by `levee.cache.key` (the key's type, never its value) and
`levee.cache.result`: `hit`, or `miss` (its factory ran).

## What holds it

- **The build:** the core and its adapters hold no cache keyed by a string alone, `HybridCache`, `IDistributedCache`,
  `IMemoryCache` (LEVEE038):

<!-- snippet: levee038-wrong -->
```csharp
internal sealed class CachedPlans(IPlans plans, IMemoryCache cache) : IPlans
{
    // The same string in every tenant's operation: the first tenant's plan is the next one's.
    public async Task<PlanView> FindAsync(string tenant, CancellationToken ct) =>
        (await cache.GetOrCreateAsync("plan", _ => plans.FindAsync(tenant, ct)))!;

    public Task<PlanView> ChangeAsync(string tenant, string plan, CancellationToken ct) => plans.ChangeAsync(tenant, plan, ct);
}
```
<!-- end-snippet -->

  and what a key caches holds no `[Secret]`, and `[Personal]` data only with an expiry of its own (LEVEE121):

<!-- snippet: levee121-wrong -->
```csharp
// Kept as long as the store's default says, in plain text, whoever reads the key.
internal sealed record MemberOf(string Id) : ICacheKey<MemberView>;
```
<!-- end-snippet -->

- **At run time,** each a bug, thrown with its fix ([Run-time checks](reference/run-time-checks.md#caching)): the cache read
  or invalidated outside an operation's handler (an access policy, an admission, a task its handler left running) or in a
  subscription, another scope's entry invalidated by an operation that isn't a platform one, a shared key invalidated in a
  scope, a key both shared and by partition, a key of two values or outside the contract language, an expiry below 0 or a
  local one longer than the whole, and what LEVEE121 refuses, as each key type is first used, and in the value itself as
  it's written.
- **The dispatcher:** what a read keeps is kept after its commit and only then; what a write invalidated moves on after its
  commit, or one whose answer was lost.

## Your choice

HybridCache's own options, in `AddLeveeCaching(o => o.DefaultEntryOptions = new() { Expiration = TimeSpan.FromMinutes(5) })`: the default expiry, local and in all, and the sizes it keeps.
The distributed store is the app's to register (`AddStackExchangeRedisCache` for Valkey or Redis), or none. A key's own
expiry, `[CacheKey(ExpirySeconds = 300, LocalExpirySeconds = 30)]`.

## Not here

- [Invalidating a cached entry in every process's memory](decisions/cache-invalidation-across-processes.md): a short local
  expiry.
- [Concurrent misses of one key waiting on one read](decisions/a-miss-that-waits-on-another-reads-commit.md): open; each
  runs its own factory.
