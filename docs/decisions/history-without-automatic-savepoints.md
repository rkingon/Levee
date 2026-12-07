---
status: open
release: 0.8.0
from: an audit
---

# An aggregate's history without EF's automatic savepoints

Slotted into 0.9.0, among the gaps an audit found: EF's automatic savepoints turned off (`Database.AutoSavepointsEnabled = false`) is refused at start, or the history
reads the update another way, so no update goes unnamed.

**Why:** An update counts only if its row's version moved, and with `Database.AutoSavepointsEnabled` off, a
tracked update after raw SQL inserted the same row in the same transaction leaves `xmin` where the insert put it, so the
update names no aggregate in [the history](aggregate-history.md).
