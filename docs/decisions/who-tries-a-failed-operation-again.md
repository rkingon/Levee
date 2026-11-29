---
status: built
release: 0.0.1-alpha.4
from: an audit
---

# Who tries a failed operation again

An External operation is `Idempotent` (LEVEE105, and the start check), true through `Levee.Http` by construction, so one
rule on the descriptor (`MayTryAgain`: a read freely, a write where its repeat is held) serves the client, jobs and
processes, and the runners' special cases went. `Read | External` isn't read-only, so LEVEE105 holds it too.

**Why:** A job retried whatever was transient, so an External operation that charged and then failed charged twice;
patching each runner (the job, the process's last run, cleanup) found another path each round, so the language narrowed
instead. A process runs at least once, so it sends only what may run again, as a job's operation is.
