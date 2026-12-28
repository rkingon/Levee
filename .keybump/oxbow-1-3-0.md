---
bump: major
---

## Upgrading
- **Oxbow 1.3.0, and its schema version 4, applied before the modules and the grants:** Levee inserts, cancels and retries a
  job through the functions version 4 adds (`oxbow_job_insert`, `oxbow_job_cancel`, `oxbow_job_retry`) and writes Oxbow's
  queue by hand no more. An app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or `Oxbow.DataProtection` in its own
  `Directory.Packages.props` pins 1.3.0, which `Levee.Oxbow`, `Levee.Inbound` and `Levee.Testing` take. In order:
  1. The tool and the packages to 0.27.0.
  2. Oxbow's version 4. A Tool that runs `LeveeJobsSchema.Create()` every deploy (the scaffold's,
     [the Tool, whole](docs/postgres.md#the-tool-whole)) applies it itself, nothing to add. An app whose own migrations
     install Oxbow's tables adds a migration, `migrationBuilder.Sql(LeveeJobsSchema.Create())`, which applies Oxbow's
     migrations past the version installed; not a range of `OxbowSchema.GetMigrations`, which fails on a fresh database an
     earlier migration already took to version 4. A queue at another table prefix runs, once, against each database at version 3, the SQL of
     `OxbowSchema.GetMigrations(3, 4, "public", "<prefix>")`: a repair as the owner, never a migration a fresh database replays.
  3. The Tool's modules and grants, as every deploy (`LeveeSchema.Modules`, `LeveeSchema.Grants`, `LeveeJobsSchema.Grants`).
  4. The Hosts.

  Version 4 adds three functions and changes no table, and Oxbow 1.2 runs on it, so 0.26 Hosts keep working beside 0.27's
  through the rollout; `LeveeJobsSchema.Create()` also runs Levee's guard again, as it does every deploy. Without version
  4, the inbound module's install, `LeveeJobsSchema.Grants` (and `dotnet levee db grants --jobs-role`), a Host's start,
  `dotnet levee dev` and `LeveePostgres.StartAsync` each refuse, naming step 2, and the deploy commits nothing, so 0.26's
  functions stay as they were ([From 0.26 to 0.27](docs/deploying.md#from-026-to-027)).

## Levee.Oxbow
- **A job an operation enqueues to run now starts once the operation commits:** a busy queue no longer leaves it waiting up
  to a second for the queue's poll (`FetchPollInterval`). The cost is the enqueueing write's: each new job it enqueues to
  run now (`IJobs.EnqueueAsync`, `StartAsync`; not one `RunAt` later) sends its NOTIFY in the operation's transaction, a
  round trip of its own, where 1.2.1 sent at most one a queue per `FetchCooldown` (100 ms by default) from each process,
  decided as it inserted; and Postgres commits notifying transactions one at a time, so many enqueueing writes at once
  commit more slowly: an operation enqueueing one new job ran 9% fewer a second from one caller, 13% from 16 and 26% from
  64, on one laptop's Postgres 17 ([Oxbow's own](https://github.com/rkingon/Oxbow/blob/v1.2.2/docs/benchmarks.md#reading-them)).
  A write that enqueues nothing pays nothing.
- **A unique insert that meets a job waiting to run wakes its queue too (Oxbow 1.3):** its row is locked until the insert
  commits, so a fetch meanwhile passed it by. Such duplicates, a drain's woken run or a periodic run meeting the one queued,
  commit more slowly when many arrive at once: Oxbow measured about 1,500 a second from one writer, unchanged, 5,800 to
  3,800 from 8 and 8,200 to 3,300 from 32 ([Oxbow's own](https://github.com/rkingon/Oxbow/blob/v1.3.0/docs/benchmarks.md#reading-them)).
  An `IJobs` enqueue that Levee answers with its caller's job already queued sends nothing, as before.
- **A job staff retry starts as the retry commits**, rather than at the queue's next poll, and a job at Oxbow's ceiling of
  32767 attempts is answered `Spent` by Oxbow's retry, as before.
