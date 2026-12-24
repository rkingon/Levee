---
status: open
release: 0.22.0
from: a trial
---

# A read that waits on a lock sees what committed while it waited

Open: an operation that declares only reads runs at repeatable read ([its decision](a-read-on-one-snapshot.md)), so every
statement reads the snapshot its first took. A read that waits on a lock first (another call's refresh of the same
connection, held by an advisory lock or a row the write holds) then reads what that call wrote sees the snapshot from
before it waited, not what committed meanwhile. Asked for: a read that waits on a lock and then reads what the lock's
holder committed.

**Why:** not yet, because a read's one snapshot is what keeps its statements agreeing with each other, and a read that
took a second snapshot after its wait would be two reads in one, which is the bug its decision fixed. A wait inside
the unit can't hold both: its first statement takes the snapshot, the wait included, and Levee reads the scope before the
handler runs. The shape that would is a wait Levee takes before it opens the read's unit, declared on the contract, which
names the lock there and which no app has asked for twice. Meanwhile the app declares
such a read a write (`Effects.Write`) that writes nothing: it runs at read committed, so each statement after the wait sees
what committed before it; the cost is that it's listed and audited as a write.
