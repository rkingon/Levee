---
status: built
release: 0.29.0
from: the maintainer
---

# A provider action keeps a vendor's answer for a time its reply decides

Built: `Keeps = true` on an `Acts.Reads` provider action, each answer its read keeps saying how long with `KeepFor`
(`reply.Read<T>().KeepFor(time)`, `reply.KeepFor<T>(value, time)` for a "none" the vendor says its own way), through a
`SendAsync` overload whose read is static. The answer is looked up at the send, after the call's admissions, every hold of
the send's and the credential judged as a send judges it, before any token, billed record or attempt; asked again within
its time it sends nothing, whatever has been written. It's keyed (HMAC-SHA256 under the installation's secret, derived apart
from the idempotency keys') by scope and holder, the account (a sealed credential's row, column and selection, a
connection's own OAuth client's row, or the provider's own credential, at its address), the action, the request but its
credential, whether it's billed, where the answer came from, the record's shape, `KeepsVersion` and two tokens; sealed by
the key ring in the `IDistributedCache` HybridCache keeps in alone (the keyed one its `DistributedCacheServiceKey` names, else
the app's unkeyed one; this process's memory where HybridCache has none, as beside only .NET's in-memory one); expired by its time alone. A hit
on a billed action is told `saved`, naming the billed send that answered. Concurrent misses in a process make one send.
`Fresh()` asks again and replaces it for all; `ForgetAsync` forgets by row or by request in the forgetting write's own
transaction, by replacing a random token in Levee's schema (`levee_kept_token`) that every key holds. `KeepsAcrossScopes`
shares an answer among the scopes sending with one row, the holder still apart. Held by LEVEE290, LEVEE291 and LEVEE292,
by the send (a credential Levee can't name an account by, a handler of the app's in the client, a body that may hold a
secret), and by the start (no key ring, no tokens).

**Why:** `[Cached]` drops a result as any write in its partition commits, keeps personal data in one process, keeps a day
at most, and answers before the handler chose its connection, so a paid lookup in a busy tenant was asked again nearly
every time, and an app wrote its own table of vendor answers. A key Levee makes can't leave out the scope or the account,
a token every key holds makes a forget hold in every process whatever a store evicts or keeps, and a lookup at the send
answers only what the connection the handler chose would be answered.

**Where it departs from the request:** the request keyed on "the build of the wire type". The key holds the record's
shape as the wire reads it instead (its member names, nullability, constructors, member types, enum values, converters by
name), not its assembly's build: a deploy that leaves the record alone keeps weeks of paid answers, where a build id would
empty them on every deploy. A converter's or constructor's changed code under the same names, and a read that maps the
reply differently, don't move it: that's `KeepsVersion`, the author's to raise.

**Settled against what Levee already held:**
- `[Cached]` keeps a result holding personal data in one process's memory; a kept answer goes to the shared store whatever
  it holds, sealed, and a Host with a kept action and no key ring doesn't start.
- A billed send's record is one row per send; a hit makes none and is told as `saved`.
- Opening a sealed credential is told to `ICredentialOpenings`; a hit opens and tells it as a send does, so a credential
  that no longer opens is never answered from what's kept.
- A credential made from text names a connection the app chose, no account Levee can hold an answer to for weeks: refused
  under `Keeps`, as are an exchange (its account is unknown until it's had) and a header that authenticates set by hand.
- A handler of the app's may answer for the vendor; a provider with a kept action refuses one in its client.
- A once marker's landed read must be the vendor's now; it never looks up or keeps.
- A read sees its transaction's snapshot; tokens are read in the operation's own transaction, in one statement with
  whether the credential it loaded is still its row's: a write (read committed) that saw a forget and a new credential
  commit after loading its own is neither answered what's kept nor keeps, and asks the vendor.

**Costs:** one round trip per kept send for its tokens; a forgotten entry stays sealed in the store until its time
passes (no physical erasure); single flight is per process, and a fill on another host that began before a `Fresh` may
still answer its own callers. Held: [an OAuth grant](a-vendors-answer-kept-under-an-oauth-grant.md),
[a tenant's endpoint](a-vendors-answer-kept-from-a-tenants-endpoint.md), [a long step](a-vendors-answer-kept-from-a-long-step.md).
