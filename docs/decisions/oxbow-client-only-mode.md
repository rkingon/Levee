---
status: declined
release: 0.8.0
from: app-b
---

# A process that works no queue still checks Oxbow's schema at startup, so it can't start with the database down

Declined: a Host's start checks what its role reaches in its database, and readiness waits on it by design. A process that
works no queue (`AddLeveeOxbow(jobs: null)`) runs Oxbow's start check, but a client-only mode of Oxbow's wouldn't let it
start with the database down: Levee's own check refuses any Host whose database it can't reach
(`PostgresChecks.Unreachable`), queue or none.

**Why:** what a Host may do is decided by what its role reaches (row-level security bound, its grants, the schema it
expects), and a Host that started without reading it would answer its first operations on a guess. Started once the
database is back, it checks them as every Host does; an outage is readiness's to wait out, not the start's to skip.
