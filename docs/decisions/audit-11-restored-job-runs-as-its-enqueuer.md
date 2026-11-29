---
status: built
release: 0.0.1-alpha.1
from: an audit
---

# The eleventh independent audit's findings

A restored job runs only as the subject and scope that enqueued it; the SSE recheck compares against what it read as the
stream opened; a recheck's own lookup failing ends the stream with `caller.unconfirmed`; LEVEE104 follows a subscription
input's derived types and skips ignored members; LEVEE018 judges public constructors alone; `generate` escapes line
breaks.

**Why:** The same stance as [the second audit's](audit-2-runtime-guard-and-database-stamped-audit.md): each claim a
probe could still falsify is held now, by a test that fires and one that doesn't, or restated as exactly as strong as
the code.
