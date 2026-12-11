---
status: open
release: next
from: a consumer
---

# One fill per kept read

Open, for [0.13.0](../roadmap.md#0130) if there's room, else the release after: concurrent misses of a `[Cached]` read under
one key share one run of its handler in a process, and a fill that makes a billed send shares it across replicas, so a
burst of callers pays for one send.

**Why:** each miss runs the handler, so a read that's popular the moment its result expires runs once per caller, and a
billed vendor lookup behind it is billed once per caller.
