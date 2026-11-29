---
status: held
release: 0.0.1-alpha.1
from: app-a
---

# Skip Oxbow's unknown-kind check where a process works some queues and enqueues kinds others work

Register every worker in every process; choose queues per process. A process that works no queue at all skips the check:
built, since it registers no worker to check against.

**Why:** The kind check catches typos at enqueue. Registration is the app's shared composition; which queues a process
works is its deployment.
