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

`--duration` is each cell's, measured after its `--warmup`, so a scenario's time is mostly its cells': `pool` measures
20 (five pool sizes, direct and through PgBouncer, reads then writes) with 5s of warmup each, 11m40s at its 30s and
21m40s at `--duration 60s`, before its seeding and isolation proof; `rls` 64 by default (each tenant count and table
size, its two reads at one worker and at `--concurrency`, as the app role and again as the owner); `hot` two runs;
`sustained` one, then up to two minutes draining its queue. `isolation` and `signin` run by count, not by time. Each
adds its seeding to what its cells take. Nothing is printed while a scenario runs: its report prints, and is written,
once it's done. A first look at the pool, four cells in about four and a half minutes:

```sh
dotnet run -c Release --project benchmarks/Levee.LoadTests -- pool --pools 16 --duration 60s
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
  workers (100, its default) running them. Every ten seconds: latency, the audit's rows and size, the queue by state, dead rows and
  autovacuum on the notes, the audit and the queue. It runs a job end to end first, and measures nothing if that fails.
- **`hot`:** `--hot-share` (0.9) of the workers keep to one tenant's few notes and one team, the rest to the other
  tenants, run beside the same mix spread evenly, so the other tenants' latency is read against what it was without it. A
  worker keeps to its tenant, so the share splits the workers, not the calls: the hot tenant's share of the calls is however
  fast it answers, and the report gives each group's workers, tenants and completed calls. A split that leaves either group
  without a worker is refused. The app role's `lock_timeout`
  (`--lock-timeout`, 2s) bounds every wait; waits are sampled from `pg_locks`.
- **`signin`:** bursts (`--bursts`, 50, 200, 1,000) against an identity provider composed in process: a native app's
  guests started at the token endpoint, each refreshed, a tenant's server's client credentials, and people signing in for
  the first time by an emailed code through the provider's pages. Each caller comes from an address of its own, so
  sign-in's limits stay at their defaults.

Through PgBouncer in transaction mode, only the app's operations are pooled. A backend goes to another client between
transactions, so what a session holds goes with it: Oxbow's queue, the product-event drains' session locks and the
subscriptions' `LISTEN` stay on direct connections. The runner's jobs login connects directly, and a pooled Host listens
on a data source of its own that reaches Postgres (`listen:`). Levee's scope is the transaction's own setting
(`set_config(..., true)`), which is what lets the operations be pooled; the app login declared `PoolMode=Transaction` leaves
Npgsql's reset on close to PgBouncer, so it doesn't run on whichever backend PgBouncer hands it.

### Load results

One run of each, December 2026, on an Apple M5 (10 cores, 24 GB), macOS 26.5, .NET 10.0.15, Postgres 17.12 and PgBouncer
1.26.1 in Docker Desktop (10 CPUs, 7.6 GB), compose's settings (`fsync=off`). The machine was shared: other builds and
tests ran beside it, its load average between 9 and 37, so a cell can move by half between runs; where a scenario ran
twice, its range is given. These are this machine's numbers, for their shape: what grows, what flattens, what holds.

**`isolation`:** held. One PgBouncer server backend served every transaction of 200 turns alternating two tenants, each
turn a scoped read by hand, a read with no scope by the other client and a dispatched `notes.list`, all as
`levee_load_app`. Every scoped read returned exactly its tenant's rows, every read with no scope none, and a write in one
tenant wasn't read in the other.

**`pool`:** 64 workers, a closed loop, 15 seconds a cell; ok/s across two full runs and a rerun of direct 4 and 8. Direct, Npgsql's pool is the size; through
PgBouncer, its server pool is, the app's client pool 72.

| Pool | `notes.list`, direct | `notes.list`, PgBouncer | `notes.create`, direct | `notes.create`, PgBouncer |
|---:|---:|---:|---:|---:|
| 4 | 630–1,040 | 620–990 | 700–1,290 | 900–1,150 |
| 8 | 430–1,720 | 1,400–1,510 | 960–1,980 | 1,570–1,670 |
| 16 | 1,210–1,560 | 1,680–1,740 | 1,330–1,870 | 1,860–2,190 |
| 32 | 1,700–1,960 | 1,730–1,910 | 1,950–2,540 | 2,080–2,130 |
| 64 | 1,510–2,070 | 1,760–1,840 | 2,140–2,770 | 940–2,230 |

`teams.get` ran at `notes.list`'s rate. No call failed. From 16 up, `notes.list`'s p99 stayed between 26 and 86 ms by
either route; at 4 it reached up to 240 ms. The low ends of direct 4 and 8, and of PgBouncer's 64 writes,
are single cells run while the machine was busiest; the rerun of direct 4 and 8 gave their high ends.

**`rls`:** one worker, by hand, the median of 5 seconds; the app role under its scope against the owner, the same
statement in the same transaction. Every read was checked: the point read returned its note, the count its tenant's rows.

| Tenants | Rows | Rows a tenant | Point read, app / owner | Tenant count, app / owner |
|---:|---:|---:|---:|---:|
| 10 | 10,000 | 1,000 | 509 / 475 µs | 663 / 529 µs |
| 10 | 1,000,000 | 100,000 | 528 / 539 µs | 14.11 / 2.85 ms |
| 100 | 1,000,000 | 10,000 | 511 / 484 µs | 2.04 ms / 758 µs |
| 1,000 | 1,000,000 | 1,000 | 551 / 520 µs | 688 / 570 µs |
| 10,000 | 1,000,000 | 100 | 1.38 / 1.50 ms | 1.13 / 1.07 ms |

At 16 workers the shape held: the count of 100,000 rows took 45 ms as the app and 7.5 ms as the owner. The 10,000-tenant
cells ran while the machine was busiest.

**`sustained`:** 32 writers for 5 minutes over 100 tenants, Oxbow's 100 workers on the default queue: 883 `notes.create`
and 378 `notes.create_later` a second; `notes.create`'s p99 was 70 ms in the first 10 seconds and 62 ms in the last,
`notes.create_later`'s 51 and 47 ms. The queue kept up: at most
55 jobs waiting at a sample, 118,151 run (the warmup's among them), none remained failed at the drain, none left once the
writes stopped. From
the warmup to the drain, the audit grew by 96,000 rows (about 53 MiB) a minute; autovacuum ran on the queue's table about once a minute, its dead rows between 100 and 50,000 and
back. An earlier run of 10 minutes with 4 workers didn't keep up: a queue fetches at most once in 100 ms
(`FetchCooldown`), so 4 workers run about 40 jobs a second, and 266,107 were still waiting when it ended.

**`hot`:** 64 workers over 20 tenants for 45 seconds, `lock_timeout` 2s. Spread, the workers were split across all 20
tenants, three or four each. Hot, 58 of the 64 workers kept to one tenant's 8 notes and one team, and 6 to six of the
other 19, one each: the share is of the workers. The table gives, for the operations shown, the successful calls a second
(ok/s, refusals not among them) and the refusals; that run's report had no count of each group's calls.

| Traffic | Operation | ok/s | p99 | Refused `store.stale` |
|---|---|---:|---:|---:|
| spread | `notes.edit`, cold | 366 | 78 ms | 7,831 |
| spread | `teams.add_member`, cold | 88 | 97 ms | 8,383 |
| hot | `notes.edit`, hot | 253 | 37 ms | 10,742 |
| hot | `teams.add_member`, hot | 13 | 228 ms | 10,831 |
| hot | `notes.edit`, cold | 126 | 38 ms | 0 |
| hot | `teams.add_member`, cold | 63 | 57 ms | 0 |

No call waited out `lock_timeout`: the longest sampled lock wait was 302 ms spread and 135 ms hot, with up to 57 sessions
waiting at once. The cold tenants' p99 was lower beside the hot one than spread, but they had 6 workers between them
rather than 60, so the two runs don't isolate what a hot neighbour costs them; what they show is that it didn't hold them
in its locks.

**`signin`:** in process (TestServer), direct, after an unreported burst of 10 of each; tokens signed and encrypted with
RSA keys held in memory. ok/s is a burst's successes over its wall time; the machine was among its busiest.

| Burst | Guest grant | Refresh | Client credentials | First sign-in by code |
|---:|---:|---:|---:|---:|
| 50 | 392/s, p99 127 ms | 476/s, p99 105 ms | 399/s, p99 125 ms | 128/s, p99 392 ms |
| 200 | 404/s, p99 478 ms | 416/s, p99 477 ms | 656/s, p99 300 ms | 143/s, p99 1.38 s |
| 1,000 | 585/s, p99 1.62 s | 432/s, p99 2.28 s | 624/s, p99 1.57 s | 204/s, p99 4.82 s |

Nothing was refused.

### Reading the load

- **Pool size:** throughput rose steeply to a pool of 16 on this machine, by either route, and little and unevenly past
  32; at 4 the callers queued for a connection. Size the app's pool, or PgBouncer's server pool, for
  what Postgres can run at once, not for the callers: they wait their turn in the pool.
- **PgBouncer in transaction mode:** Levee's operations ran through it at about the rate they ran directly, and tenants
  stayed apart on a reused backend. Declare the login `PoolMode=Transaction` and keep the jobs, the drains, sign-in and
  the listener direct ([behind a pooler](deploying.md#behind-a-pooler)).
- **Tenants:** the number of tenants costs nothing measurable; the rows one statement reads under the policy do. A point
  read costs what the owner's does. A count over a tenant's 1,000 rows cost 0.12 ms more than the owner's, over 100,000
  rows 11 ms more: about 0.1 µs a row, the policy read for each row the index finds, which 0.18 reads once a statement
  instead ([the scope's policy read once a statement](decisions/the-scope-policy-read-once-a-statement.md)). Index the
  scope's column, so a read of one tenant's rows finds them without reading the others'.
- **Hot rows:** a hot aggregate serializes its writers. Of two changes to one team at once the second is `store.stale`,
  and the caller reads it again ([aggregates](aggregates.md)); the hot tenant's own refusals rose and its lock waits stayed
  well inside `lock_timeout`.
- **Jobs:** give the queue workers enough to run what's enqueued: a queue fetches at most once a cooldown, so its
  ceiling is about its workers ten times a second. The audit grows with every write (about 580 bytes a row here); plan
  its retention.
- **Sign-in:** hundreds of tokens a second in process. On macOS, a certificate's key (Development's own, loaded from a
  PFX) signed about a hundred times a second for the whole process on this machine, however many asked, so a dev Host's
  sign-in tops out there; the run held its keys in memory to measure sign-in itself.

## Record search

What [a search](search.md) costs against what an app writes by hand, each the whole EF statement as the app's least-privilege
role under the table's scope policy, and what it adds to a write. Levee's figures are of the page as one statement, its rows
read in it; a search now takes the page's keys in that statement and reads its rows (at most 100) by key in a second, not
measured here:

```sh
dotnet run -c Release --project benchmarks/Levee.Benchmarks -- search postgres:17-alpine   # or postgres:16-alpine
```

It starts Postgres in a container (`fsync=off`, 512 MB of shared memory), makes a managed database's roles (a master, an
owner that's no superuser, the app's role), and a million customers: a tenant of 500,000 (`big`) and a thousand of 500, named
from a made-up vocabulary of 3,000 first names and 60,000 last names, skewed, with common real names mixed in; and a tenant
of 100,000 named from about 100,000 distinct words, so a search reads a large vocabulary. The same rows are searched by Levee,
and by hand on a copy: `ILIKE` per word across both fields, ordered and limited, and `pg_trgm`'s `<%` over a GIN index of
trigrams on the name; each by hand as an app writes it (the policy alone holds the tenant) and naming the tenant too, its
column indexed. Each figure is the median of 15 runs after 2 to warm up, each image run alone. A server of the caller's own,
passed as a third argument, is filled once and measured again.

Apple M5 (10 cores), macOS 26.5, .NET 10.0.15, Postgres in Docker Desktop, 20 rows a page.

| Read, Postgres 17 | Levee search | ILIKE by hand | ILIKE, tenant named | trigram by hand | trigram, tenant named |
|---|---:|---:|---:|---:|---:|
| tenant of 500, typo `jonh smth` | 2.7 ms | 31.9 ms | 0.6 ms | 32.1 ms | 1.2 ms |
| tenant of 500, prefix `jo` | 2.0 ms | 33.0 ms | 0.5 ms | 32.0 ms | 0.8 ms |
| tenant of 500,000, typo `jonh smth` | 36.6 ms | 172.4 ms | 177.7 ms | 530.2 ms | 523.6 ms |
| tenant of 500,000, common name `john smith` | 40.4 ms | 178.5 ms | 176.6 ms | 539.7 ms | 542.1 ms |
| tenant of 500,000, two-letter prefix `jo` | 18.0 ms | 164.4 ms | 162.0 ms | 401.7 ms | 402.6 ms |
| tenant of 500,000, one word with a typo `micheal` | 30.0 ms | 178.2 ms | 177.7 ms | 463.0 ms | 472.3 ms |
| tenant of 500,000, `john smith`, a filter keeping 1 in 5 | 39.4 ms | 75.5 ms | 73.7 ms | 538.7 ms | 546.8 ms |
| tenant of 500,000, phone `(555) 0001234` | 12.4 ms | 178.4 ms | 177.5 ms | 507.8 ms | 500.9 ms |
| tenant of 100,000 words, typo `jonh smth` | 52.0 ms | 48.8 ms | 18.6 ms | 133.5 ms | 102.4 ms |
| tenant of 100,000 words, one word with a typo `micheal` | 49.8 ms | 53.1 ms | 20.8 ms | 125.9 ms | 94.6 ms |

| Read, Postgres 16 | Levee search | ILIKE by hand | ILIKE, tenant named | trigram by hand | trigram, tenant named |
|---|---:|---:|---:|---:|---:|
| tenant of 500, typo `jonh smth` | 2.4 ms | 35.3 ms | 0.6 ms | 34.3 ms | 0.9 ms |
| tenant of 500, prefix `jo` | 1.8 ms | 34.5 ms | 0.5 ms | 32.6 ms | 0.9 ms |
| tenant of 500,000, typo `jonh smth` | 36.2 ms | 179.6 ms | 182.9 ms | 536.7 ms | 530.1 ms |
| tenant of 500,000, common name `john smith` | 39.4 ms | 181.6 ms | 178.8 ms | 565.6 ms | 544.3 ms |
| tenant of 500,000, two-letter prefix `jo` | 18.9 ms | 167.6 ms | 166.1 ms | 417.0 ms | 416.5 ms |
| tenant of 500,000, one word with a typo `micheal` | 29.0 ms | 188.6 ms | 185.6 ms | 635.8 ms | 499.7 ms |
| tenant of 500,000, `john smith`, a filter keeping 1 in 5 (under load) | 56.7 ms | 85.6 ms | 81.5 ms | 573.7 ms | 613.5 ms |
| tenant of 500,000, phone `(555) 0001234` (under load) | 14.6 ms | 210.7 ms | 238.6 ms | 534.3 ms | 585.3 ms |
| tenant of 100,000 words, typo `jonh smth` (under load) | 77.4 ms | 55.5 ms | 20.4 ms | 140.2 ms | 109.5 ms |
| tenant of 100,000 words, one word with a typo `micheal` (under load) | 52.7 ms | 65.8 ms | 24.8 ms | 138.0 ms | 102.8 ms |

Rows marked under load were measured while another build pushed the machine's load from about 3 to 9; the same reads on
Postgres 17 show them unloaded.

| Write | searched | unsearched | unsearched, with a trigram index |
|---|---:|---:|---:|
| one row inserted, Postgres 17 | 1.2 ms | 0.4 ms | 0.4 ms |
| 10,000 rows in one statement, Postgres 17 | 830.5 ms | 58.8 ms | 104.8 ms |
| one row inserted, Postgres 16 | 1.9 ms | 0.6 ms | 0.5 ms |
| 10,000 rows in one statement, Postgres 16 | 819.5 ms | 62.2 ms | 120.5 ms |

Filling a million rows after their migration took about 100 seconds (about 10,000 rows a second), a batch per transaction.

### A filter keeping few of a broad search

Where the app's filter keeps less than a page of the best thousand candidates, a search ranks the best 10,000, then the best
100,000 ([why](decisions/search-candidates-capped-answered-as-a-page.md)). Measured whole (every step and the read by key), read
committed, as the app's role, against the build that stopped at a thousand, the two run in turn on one server (two databases,
one a copy of the other), and a tenant of 500,000 rows (`same`, searched alone) sharing the word `member`, a fifth of them `zulu`:

```sh
LEVEE_BENCH_CASES=cap dotnet run -c Release --project benchmarks/Levee.Benchmarks -- search postgres:17-alpine "<a server's connection string>"
```

Postgres 17, the machine's load 5 to 12 from another build; the median of 9 runs after the first, the first in brackets.

| Read, Postgres 17 | a thousand, then stopped | read on to 100,000 | rows, then and now |
|---|---:|---:|---|
| tenant of 500,000, typo `jonh smth` | 37.8 ms | 36.3 to 41.4 ms | 20, 20 |
| tenant of 500,000, two-letter prefix `jo` | 19.0 to 20.0 ms | 19.3 to 19.9 ms | 20 truncated, 20 |
| `jo`, a filter keeping 1% | 19.2 to 19.6 ms | 61.8 to 70.7 ms (102 to 211) | 13 truncated, 20 |
| `jo`, a filter keeping none | 18.9 to 19.3 ms | 180 to 195 ms (275 to 603) | 0 truncated, 0 |
| 100,000 matching `zulu`, a filter keeping none | 164 to 173 ms | 796 to 827 ms (851 to 1,172) | 0 truncated, 0 |
| 100,000 matching prefix `zu`, a filter keeping none | 45 to 48 ms | 427 to 444 ms (439 to 440) | 0 truncated, 0 |
| 500,000 matching `member`, a filter keeping none | 322 to 337 ms | 1,298 to 1,346 ms (1,384 to 1,479) | 0 truncated, 0 truncated |
| 500,000 matching prefix `me`, a filter keeping none | 203 to 215 ms | 918 to 937 ms (915 to 950) | 0 truncated, 0 truncated |

Ranking every candidate, with no ceiling (steps on to 1,000,000), the last two took 4.0 to 4.5 s and 2.4 to 2.7 s: a search box
holding a connection that long is why the ceiling is 100,000. A whole word of five letters or more costs more than its prefix
here because a typo's allowance reads every word of the tenant, 500,000 distinct ones.

Writers at once (the race test of `SearchWriteTests`, Postgres 16 and 17, three seeds each): a table of 5,000 rows in four
tenants over 3,000 skewed words, 8 writers, one write in ten rewriting 20 to 100 rows. All read committed: no deadlock, no
wait on Levee's tables, statements p50 1.8 to 2.0 ms and p99 13 to 19 ms (single rows p99 about 7 ms, the 20-to-100-row
rewrites p99 about 27 ms), against 0.4 and 1.4 to 2.4 ms unsearched. Mixed read committed, repeatable read and serializable:
p99 6 to 12.5 ms, no deadlock on Levee's tables, and 80 to 100 serialization failures per 1,000 transactions from Levee's
tables (the repeatable-read and serializable writers', retried), against none from them read committed.

- **A large tenant:** a search reads Levee's own tables, outside the policy, then its candidates back by key, so it costs what
  its words match, not what the tenant holds: 4 to 15 times faster than ILIKE by hand, which reads every row of the tenant
  whether or not it names it, and finds no typo.
- **A large vocabulary:** a typo or a word inside a word reads every word of the tenant, so a tenant of 100,000 distinct
  words takes about 50 ms, as long as ILIKE by hand over its 100,000 rows; ILIKE naming the tenant is faster there, and finds
  no typo.
- **A small tenant:** a search by hand that leaves the tenant to the policy reads the whole table (about 30 ms here); one
  that names it reads only its rows, under a millisecond, a little faster than Levee's search (about 2 ms), which pays for
  its function and its ranking.
- **A write** pays for its words in its own transaction: about a millisecond for a row, and for a statement of 10,000 rows
  of almost all new words about 14 times what the same insert costs unsearched (about 12,000 rows a second, some 80
  microseconds a row). An update that changes no searched field rewrites nothing of them, and one that changes some
  rewrites only those.

### Words typed together or apart

A word typed as two of a row's, or two typed as one ([why](decisions/search-words-typed-together-or-apart.md)), measured
whole (the page and its read by key), read committed, as the app's role, against the build before it: the same rows in two
databases on one server, one's search functions left as that build made them, the two read in turn so the machine's load falls
on both, in the tenant of 500,000:

```sh
LEVEE_BENCH_BEFORE="<the earlier build's database>" dotnet run -c Release --project benchmarks/Levee.Benchmarks -- search postgres:17-alpine "<this build's database>"
```

Postgres 17, the median of 15 runs each after 2.

| Read, Postgres 17 | the build before | this build | change | rows, then and now |
|---|---:|---:|---:|---|
| one word `smith` | 31.9 ms | 32.7 ms | +3% | 20, 20 |
| two words `john smith` | 50.5 ms | 51.3 ms | +2% | 20, 20 |
| a typo `jonh smth` | 47.3 ms | 47.1 ms | 0% | 20, 20 |
| two-letter prefix `jo` | 18.8 ms | 19.4 ms | +3% | 20, 20 |
| a long word splitting nowhere `bakemarotesi` | 22.5 ms | 23.6 ms | +5% | 0, 0 |
| eight words joining nothing | 183.2 ms | 183.5 ms | 0% | 0, 0 |
| eight syllables, four pairs of them names `jo ba ke ma ro te si na` | 8.6 ms | 12.5 ms | +44% | 0, 0 |
| a word of two common ones `johnsmith` | 29.1 ms | 34.9 ms | +20% | 0, 20 |
| as it's typed `johnsmi` | 36.7 ms | 42.2 ms | +15% | 20, 20 |
| two words of one, a common name `jo nathan` | 42.8 ms | 51.8 ms | +21% | 0, 20 |
| `johnsmith`, a filter keeping none | 29.0 ms | 34.9 ms | +20% | 0, 0 |

A search with no word to split or join costs what it did: a few probes of the scope's words say there's none, and it's read as
before. One with some reads their postings too, and finds what the build before didn't. The generated search runs with JIT off:
its plan's estimate, every split and join priced at the worst, passes Postgres's threshold for compiling a plan, which cost 30 to
400 ms a search where the search itself took 10 to 30.
