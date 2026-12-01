---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
supersedes: what-valkey-may-hold-is-not-levees
---

# A cache, without a tenant's read leaking through it

Built: `Levee.Caching`, Levee's `ICache`, with .NET's `HybridCache` as its store: this process's memory, the app's
`IDistributedCache` beneath it (Valkey, by `AddStackExchangeRedisCache`), and the expiry of each. Levee runs every factory
and decides what's kept and where. A key is a declared record, `ICacheKey<TValue>`, in the contract language, hashed
canonically, so every call site makes it one way. Every entry is held to the reading operation's database target and scope
(its tenant's, the platform's, or no one's); one every scope shares is declared, `[CacheKey(Shared = true)]`, and one a
tenant's modes share, `[CacheKey(ByPartition = true)]`. The factory runs inline, in the reading operation. A read keeps what
it read once its own unit of work commits, under the generations it read before its factory ran; an invalidation, applied
once the write commits, writes a new generation, for the key or for the key type in a scope, and for the platform's entries
beside a scope's. A write reads what's kept and keeps nothing. A platform operation names the scope it invalidates
(`inScope:`), and only it may. What a value holds, as it's written, is held to the contract's marks. Reads are counted on
Levee's meter by key type, never key value. Two rules: LEVEE038 refuses `HybridCache`, `IDistributedCache` and
`IMemoryCache` in the core and its adapters, and LEVEE121 a cached `[Secret]`, and `[Personal]` data without an expiry of
the key's own. See [Caching](../caching.md).

Revisits two decisions. [What Valkey may hold](what-valkey-may-hold-is-not-levees.md) was declined because no rule would
stop wrong code either way; the cross-tenant read is that wrong code, and it compiles. The store stays the app's to choose
and register; what's kept in it, and under which key, is Levee's. [`IOptions` and `MemoryCache` in
Application](no-ioptions-or-memorycache-in-application.md) held a cache as a port the app writes: the shape is now
`ICache`, and LEVEE038 holds what LEVEE008 let through, the caching abstractions every core project may reference.

**Why:** a handler's read is one tenant's, by row-level security, and a cache keyed by a string holds no tenant: a handler
that caches what it read serves it to the next tenant whose call makes the same string. Every app that caches writes the
same keying, invalidation and expiry rule, and each one that forgets the scope undoes the database's isolation above it.
The scope comes from the operation every handler already runs in, so it's added, never written; so is the database, since a
connection chosen per call reads other rows under the same scope key.

HybridCache's own factory, stampede protection and tags aren't used: each breaks a guarantee the cache exists for. A fill
shared by concurrent callers answers one transaction's read to another; run on HybridCache's work item, it leaves its
operation (nested reads and the effect bounds don't see the handler, and the operation can end while another waiter keeps
the factory running on its services); published as it's made, it keeps a value the read's COMMIT then refuses (a change to
what it loaded, which a read may not flush); and removed by key or tag after a write commits, a fill already running
publishes the old value after it, as does a distributed store's late write, and a tag's invalidation known to one process
stays unknown to another until the entry expires. So the factory runs inline, and what it read is kept after its own
commit under the generations it read before it ran: a fill that loses a race with an invalidation keeps its value where no
read looks, whatever the order the store takes the two writes in. A read also keeps nothing when a generation it read was
made by an invalidation from within two seconds before its operation began, since its factory may answer from what the
operation loaded earlier (an aggregate tracked before the read): that check leans on the nodes' clocks agreeing that
closely, and the generation in the key holds the race whatever they say. The cost is a generation read per key and key type
on every read (from memory, mostly), a write after a read's commit, and no stampede protection: a cold key is read by every
caller that misses it, each in its own transaction ([open](a-miss-that-waits-on-another-reads-commit.md)). Invalidation
runs where the dispatcher knows the commit happened, internal to Levee: EF's transaction interceptors are refused
([telemetry](telemetry-through-dotnets-own-apis.md)), and a job would move the generation on a worker after this process
had answered. A commit whose answer was lost invalidates as if it committed, and keeps nothing a read read. Each value is
stored as the bytes the wire writes, so every read is a copy of its own and none outlives HybridCache's payload limit as a
live object. A key's shape hash keeps a release from reading what another wrote; its generations don't depend on it, so one
invalidation reaches every release's entry. A cached value is in plain text in a store outside the database's retention, so
the marks hold there, on the value as it's written: a secret isn't kept, and personal data is kept for as long as its key
says. A scope key of two parts keys an entry by the whole key: keyed by partition, what one mode read of its own rows
would be answered to its partition's other modes, so a value read from what the partition shares is declared so. Not a
store of Levee's own, and no backplane ([across processes](cache-invalidation-across-processes.md)).
