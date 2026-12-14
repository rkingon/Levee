# Benchmarks

What the pipeline costs over the same work done by hand.

```sh
dotnet run -c Release --project benchmarks/Levee.Benchmarks -- --filter '*'
```

It starts Postgres 17 in a container, installs Levee's schema and the sample app's table with its isolation policy, and
connects as the least-privilege role the grants describe. Each pair does the same work in one transaction, scoped to one
tenant by row-level security:

- **By hand:** EF on the app's context, `begin`, `set transaction read only` for the read, `set_config('levee.scope', …)`, the
  query or insert, `commit`.
- **The same statements and audit, by hand** (writes only): what the dispatched write sends, both scope settings, the
  `levee_audit_write` call and a raw insert, so what's left between it and the dispatched write is in-process work and
  EF's tracked insert.
- **Dispatched:** the operation through the `Dispatcher`: scope, the access policy, the unit of work (`begin`, read-only,
  both scope settings), admissions, the handler, the audit for the write, `commit`, the outcome.

The host logs nothing (EF logs every command at Information, and writing that to the console would be measured too), and
Postgres runs with `fsync=off`, as Oxbow's benchmarks do: a disk's flush time differs by machine more than anything here.

## Results

Apple M5 (10 cores), macOS 26.5, .NET 10.0.15, Postgres 17 in Docker Desktop, BenchmarkDotNet 0.15.8, 10 warmups and 40
iterations.

| Benchmark | Mean | Error | Allocated |
|---|---:|---:|---:|
| read: EF in a transaction, by hand | 550.7 µs | ±14.8 µs | 85.2 KB |
| read: `notes.list`, dispatched | 548.5 µs | ±7.7 µs | 106.7 KB |
| write: EF in a transaction, by hand | 423.5 µs | ±14.1 µs | 68.5 KB |
| write: the same statements and audit, by hand | 547.3 µs | ±5.4 µs | 76.1 KB |
| write: `notes.create`, dispatched and audited | 780.2 µs | ±13.1 µs | 92.7 KB |

## Reading them

- **A read costs the same dispatched**, within the error (and 21 KB more): authorization, the scope, a DI scope of its
  own and the outcome are in-process, and the round trips are the ones a careful hand-written read makes.
- **A write costs about 360 µs more than the bare insert.** About 125 µs of it is the audit and the second scope setting:
  the statements alone, sent by hand. The other 233 µs is in-process work and EF's tracked insert (`SaveChanges` where the
  by-hand write sends one raw statement); those two aren't measured apart yet.
- **Round trips may dominate.** The same statements and audit by hand cost about 124 µs more than the bare insert: the
  audit's statement, the scope setup that differs between the two, and their transport together. What one round trip
  through Docker Desktop's network costs isn't measured here. A database nearer the app would
  likely pay less for each, which this benchmark doesn't show.
- **Not measured yet:** a subscription's recheck (a read-only unit of work per recheck, every 30 seconds per open
  stream) and jobs (Oxbow's own [benchmarks](https://github.com/rkingon/Oxbow/blob/main/docs/benchmarks.md) cover the
  queue).

## Load

What the pipeline does under load, against Postgres and PgBouncer in front of it: throughput and latency against the
pool's size, what row-level security costs as tenants and rows grow, writes held for a long while, a hot tenant, and
bursts of sign-ins. Separate from the microbenchmarks above, which time one call at a time.

```sh
docker compose -f benchmarks/Levee.LoadTests/compose.yaml up -d
dotnet run -c Release --project benchmarks/Levee.LoadTests -- <scenario> [--duration 30s] [--tenants 10,100,1k,10k]
```

The compose file runs Postgres 17 (port 55432, `fsync=off` as above) and PgBouncer in transaction mode (port 56432). The
runner makes its own database and least-privilege roles there each run, installs Levee's schema, the Sample's tables and
Oxbow's queue with the grants `dotnet levee db` prints, and connects as those roles. One run at a time: it holds a lock on
the server, and refuses a database of that name it didn't make. Each report is printed and written to
`benchmarks/Levee.LoadTests/results/<scenario>-<time>.md` with the machine, the servers' versions and the arguments; `all`
runs every scenario, each on a database of its own. Hosts run in Development, as above: no TLS, and nothing logged. A
Host through PgBouncer declares its app login a transaction pool (`PoolMode=Transaction`) and listens for signals at
Postgres itself (`listen:`), as [an app behind a pooler](deploying.md#behind-a-pooler) does.

- **`isolation`:** on a PgBouncer pool of one server backend, two clients and the dispatcher take turns as the app role,
  alternating tenants, 200 turns. Each scoped read returns exactly its tenant's rows; a read with no scope, straight after
  another tenant's commit on the same backend, returns none; every transaction ran on that one backend. A check that fails
  ends the run with exit code 1. `pool` runs it before any pooled number is reported.
- **`pool`:** a closed loop (`--concurrency`, 64) for each pool size (`--pools`, 4 to 64), direct (Npgsql's pool is the
  limit) and through PgBouncer (its server pool is). Reads (`notes.list`, `teams.get`) on tenants whose rows never change,
  then writes (`notes.create`) on tenants of their own, cleared before the next cell's reads.
- **`rls`:** for each tenant count (`--tenants`) and table size (`--rows`), a point read by id and one tenant's count, by
  hand, as the app role under its scope and as the owner, whom no policy holds: the same statement, the same transaction.
  Each cell's plan, as the app role runs it, is kept with the numbers.
- **`sustained`:** writes for `--duration` (10 minutes), three in ten of them a job enqueued with the write, with Oxbow's
  workers running them. Every ten seconds: latency, the audit's rows and size, the queue by state, dead rows and
  autovacuum on the notes, the audit and the queue. It runs a job end to end first, and measures nothing if that fails.
- **`hot`:** one tenant takes `--hot-share` (0.9) of the traffic on a few notes and one team, run beside the same mix spread
  evenly, so the other tenants' latency is read against what it was without it. The app role's `lock_timeout`
  (`--lock-timeout`, 2s) bounds every wait; waits are sampled from `pg_locks`.
- **`signin`:** bursts (`--bursts`, 50, 200, 1,000) against an identity provider composed in process: a native app's
  guests started at the token endpoint, each refreshed, a tenant's server's client credentials, and people signing in for
  the first time by an emailed code through the provider's pages. Each caller comes from an address of its own, so
  sign-in's limits stay at their defaults.

Through PgBouncer in transaction mode, only the app's operations are pooled. A backend goes to another client between
transactions, so what a session holds goes with it: Oxbow's queue, the product-event drains' session locks and the
subscriptions' `LISTEN` stay on direct connections. The runner's jobs login connects directly, and its pooled Hosts open no
subscription, since a Host listens on its app context's own connection. Levee's scope is the transaction's own setting
(`set_config(..., true)`), which is what lets the operations be pooled; the app's data source sets `No Reset On Close`, so
Npgsql's reset doesn't run on whichever backend PgBouncer hands it.

### Load results

Not run yet.

| Scenario | Cell | ok/s | p50 | p99 | Errors |
|---|---|---:|---:|---:|---|
| pool | direct, pool 16, `notes.list` | | | | |
| pool | PgBouncer, pool 16, `notes.list` | | | | |
| pool | direct, pool 16, `notes.create` | | | | |
| pool | PgBouncer, pool 16, `notes.create` | | | | |
| rls | 10k tenants, 1m rows, tenant count (app / owner) | | | | |
| sustained | first window → last, `notes.create` | | | | |
| hot | cold tenants beside a hot one, `notes.edit` | | | | |
| signin | 1,000 at once, first sign-in by code | | | | |
