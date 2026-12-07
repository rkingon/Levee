---
status: open
release: next
from: app-a
---

# A running job cancelled by the write that makes it pointless

Open, slotted into [0.11.0](../roadmap.md#0110): `IJobs.CancelAsync`, sent from a handler, held to the jobs of its own
scope and committed with its write, signalling the run's cancellation token on whichever node runs it.

**Why:** a newer request superseding a running one, an undo and a stop each need the running job ended now, not at its
next check. Oxbow's client is no app code's (LEVEE018), so an app polls for it from the job, each its own way.
