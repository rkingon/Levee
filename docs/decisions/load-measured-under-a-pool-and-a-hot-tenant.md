---
status: built
release: 0.16.0
from: the maintainer
---

# Load measured under a pool, a hot tenant and a burst of sign-ins

Built: `benchmarks/Levee.LoadTests`, beside the microbenchmarks, runs the pipeline under load against compose's Postgres
and PgBouncer in transaction mode, and writes each run's numbers as markdown. It proves first that transaction pooling
keeps tenants apart: on one reused server backend, alternating tenants as the app role, each read returns exactly its
tenant's rows, and a read with no scope after another tenant's commit returns none. Then throughput and p50/p99 against
the pool's size, direct and pooled; row-level security's cost from 10 to 10,000 tenants and to a million rows, against
the owner running the same statement; writes held for minutes, with the audit's and the queue's growth, autovacuum and
latency drift; a hot tenant under a bounded `lock_timeout`, against the same mix spread evenly; and bursts of guests,
refreshes, client credentials and first sign-ins by code. [Benchmarks](../benchmarks.md#load) has how to run it and [the
first full run's numbers](../benchmarks.md#load-results), on the machine it names. Isolation held.

Through PgBouncer, only the operations are pooled: Oxbow's queue, the drains' session locks and `LISTEN` stay direct, a
pooled Host given a listener of its own that reaches Postgres (`listen:`, [behind a
pooler](../deploying.md#behind-a-pooler)). What the run found in Levee itself is [the scope's policy read once a
row](the-scope-policy-read-once-a-statement.md), open. A first sign-in through a provider the app supplies
(`Provisions`) isn't measured: it needs a stand-in for an external OpenID provider in the runner.

**Why:** every app on Levee runs behind a pooler sooner or later, with more tenants and rows than its tests hold; what
the pipeline costs there, and that pooling can't carry one tenant's scope into another's transaction, should be measured
once here, not guessed by each app.
