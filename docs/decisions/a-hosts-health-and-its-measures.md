---
status: open
release: next
from: the maintainer
---

# A Host's health, and what it measures

Open, slotted into [0.14.0](../roadmap.md#0140): a Host answers liveness and readiness, readiness meaning what it serves
works now (its database reachable as its roles, its queue's leader and producers running, Identity's store and sweep
where it signs people in), composed with ASP.NET's health checks rather than beside them; and the measures an operator
watches (operations by outcome, jobs waiting and failing, quota pressure, kept reads' hits and fills, billed sends) are
emitted where Levee's telemetry already is ([Telemetry](../telemetry.md)). What's exposed to whom, and on which path, is
the release's to design; a health answer names no tenant's data.

**Why:** every deploy asks a Host whether it's ready before sending it traffic, and every operator asks what it's doing;
the start's checks answer only once, as it starts.
