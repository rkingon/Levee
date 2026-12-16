---
bump: patch
---

## Docs
- **[Benchmarks](docs/benchmarks.md#load)' hot tenant is told by its workers:** `--hot-share` splits the workers, each
  keeping to its tenant, not the calls; the run reported is 58 workers on the hot tenant and 6 on six of the others. The
  sustained run's jobs are said to have none remaining failed at the drain, which is what its count reads.

## Repository
- **`hot` reports each group's workers, the tenants they kept to and the calls they completed,** and refuses a
  `--hot-share` that leaves the hot tenant or the others without a worker.
- **`sustained` names its count of failing jobs for what it reads:** those discarded or still failing at the drain.
