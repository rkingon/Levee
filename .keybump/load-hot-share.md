---
bump: patch
---

## Docs
- **[Benchmarks](docs/benchmarks.md#load)' hot tenant is told by its workers:** `--hot-share` splits the workers, each
  keeping to its tenant, not the calls; the run reported is 58 workers on the hot tenant and 6 on six of the others, its
  table the successful calls a second of the operations shown. The sustained run's jobs are said to have none remaining
  failed at the drain, which is what its count reads.

## Repository
- **`hot` reports each group's workers, the tenants they kept to and every call they completed,** a call that threw
  included (each step keeps the worker that sent it), and refuses a `--hot-share` that leaves the hot tenant or the others
  without a worker.
- **`sustained` counts every job discarded or waiting to be retried at the drain,** a first attempt's retry included.
