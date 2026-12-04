---
status: built
release: 0.0.1-alpha.6.6
from: a consumer
---

# A vendor that reads an action's idempotency key from a query parameter or a member of the body

Built: `[ProviderAction(..., Acts.ByKey)]` names one place for its key: `KeyHeader` (the default, `Idempotency-Key`),
`KeyQuery`, which `WithIdempotencyKey(key)` adds to the query, or `KeyMember`, a top-level member of the body as the
wire names it, which the body carries itself equal to the key `WithIdempotencyKey(key)` is handed. More than one fails
the build (LEVEE023) and stops the app as it composes; a blank one, one on an unkeyed action, or a key header the trace
is written into stops it too. Each is held as the header is: before anything is sent or recorded, the query parameter
set by `WithQuery` or written into the path, and a body that doesn't carry the key or carries another, are thrown; at
the last handler before the wire, on every attempt, the query holds the parameter once, equal to the key, and a body that
carries it leaves as it was written, byte for byte. LEVEE023's key language holds all three, since each is the key
`WithIdempotencyKey` is handed.

**Why:** a vendor holds an endpoint to a key where its reference says it reads one, and ignores it anywhere else: sent in
a header to a vendor that reads the body, every send was a new act at the vendor while Levee held a key nothing read.
Levee doesn't write the key into the body, since the body is the vendor's record, written once by the wire; it holds
the body to carrying it instead, so the key the build judged is the one that's sent. The narrower part of
[the open question](vendor-without-a-header-idempotency-key.md), a vendor with no key at all, stays open.
