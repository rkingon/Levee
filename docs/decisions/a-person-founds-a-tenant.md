---
status: built
release: 0.8.0
from: a trial
---

# A person who signed in creates a tenant of their own and becomes its owner

Built: the app's founding write declares `Joins = Join.Found`, an `IScopedOperation` keyed by the new partition, whose key
the app picks. As its unit of work opens, before anything reads and after the partition's turn, the caller (an
`IMemberPrincipal`) becomes the partition's top role and the transaction is pinned to it, so the handler's own write is in
the new partition, by its owner, and commits or rolls back with the membership. A partition with a member, or in which any
write was audited, is `scope.taken`; the founder's retry under its key is answered as it was. Only a person joins: a guest
verifies first, and a credential or the platform is `scope.member`. The access policy decides who may found. LEVEE129
holds the declaration to a partition's write. The Tool's `LeveeOwner.GrantMembershipAsync` stays for a tenant the platform
seeds.

**Why:** self-serve sign-up is the first thing a multi-tenant product does, and a person couldn't grant themselves into a
partition they didn't belong to: a membership is changed only from a partition's write, which refused them before the
handler ran. The workaround, a second operation as the platform, committed apart from the founder's write and decided
"taken" by a read with no turn. A declaration the unit of work acts on as it opens keeps the founding and its write one
transaction, with no window in which a handler runs unpinned, and a key collision decided by the database under the
partition's turn.
