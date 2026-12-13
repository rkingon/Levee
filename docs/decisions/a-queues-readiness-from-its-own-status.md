---
status: open
release: next
from: the maintainer
---

# A queue's readiness from its own status

Open, slotted into [0.15.0](../roadmap.md#0150): a Host's readiness judges its Oxbow queue from the queue's rows, pinning two of Oxbow's internal timings (its
leader's lease and its queue refresh), so a fresh row can't prove this replica's producers are running. Oxbow answers
its own per-process status (leader held, producers running, last tick), and readiness asks it.

**Why:** readiness should fail when this replica's queue stops, not some minutes after a row goes stale; and a check
that pins another library's internals breaks silently when they change.
