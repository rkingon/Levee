---
status: open
release: next
from: the maintainer
---

# A kept read's fill and a migration never wait on each other forever

Open, slotted into [0.14.0](../roadmap.md#0140): a fill of a read kept across scopes holds a share lock on the credential
tables it proves against for as long as its unit runs; a migration asking for an exclusive lock on one queues behind
it; a read the fill sends then asks for its own share lock and queues behind the migration, while the fill waits on that
read. Postgres sees no deadlock in that cycle, and Levee sets no `lock_timeout`, so it stalls until something else times
out. Levee's lock waits are bounded, the read answered as transient (`Unavailable`, retried) rather than left waiting, or
the nested read takes no lock the fill already holds: the release's to design.

**Why:** a deploy's migration is the moment a stall is least visible and most costly; one request holding a fill can
hold the migration and every read behind it.
