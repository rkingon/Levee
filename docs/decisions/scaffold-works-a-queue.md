---
status: built
release: 0.0.1-alpha.3.1
from: a trial
---

# The scaffold works a queue; a missing Oxbow says so

The scaffold works `default`, and the docs say a process with no queue runs none of its jobs. Oxbow's tables with no
`AddLeveeOxbow` are still refused at start, now with the fix of registering it, told apart by the names Oxbow installs,
never by prefix (an app's `oxbow_`-named table is the app's).

**Why:** The scaffold's Host registered Oxbow with no queues, so its jobs never ran, silently. Levee itself still
accepts a process that works no queue: an API node that only enqueues is a real deployment, and one process can't know
whether another works the queue.
