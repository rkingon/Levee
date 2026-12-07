---
status: built
release: 0.9.0
from: an audit
---

# A flush from a change-detection callback inside the unit of work's save

Built: the save is marked running from `SaveAsync`'s entry to its end, through the roots' write, the child rows' read-back and
the tracker's refresh, so a flush from a `DetectedAllChanges` handler is refused as one inside the save is, and fails the unit.

**Why:** A flush inside the save was refused once Levee's interceptor had taken what the save writes, but one a
`DetectedAllChanges` handler ran before that point still committed, and [history](aggregate-history.md) missed what the outer
save wrote.
