---
status: open
release: next
from: the maintainer
---

# A queue's readiness from its own status

Open, slotted into [0.15.0](../roadmap.md#0150): a Host's readiness judges its Oxbow queue from the queue's rows, pinning two of Oxbow's internal timings (its leader's lease and its queue refresh), so a row another replica keeps fresh can't show that this replica's producers stopped. Once Oxbow reports whether this replica's producers are running, stopped producers make the replica Unhealthy even while another keeps the queue's row fresh; loss of the queue's shared leader stays Degraded, as [its health](a-hosts-health-and-its-measures.md) has it.

**Why:** readiness should fail when this replica's queue stops, not some minutes after a row goes stale; and a check that pins another library's internals breaks silently when they change.
