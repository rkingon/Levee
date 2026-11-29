---
status: open
release: 0.0.1-alpha.5
from: an audit
---

# A flush from a change-detection callback inside the unit of work's save

Open: hardening, outside what an app following the scaffold writes; then the save is marked running from `SaveAsync`'s
entry.

**Why:** A flush inside the save is refused once Levee's interceptor has taken what the save writes, but one a
`DetectedAllChanges` handler runs before that point still commits, and [history](aggregate-history.md) misses what the
outer save wrote.
