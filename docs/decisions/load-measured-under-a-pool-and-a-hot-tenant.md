---
status: open
release: next
from: the maintainer
---

# Load measured under a pool, a hot tenant and a burst of sign-ins

Open, slotted into [0.16.0](../roadmap.md#0160): `benchmarks/Levee.LoadTests`, beside the microbenchmarks, runs the
pipeline under load against compose's Postgres and PgBouncer in transaction mode, and writes each run's numbers as
markdown. It proves first that transaction pooling keeps tenants apart: on one reused server backend, alternating tenants
as the app role, each read returns exactly its tenant's rows, and a read with no scope after another tenant's commit
returns none. Then throughput and p50/p99 against the pool's size, direct and pooled; row-level security's cost from 10 to
10,000 tenants and to a million rows, against the owner running the same statement; writes held for minutes, with the
audit's and the queue's growth, autovacuum and latency drift; a hot tenant under a bounded `lock_timeout`, against the
same mix spread evenly; and bursts of guests, refreshes, client credentials and first sign-ins by code.
[Benchmarks](../benchmarks.md#load) has how to run it; the results table stays empty until the first run.

Through PgBouncer, only the operations are pooled: Oxbow's queue, the drains' session locks and `LISTEN` stay direct. A
Host listens for signals on its app context's own connection, so one whose app login goes through a transaction pool opens
no subscription; a source for `LISTEN` apart from the operations' isn't built, and nothing here changes Levee's code.
A first sign-in through a provider the app supplies (`Provisions`) isn't measured: it needs a stand-in for an external
OpenID provider in the runner.

**Why:** every app on Levee runs behind a pooler sooner or later, with more tenants and rows than its tests hold; what
the pipeline costs there, and that pooling can't carry one tenant's scope into another's transaction, should be measured
once here, not guessed by each app.
