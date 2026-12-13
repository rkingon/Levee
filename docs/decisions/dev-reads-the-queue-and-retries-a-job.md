---
status: open
release: next
from: the maintainer
---

# The queue under dotnet levee dev: what's stuck, what failed, and a retry

Open, slotted into [0.16.0](../roadmap.md#0160): the checkout's collector reads the queue from the database dev made, as the jobs role, through Oxbow's own client (its list, its get, its retry), and `dotnet levee dev jobs` reads the collector: the jobs pending, running, failed and dead, those stuck, one job's attempts and the call that enqueued it, and a retry ([jobs](../dev.md#jobs)). The collector finds the queue as dev left it, never as a launch says: the jobs role a live launch provisioned, on the container dev made for the checkout (its labels checked, its port read from docker), the role held to the worker's grants and policy and nothing more, so the app's role or the owner named in its place is refused before a row is read. Nothing an app or a handler wrote is shown: not a job's input or metadata, not an attempt's message; an attempt shows how it ended, what it threw by type, and Levee's own code, and an app's own code is read from the attempt's call ([the trace](../dev.md#trace)). Stuck is two minutes without a sign of the run, since Oxbow records no producer's liveness; a running job isn't retried, since Oxbow's retry leaves it alone and taking one back is its rescuer's, with the worker's own timeout and policy. A request to Oxbow for a rescue on demand stays open: one bound to the attempt and an interval it's been quiet for, applied by the leader's rescuer as it decides any other. Not over MCP, as [the collector](a-dev-collector-beside-the-apps-processes.md) isn't, and one stand-in for what the app doesn't own ([the decision](local-development-stands-in-for-what-the-app-doesnt-own.md)).

**Why:** debugging a Worker is mostly what's stuck, what failed and running it again, and an agent reads that at a terminal; the queue's own client keeps Levee from writing Oxbow's state machine a second time.
