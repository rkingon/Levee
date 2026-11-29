---
status: open
release: 0.0.1-alpha.5
from: an audit
---

# An aggregate's history without EF's automatic savepoints

Open. Waits for an app that turns savepoints off; then it's validated at start, or documented beside the version.

**Why:** An update counts only if its row's version moved, and with `AutoTransactionBehavior`'s savepoints off, a
tracked update after raw SQL inserted the same row in the same transaction leaves `xmin` where the insert put it, so the
update names no aggregate in [the history](aggregate-history.md).
