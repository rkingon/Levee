---
status: open
release: 0.8.0
from: an audit
---

# A flush from a change-detection callback inside the unit of work's save

Slotted into 0.9.0, among the gaps an audit found: the save is marked running from `SaveAsync`'s entry, so a flush from a
`DetectedAllChanges` handler is refused as one inside the save is. Outside what an app following the scaffold writes.

**Why:** A flush inside the save is refused once Levee's interceptor has taken what the save writes, but one a
`DetectedAllChanges` handler runs before that point still commits, and [history](aggregate-history.md) misses what the
outer save wrote.
