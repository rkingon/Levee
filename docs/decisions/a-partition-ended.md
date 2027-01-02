---
status: built
release: next
from: the maintainer
supersedes: an-organization-wound-down
---

# A partition ended, its last owner included, so a person can close their own account

Built: `IMemberships.EndAsync()`, from the partition's own write declaring `EndsPartition = true` (LEVEE293), ends Levee's
rows of it in every scope of it (its members, the top role's last holder included, its tenant roles, its route claims, its
connections' OAuth grants and attempts, and each installed module's) and writes its tombstone, `levee_partition_ended`.
The app's rows go in the same write: removed by its handler, or kept or removed as the owner's migrations declare
(`KeepAfterEnding(table, reason, KeptFor.Days(n) | KeptFor.Ever)`, `RemoveAtEnding(table)`, recorded in
`levee_partition_disposition`); one left in a table held to a scope and undeclared fails the write, the tables named in the
log alone. Refused, changing nothing, under a parent (`scope.partition_held`), and outright from any write but the
partition's own declaring it, at its key, by a caller bound to all of it. From the commit every unit of work in it is
refused (`scope.ended`), the Tool's grant and a mapping under a parent too; its key never comes back
([A partition ended](../security.md#a-partition-ended)).

The shapes later work builds on:

- **The fence.** `levee_partition_fence(key, mode)`, in every scoped unit's opening batch: `'read'` checks the tombstone in
  the read's snapshot, `'shared'` holds the partition (`pg_advisory_xact_lock_shared` on `levee_partition_ended:<partition>`)
  then checks it in a fresh statement, `'exclusive'` is the ending's, polled with `pg_try_advisory_xact_lock` for up to ten
  seconds (then `store.contention`) and never queued, then the mapping's lock shared. No exclusive waiter is ever queued, so
  a shared request beside a holder (a write sent from inside a write, a transaction beside one) is never held up by an
  ending waiting. Anything else that takes the partition exclusively polls the same way, through this function.
- **Writers outside a scoped unit** take it shared first, at read committed: `LeveeOwner.GrantMembershipAsync` and
  `AdoptClientAsync` do; a platform-named issue or redemption (API access' credentials and receipts) calls
  `levee_partition_fence(<scope key>, 'shared')` the same way. A writer beside a unit's transaction calls
  `levee_partition_unended(<key>)`, which defers to its caller where the caller is the ending (`levee.beside_of`, its
  backend): it holds the ending's marker (`levee_partition_ending:<partition>`) shared until it commits, so the caller's
  `EndAsync` waits for it (polled, up to ten seconds, then `store.contention`: one left open by the ending's own handler is
  an in-process wait Postgres sees no cycle in) and ends what it wrote, and once `EndAsync` holds the marker it's refused.
- **A module's part.** Each module keeping a partition's rows (`api_access`, `inbound`, `invitations`, `plans`, `webhooks`)
  defines `levee_partition_end_<module>(p_partition text) returns void`, security definer, granted to no one; core calls it
  inside the ending, after its own rows and before the tombstone. It ends its rows of the partition and every subscope; to
  refuse, it raises `LVP04` with the message saying what holds the partition (completing "The partition … ") and the hint
  its fix, which the caller is answered as `scope.partition_held` and everything the ending changed rolls back. A module
  installed (its `levee_module` row, or a table of its) without its function refuses every ending (0A000, the fix in the
  hint). Its issue and invite functions call `levee_partition_fence(<key>, 'shared')`, so nothing is issued into an ended
  partition, nor after `EndAsync` in the same write. Identity and Events keep no partition's rows and take no part.
- **The registry.** `levee_partition_disposition (relation regclass, name, disposition 'kept' | 'removed', reason, kept_for
  interval, declared_at)`, a declaration holding only while `to_regclass(name) = relation`; `kept_for` null is declared
  none. With the tombstone's `ended_at`, it's what expiring a kept table's rows reads.
- **The discovery.** `levee_partition_tables()` and `levee_partition_rows(...)`, founding's look for anything written and
  the ending's look for anything left, shared. `levee_partition_left(partition)` answers each table, not declared kept,
  still holding its rows; a deferred trigger on the tombstone runs it again at COMMIT, so no ending commits unfinished.

What a nested write or a beside writer can't lose, and the ending's own vendor call before it ends, were a consumer's
requirements. A removed table's rows go only where no row references them through a foreign key into it or any table
inheriting from it, so no cascade reaches a row the owner didn't declare.

**Why:** a person who's the only member of their own account couldn't leave it: `scope.last_owner` refuses the last owner's
revoke, and `EndParentAsync` is an organization's. The ending is Levee's because the rows are, and the app's rows are its
own to declare, kept for a reason and a period or removed, since Levee deletes nothing it wasn't told to. The tombstone
keeps the key from coming back, as a founding refused it already (`scope.taken`) once anything was written there.
