---
status: open
release: next
from: the maintainer
---

# A Host's health, and what it measures

Its health is built: `app.MapLeveeHealth()` answers liveness at `/health/live`, which runs no check, and readiness at
`/health/ready`, which runs every check ASP.NET Core's health checks hold, the app's own among them. Levee's packages
register theirs as they're added: each role the Host connects as reaching the database, its connection judged as an
operation's is; in a process that works the queue, Oxbow's worker grants and policy as the jobs role holds them, each
queue it works refreshed, and the queue's leader; with Levee.Identity, sign-in's store as the identity role reaches it,
and its sweep. What this replica serves not working is Unhealthy (503); upkeep every replica shares stalling (the leader,
the sweep) is Degraded (200). Each probe asks again, so readiness follows a failure the Host started without, and its
recovery. The answer is its status alone, naming no check, role or tenant's row; what failed is logged
([a Host's health](../deploying.md#a-hosts-health)).

Open, slotted into [0.14.0](../roadmap.md#0140): the measures an operator watches (operations by outcome, jobs waiting
and failing, quota pressure, kept reads' hits and fills, billed sends), emitted where Levee's telemetry already is
([Telemetry](../telemetry.md)).

**Why:** every deploy asks a Host whether it's ready before sending it traffic, and every operator asks what it's doing;
the start's checks answer only once, as it starts. Readiness is ASP.NET Core's own, so an app's checks and Levee's are one
answer, and the orchestrator reads the one convention it already knows. Liveness asks nothing, since a database that's
down would otherwise restart every replica. A leader's lapse or a failed sweep leaves every replica degraded alike, so
taking one out of rotation would turn upkeep into an outage. Oxbow says nothing of its producers per process: a queue
nothing has refreshed says this replica's have stopped, but a fresh one doesn't prove they run.
