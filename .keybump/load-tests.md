---
bump: minor
---

## Docs
- **Load tests:** [Benchmarks](docs/benchmarks.md#load) has how to run `benchmarks/Levee.LoadTests` against Postgres and
  PgBouncer in transaction mode (its compose file beside it), what each scenario measures (the pool's size, row-level
  security against tenants and rows, sustained writes, a hot tenant, sign-in bursts) and an empty results table until
  the first run. Through PgBouncer only the operations are pooled: the app login is declared `PoolMode=Transaction`, and
  Oxbow's queue, the drains' locks and `LISTEN` (`listen:`) stay on direct connections
  ([load measured under a pool](docs/decisions/load-measured-under-a-pool-and-a-hot-tenant.md)).

## Repository
- **`benchmarks/Levee.LoadTests`:** `dotnet run --project benchmarks/Levee.LoadTests -- <scenario>` for `isolation`,
  `pool`, `rls`, `sustained`, `hot`, `signin` or `all`; it proves transaction-pool isolation before reporting any pooled
  number, and exits 1 if it doesn't hold.
