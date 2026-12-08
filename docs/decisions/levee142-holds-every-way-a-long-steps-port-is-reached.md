---
status: open
release: 0.11.0
from: an audit
---

# LEVEE142 held to every way a long step's port is reached

Open, slotted into [0.12.0](../roadmap.md#0120): LEVEE142 follows a long-running port through a base interface it's
handed as, requires its task awaited, allows `nameof` in a capture, and the catalog generator reads a step's name by its
parameter rather than its position.

**Why:** 0.11.0's release audit found each in its third round on LEVEE142, after two rounds of narrower fixes; a rule
that can be walked around lets the wrong shape compile, so the rule's model of a port's reach gets one design.
