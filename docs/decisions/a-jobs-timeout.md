---
status: built
release: 0.0.1-alpha.6.8
from: a consumer
---

# A job that runs longer than a minute (a search, a report, a year's summary)

Built: `JobOptions.Timeout`, how long one run of an operation's job or a process may take before its cancellation token
is signalled, in place of the node's `JobTimeout`; finite, from a millisecond to `JobOptions.MaxTimeout`, refused
otherwise as it's asked. Kept with the job, outside what `Unique` compares, and read by Oxbow's executor and its rescuer
alike. `ProcessContext.HeartbeatAsync` tells the queue a long step is alive. Workers, and every node that may lead
maintenance, are upgraded before producers set one, since an older worker ignores it.

**Why:** Levee's workers took Oxbow's timeout for every job of the node, a minute by default, so a process that computed
for longer was cancelled each attempt and retried until its attempts ran out; the way around it, the node's timeout
raised for everything, takes the bound off every short job too. How long a run may take is a property of the work, known
where it's started, so it's given there. Finite only: an infinite run that dies before its first heartbeat would stay
running for good, and a node's own `JobTimeout` remains where a whole node's work is infinite. A heartbeat doesn't
extend the timeout, as Oxbow's doesn't: the timeout bounds a run; the heartbeat only tells the rescuer it isn't dead.
