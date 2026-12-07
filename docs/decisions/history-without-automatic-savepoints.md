---
status: built
release: 0.9.0
from: an audit
---

# An aggregate's history without EF's automatic savepoints

Built, read another way: every save of the unit of work runs in a savepoint of Levee's own, whether or not EF's automatic
savepoints are on, so each save is a subtransaction and every row it writes takes a new `xmin`. Nothing is refused at start.

**Why:** An update counts only if its row's version moved, and with `Database.AutoSavepointsEnabled` off, a tracked update after
raw SQL inserted the same row in the same transaction left `xmin` where the insert put it, so the update named no aggregate in
the history. The same savepoint covers a save's own write of its roots, so two flushes of one operation leave two versions.
