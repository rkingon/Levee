---
status: built
release: 0.0.1-alpha.4
from: an audit
---

# No cleanup decides

Every scope Levee makes for a call or a run is one that logs its disposal's failure; workers hold nothing scoped, so
what Oxbow is told is what the run decided.

**Why:** A scoped service throwing as its scope was disposed turned a job's cancellation into a retry and hid a
superseded attempt.
