---
status: declined
release: 0.8.0
from: app-b
---

# A process that works no queue still checks Oxbow's schema at startup, so it can't start with the database down

Declined: Oxbow's to offer, not Levee's. A process that works no queue (`AddLeveeOxbow(jobs: null)`) still runs
Oxbow's start check, so readiness waits on the database until Oxbow has a client-only mode.

**Why:** It's Oxbow's to offer, not Levee's.
