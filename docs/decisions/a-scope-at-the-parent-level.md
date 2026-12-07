---
status: held
release: 0.8.0
from: a consumer
---

# An operation held to a parent: an organization's own writes

Held, settled by membership: what this asked for, an organization's own writes (inviting a member, changing a role), is
membership ([a subject in many scopes](a-subject-in-many-scopes.md)), written in a partition's operation by a member
whose role grants it, and committed with that write. A parent's own rows stay the platform's to write
([a parent above the partition](a-parent-above-the-partition.md)), and a write is a partition's or the platform's, never
a parent's.

**Why:** a scope at the parent level reaches the durable identity of everything a scope keys, and each would need the
level as data of its own:
- **What's kept under the scope's key:** the audit, idempotency keys, billed sends, queued jobs and processes all keep
  it as text. A reserved spelling for a parent's key would let a parent inherit the records and authority of a key
  already stored with that spelling.
- **Change signals** are stamped with the transaction's raw scope.
- **A kept read's coverage** compares partitions, and so would let one parent's read cover another's.
- **LEVEE113 and the catalog** recognize a scope by its key and classify one by how it's declared, so moving an
  operation to the parent level would pass `diff` as no change.
- **Old and new Hosts**, during a rolling deploy, would set different settings.

Membership reaches the same keys and needs none of it: it's a partition's. Membership at a parent's level (a member of an
organization reaching every project under it) is [built](membership-at-a-parents-level.md): an organization's own members,
changed by a member's write at its level that writes nothing else and keeps its records as no one's.
