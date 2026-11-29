---
status: open
release: 0.0.1-alpha.1
from: app-b
---

# A process that works no queue still checks Oxbow's schema at startup, so it can't start with the database down

Until Oxbow offers a client-only mode, readiness waits on the database.

**Why:** It's Oxbow's to offer, not Levee's.
