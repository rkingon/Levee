---
bump: minor
---

## Docs
- **Load results:** [Benchmarks](docs/benchmarks.md#load-results) has the load tests' first full run, on the machine it
  names, and what each number means for an app: the pool's size, PgBouncer in transaction mode, the tenants and rows
  row-level security reads, a hot tenant, sustained writes and bursts of sign-ins. Transaction-pool isolation held.
- **[The scope's policy read once a statement](docs/decisions/the-scope-policy-read-once-a-statement.md):** open; the
  policy reads the scope's settings for every row, which a statement over many of one tenant's rows pays for.

## Repository
- **`benchmarks/Levee.LoadTests`:** every scenario runs. The runner's database is marked by a comment Postgres takes, and
  PgBouncer's version read as its console reports it. `rls` checks what each read returned and has the owner set the
  scope as the app does, so the difference is the policy's. `sustained` runs Oxbow's default 100 workers (4 capped the
  queue at about 40 jobs a second, below what it measures) and drains until nothing waits or runs. `signin` fails unless
  an unreported first burst of each step succeeds, and holds its keys in memory (a certificate's key on macOS signed about
  a hundred times a second for the whole process).
