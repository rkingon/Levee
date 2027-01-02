---
status: built
release: 0.37.0
from: the maintainer
---

# A person deletes their own account, and the tenant of one with it, in one write

Built: `ICallerAccount.EndAsync()`, from the person's own write, ends the account of the caller alone: their memberships of every
partition and organization removed in the same transaction, then sign-in's ending of the account
([its decision](an-account-ended-is-refused-everywhere-from-its-commit.md)), the rest erased after the commit. It works with or
without the tenant's ending (`IMemberships.EndAsync`, [a partition ended](a-partition-ended.md)) in the same write, in either order.
Only the person, their own token validated by Levee for that very request and sent by their own client over Levee's routes; a
delegate, staff, a guest, a key, a client, a job or a process, a write sent from inside another, an assistant's or an MCP call
is refused `account.person_only`. `ICallerAccount.JudgeAsync()`, awaited first in the handler, refuses every caller and every
deployment the ending would (the person alone, the schema, grants and sign-in store of this release), changing nothing and
holding no lock, so what no rollback reaches (a vendor's act) is never done for a caller or a deployment it refuses;
`EndAsync` judges the same again, and what only ending judges (the last owner, contention, the tenant's own refusals, the
provider's proof that it reaches the app's database) comes after. The top role is judged as the write commits, what
organizations give counted and the partition the write ends left out: the last owner elsewhere fails the write
`scope.last_owner`, everything rolled back. From the commit every way a membership is made (a grant, an acceptance, a founding, the Tool's) refuses the subject `account.ended`, one that
waited on the ending included, by a trigger on the membership tables reading the subject's record after its lock. Refused,
nothing changed, where the schema or grants are older; every validating Host, writer and queue worker runs this release first
([An account ended by its person](../security.md#an-account-ended-by-its-person)).

The order, fixed: each partition left is held from its own ending (its fence, shared) and from a move (its mapping), then the
organizations' turns (one a write at an organization's level holds from its pin first), then the partitions', each in key order,
then the subject; every hold polled and never queued, so two endings holding what the other wants end in `store.contention`
rather than wait on each other.

Not built, each open: [staff deleting another person's account](staff-deleting-another-persons-account.md),
[restoring one](restoring-a-deleted-account.md), [a grace period before it ends](a-grace-period-before-an-account-ends.md).

**Why:** a person whose account is a tenant of one couldn't leave: `scope.last_owner` refused the last owner, and no public call
ended a Levee.Identity account. The ending is the caller's own, derived from the evidence their token is, because a subject passed
in is one anyone could name. Memberships go in the same transaction, judged at its commit, so no partition is left ownerless and
a rollback leaves nothing half-done; the subject's record and its lock keep a membership made beside it from outliving it.
Judging is its own call because a handler's act at a vendor comes before the ending and no rollback reaches it: judged only
inside `EndAsync`, an assistant's or an MCP call, or a Host from before, would remove what the vendor keeps and then be refused.
