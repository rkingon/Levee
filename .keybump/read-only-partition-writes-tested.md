---
bump: patch
---

## Repository
- **A partition's EF writes to a table it only reads are tested as they're answered:** `ExecuteUpdate` and `ExecuteDelete`
  change no row, and a tracked update or delete fails its save with EF's concurrency exception, answered `store.stale`
  ([why](docs/decisions/a-read-only-partitions-write-answered-as-it-is.md)).
