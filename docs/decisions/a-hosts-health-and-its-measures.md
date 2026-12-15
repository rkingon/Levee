---
status: built
release: 0.14.0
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

What it measures is on Levee's meter, which the scaffold's exporter already subscribes to, with nothing for the app to
write. `levee.operation.duration` counts operations by outcome and, by `levee.entry`, how each came, so a job's calls and
their failures are told apart from a request's; a `[Cached]` read's carries its `hit` or `miss`, a miss whose handler ran
being a fill. `levee.quota.calls` counts each take of a quota (counted, exceeded, let through uncounted, failed),
`levee.read_cache.writes` what the store took of each fill, and `levee.billed.sends` each billed send's end by provider,
action, outcome and whether the vendor may have received it. Jobs waiting are Oxbow's own `oxbow.queue.depth` and
`oxbow.job.queue_wait`, beside them. Every tag is a name the app declares or one of a fixed set: no tenant, caller,
connection, key or input is ever one ([what an operator watches](../telemetry.md#what-an-operator-watches)).

**Why:** every deploy asks a Host whether it's ready before sending it traffic, and every operator asks what it's doing;
the start's checks answer only once, as it starts. Readiness is ASP.NET Core's own, so an app's checks and Levee's are one
answer, and the orchestrator reads the one convention it already knows. Liveness asks nothing, since a database that's
down would otherwise restart every replica. A leader's lapse or a failed sweep is upkeep every replica shares, so
taking one out of rotation would turn upkeep into an outage. Oxbow says nothing of its producers per process: a queue
nothing has refreshed says this replica's have stopped, but a fresh one doesn't prove they run. (Since 0.15.0 it does, and
readiness asks it: [a queue's readiness from its own status](a-queues-readiness-from-its-own-status.md).) A measure is a count
an exporter aggregates across every replica and keeps under its own retention, so it carries what the app declared and
nothing a caller sent; a queue's backlog is already Oxbow's, by queue, and a second count of it by operation would read
the queue's rows to say what its leader says.
