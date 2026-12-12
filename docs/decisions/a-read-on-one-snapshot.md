---
status: built
release: 0.13.1
from: a consumer
---

# A read on one snapshot, and a live stream that outlasts a stale read

Built: every operation that declares only reads runs at repeatable read, so its statements read the one snapshot its
first took, whoever the caller (a guest, a member, the platform, a client): a root and its rows read in two statements
agree. Read only, it takes no row lock, so it's never refused as a serialization failure. A write keeps read committed, as
do the transactions Levee opens apart from an operation (the start's checks, a grant's own writes, the Tool's adoption of
a client), and a read filling a cache kept across scopes, which proves a sealed table's policy after locking the table:
a snapshot taken before the lock would see the policy as it was. A member's or a parent's read the fill sends keeps its
one snapshot, so it proves the table only under a lock a unit it was sent under took before that snapshot, on the same
database: the fill's own, which holds it until the fill ends; elsewhere its proof is withheld. And a live stream's push whose render is refused `store.stale` is rendered again while the push is in hand,
three renders in all, since a push made from one subscription item has no catch-up to make it later; stale every time, the
stream ends for the browser to open again, which `LiveRetry` paces, rather than for good. Only a render's refusal: a
subscription that fails `store.stale` ends with `levee:closed` as before.

**Why:** a read's second statement could see a write that committed after its first. `InputsOfAsync`, which fingerprints a
root loaded by an earlier statement, then found it moved and was refused `store.stale`, and a live stream took that as
final: one write landing mid-render ended a page's updates until it was reloaded.

Not taken: repeatable read asked for per operation. A read that sees two snapshots is wrong whoever reads it, and before
this only members' and parents' reads (and Levee's own) were held to one.
