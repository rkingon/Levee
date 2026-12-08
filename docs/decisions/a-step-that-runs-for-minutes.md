---
status: built
release: 0.11.0
from: app-a
---

# A process's step that runs for minutes outside the platform

Built: a port marked `[Port(RunsLong = true)]` is called from a process's long step,
`context.LongStepAsync<TPort, T>(name, (port, ct) => port.<call>, ct)`, outside any transaction, its adapter resolved for
the step alone, the run kept alive as it goes, cancelled with the run, rescued from a dead node, and its result recorded
and replayed as a step's is. What it changes in the platform is still an operation it sends. The build holds where the
port is called (LEVEE142), what a long step calls (LEVEE143) and that its result carries no secret (LEVEE144)
([A step that runs for minutes](../jobs.md#a-step-that-runs-for-minutes)).

**Why:** a process's step sends operations, and a vendor's act is an `External` operation's, one transaction. Work that
runs for minutes then held that transaction, and its connection, open for the whole run, and it compiled.
