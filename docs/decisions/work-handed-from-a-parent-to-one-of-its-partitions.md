---
status: built
release: 0.0.1-alpha.6.6
from: a consumer
---

# Work handed from a parent to one of its partitions: a webhook authenticated for an organization, writing into the project its routing chose

Built: a principal held to a parent, `IParentScopedPrincipal`, made where the Host authenticates (a webhook's signature
names the organization's vendor connection). It runs a partition's operation only where the database finds the
partition under that parent as the unit of work pins it, refusing any other `scope.parent` before anything is read, and a
write holds the partition's row of the parent mapping until it commits, so a move waits for it. A read at the parent's
level, `Level = ScopeLevel.Parent`, sees the parent's own rows and none of a partition's (LEVEE124: a read, never a
write, a stream or `[Cached]`). `IPartitionClaims` claims keys across the parent's partitions in the write's own
transaction: an event's, the parent's, kept as a partition moves; a route's, the partition's, dropped as it moves. The
routing stays the app's. Such a caller never enqueues, starts a process, opens a stream or runs across every scope.

**Why:** a consumer's SMS vendor sends every inbound text to one webhook per organization, and the text belongs in one of
the organization's projects, which a conversation's first text and the organization's keywords decide. Routing it as the
platform would read and write every organization's rows with nothing but the route's own filter to hold it; as a
project, the webhook would need to know the project before it read anything. Held to the organization, it reads only the
organization's routes and writes only into its projects, and a redelivery is a duplicate whichever project it lands in.

Not taken:
- **A parent-level write** (the organization's own: a keyword added): [held](a-scope-at-the-parent-level.md), its membership aside ([built](membership-at-a-parents-level.md)), since everything a scope keys (the audit, keys, billed sends, jobs) would need
  the level as data of its own. A read keeps none of those.
- **The policy checking the project's organization:** a lookup per call, outside the transaction, which a move could
  outrun. The database compares the pin it holds instead.
- **Claims in an app's own table:** a route claim must follow the partition's moves, which only the mapping's sync sees,
  and a partition reading another's claims is the cross-partition read row-level security exists to stop.
- **A job or a stream from such a caller:** each runs later, or holds no transaction, so nothing would hold it to the
  parent. Refused in this release.
