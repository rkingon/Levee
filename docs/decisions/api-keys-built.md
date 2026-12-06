---
status: built
release: 0.8.0
from: apps
---

# API keys: a key table, a hash, an authentication scheme, written by every app

Built: the key table is Levee's (`levee_api_key`: public id, SHA-256 hash, full scope key, access words, `expires_at`,
`revoked_at`, `last_used_at`), reached by the app's role through Levee's functions alone. `IApiKeys` issues a key in a
scope's own write, bound to that scope key whole (mode and all), limited to the access words it's issued and to what its
issuer holds, its id the write's own so a repeat conflicts, and answers it once as the app's `[Secret]` result. The Host's
`.AddLeveeApiKeys()` resolves a presented key by its public id in a read-only unit of Levee's own, compares its hash in
constant time, and makes Levee's claims of it, so the generated mapping makes the same `[SignedIn(Caller.Client)]` record a
registered client's token does; a key that doesn't hold is 401 whichever way it doesn't. Its last use is written once an
hour at most, in a short unit of its own. It works with Levee.Identity's sign-in or without it.

**Why:** ASP.NET Core has no key store and no key handler, so every app wrote a table, a hash, a scheme and an operation
that checked them, each its own way: a slow password hash on a 256-bit secret, a lookup that answered sooner for an unknown
key, a tenant id instead of a scope key so a live key reached test, a `last_used_at` written on every read. A key is
high-entropy, so a fast hash is right and Levee's to choose once; the lookup runs before there's a caller, so it's Levee's
own unit rather than an internal operation every app declares, grants and tests the same way.
