---
status: built
release: 0.0.1-alpha.5
from: an audit
---

# The app's role reads and changes every tenant's queued jobs

Oxbow works its queue as a role of its own, the jobs role, on a data source of its own (`AddLeveeOxbow(jobs, ...)`,
`ConnectionStrings:Jobs`), and reaches none of the app's tables. The app's role only enqueues: it inserts one of Levee's
jobs, which must name the caller its operation's unit of work runs as (subject, system, and a scope that caller may run
in), and sees only the jobs its own transaction inserted; a unique job's live duplicate is named by its id alone. The
worker cancels a job whose envelope names anyone but who its row says enqueued it, and app code holding Oxbow's client
fails the build (LEVEE018). Start refuses each setup that undoes it.

**Why:** Oxbow's tables have no row-level security, and its enqueue reads back the row it writes, so a role that can
enqueue could read every tenant's queued inputs, steps and outcomes, and write a job that runs as anyone. Separating
the roles is how Levee already keeps the owner apart from the runtime role; the policies on `oxbow_job` hold the one
statement Oxbow's enqueue runs to the transaction's own rows and its own caller, with Oxbow unchanged.
