---
status: built
release: 0.9.0
from: the maintainer
---

# A request host's observations drained

Built: a Host that works no queue (`AddLeveeOxbow(jobs: null)`) registers its drains as any Host does, schedules none of
their jobs, and sends what it observes (reads, refusals, a stream's opening and close) on each drain's own role. The
committed side is drained by whichever process works the queues.

**Why:** A drain's committed side is a periodic job, which a Host with no jobs role was refused at start for scheduling, so
a split that gave requests a Host of its own lost every observed event: what's observed is the process's own, and only the
process that served the call has it.
