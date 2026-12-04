---
status: open
release: 0.0.1-alpha.6.3
from: a consumer
---

# An operation held to a parent: an organization's own writes

Open: an organization's own writes (inviting a member, adding a vendor connection) are platform operations, which only
the access policy keeps to one organization. [A parent's rows](a-parent-above-the-partition.md) are read by its
partitions and written by the platform alone.

**Why:** not yet, since a scope at the parent level reaches the durable identity of everything a scope keys:
- **What's kept under the scope's key:** the audit, idempotency keys, billed sends, queued jobs and processes all keep
  it as text. A reserved spelling for a parent's key would let a parent inherit the records and authority of a key
  already stored with that spelling, so each needs the level as data of its own.
- **Change signals** are stamped with the transaction's raw scope.
- **A kept read's coverage** compares partitions, and so would let one parent's read cover another's.
- **LEVEE113 and the catalog** recognize a scope by its key and classify one by how it's declared, so moving an
  operation to the parent level would pass `diff` as no change.
- **Old and new Hosts**, during a rolling deploy, would set different settings.

Each is a decision to make, not a line to add. Converging on this release's design found them all.

Still open for writes after 0.0.1-alpha.6.6, which built [reads at a parent's level and work a parent hands its
partitions](work-handed-from-a-parent-to-one-of-its-partitions.md): a read keeps nothing under a scope's key, so none of
the above stands in its way, and every write is still a partition's or the platform's.
