---
status: built
release: 0.0.1-alpha.6.1
from: the maintainer
---

# A read's result cached, and dropped when a write commits

Built: `[Cached(Seconds = n)]` on a read's operation. The dispatcher keeps its result after the access policy and
admissions allow each call, keyed by its input, its caller (unless `Shared = true`), its scope, the database its
transaction read and the build that answered it, under its scope's partition's generation: how many writes have committed
there, as the reading transaction sees them, each counted by a row a trigger on the audit adds in the write's own
transaction, and by Levee's billed-send writers, whose records a handler reads. A write of no tenant's, and the owner's
work across scopes, count in the one every scope shares. The generation is read before the admissions; a read that sends
another beyond its partition keeps nothing. HybridCache stores the results, in each process and the app's
`IDistributedCache`; Levee runs the read itself, so it's never run outside its handler's transaction. Held by LEVEE038
(no string-keyed cache where a handler or adapter runs), LEVEE041 (a shared read reads nothing of its caller) and
LEVEE121 (a scope's read alone, a second to a day), and by the Host's start, which refuses a `[Cached]` read on an
installation that keeps no generations.

**Why:** every app ends up writing a cache over its reads, and each gets the same things wrong: a key without the
tenant answers one tenant's rows to another under row-level security, an invalidation a write forgets (or makes and then
rolls back) leaves a stale result, and a fill racing a commit keeps what the commit replaced. A key the dispatcher makes
can't leave out the scope, and a generation counted in the write's own transaction can't move without the write. Postgres
makes commits visible in one order, so equal counts are equal sets of writes, and a read that counts before its handler
keeps nothing older than its key says, with no clock, no per-key bookkeeping and no row every write waits on. A single
counter per partition was tried first: every write in a tenant then queued on it at commit, and one held open (a
prepared transaction) stopped them all.

**Instead of:** a cache the handler calls (`ICache.GetOrCreateAsync(key, ...)` with `Invalidate` from each write),
whose keys, invalidations and fills each needed a guarantee of their own held at run time. Caching inside a handler,
for part of what it answers, isn't built: a part worth keeping is a read of its own.

**Costs:** a hit still runs the policy and admissions and reads its generation, one round trip; each write adds a row,
folded now and then; a platform read isn't cached, since every write anywhere would drop it.
