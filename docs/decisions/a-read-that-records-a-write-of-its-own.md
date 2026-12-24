---
status: open
release: 0.22.0
from: a trial
---

# A read that records a write of its own

Open: an operation that declares only reads sends nothing that writes: a write its handler sends (an operation of the
app's that records something, a connection marked reconnecting as the read finds its consent gone) is refused before it
runs, answered `internal` (what it sends is held to what it declares), and a write of its own in its read-only unit is
`effects.undeclared`. Asked for: a read that records one write of its own beside what it reads, so an agent's tool that
reads a mailbox can note the reconnect it found without declaring the whole tool a write.

**Why:** not yet, because every way to grant it gives up something a read holds today. Declared a read, the call runs on one
snapshot, takes no row lock, is never refused as a serialization failure, and is answered from a cache or by a member's
read across scopes; a write inside it would need its own transaction (committed whatever the read answers after, so the
read is no longer a read to retry freely) or the read's (no longer read only, so no longer one snapshot). Meanwhile the app
declares the operation a write (`Effects.Write`), which runs at read committed and records what it found in the same
commit; the cost is that the tool is listed and audited as a write. A shape that keeps the read's guarantees needs a write committed
apart from the read, with retry semantics of its own (a job enlisted in the read's unit is in that unit, so it's no such
write): a mechanism to design, decided when a second app asks.
