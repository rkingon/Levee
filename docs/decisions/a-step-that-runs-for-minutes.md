---
status: open
release: next
from: app-a
---

# A process's step that runs for minutes outside the platform

Open, slotted into [0.11.0](../roadmap.md#0110): a step calls a port that runs for minutes (a CLI, a build, a model's
loop), outside any transaction, cancelled with the run, kept alive by `ProcessContext.HeartbeatAsync` and rescued from a
dead node. What it changes in the platform is still an operation it sends.

**Why:** a process's step sends operations, and a vendor's act is an `External` operation's, one transaction. Work that
runs for minutes then holds that transaction, and its connection, open for the whole run, and it compiles.
