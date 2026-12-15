---
status: built
release: 0.15.0
from: the maintainer
---

# A queue's readiness from its own status

Built: a Host's readiness judges its Oxbow queue from what Oxbow 1.1.0 reports of this process (`IOxbowProcessor`),
not from the queue's rows. After Oxbow's worker grants and Levee's worker policy as the jobs role holds them, each of
this process's producers is Unhealthy until it's fetching, once the Host starts stopping, and once it faults (the
exception carried on the check's result), whatever another replica keeps of the queue's rows; the queue's shared leader
is Degraded while Oxbow finds no node holding its lease past a handoff, as [its health](a-hosts-health-and-its-measures.md)
has it. A healthy follower reads its leader present. No timing of Oxbow's is pinned in Levee.
[A Host's health](../deploying.md#a-hosts-health) has it.

**Why:** readiness should fail when this replica's queue stops, not some minutes after a row goes stale; and a check that pins another library's internals breaks silently when they change.
