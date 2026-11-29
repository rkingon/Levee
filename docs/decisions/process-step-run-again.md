---
status: open
release: 0.0.1-alpha.5
from: an audit
---

# A process's step run again, and what it decides

Open. Waits for an app that needs a step's handler to run once; a key derived from the process and the step is what
would hold it.

**Why:** `ProcessContext.SendAsync` sends a step's operation with no idempotency key, so a run that dies after the step
committed but before `StepAsync` recorded it runs the handler again, and what the handler made fresh (`context.NewId()`,
a send id) is made again: a job it enqueued with that id is a second send, and job uniqueness, opt-in, over live jobs
and including the input, doesn't hold it. The guidance keys a send by what durably names it, which a rerun repeats.
Raised in a review of [the key guidance](key-names-each-distinct-send.md).
