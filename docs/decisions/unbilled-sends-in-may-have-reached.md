---
status: built
release: 0.9.0
from: a trial
---

# A job's discard says nothing reached the vendor after a keyed send it handed over

`JobDiscarded.MayHaveReached` counts an unbilled send that changes the vendor (`Acts.ByKey`, `Acts.Idempotently`, through a
provider or a tenant's endpoint) as well as billed sends and effects done once: a job's or process's run marks its job as
each such send is handed to the wire, committed beside the run, held to its attempt and caller. Reads, and sends Levee
refused before the wire, never set it.

**Why:** the discard is how an app tells its users whether something went out; a keyed mail whose answer was lost may well
have been sent, and reading `false` there said it wasn't.
