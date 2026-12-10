---
status: held
release: 0.12.1
from: a trial
---

# A partition's write to a row it only reads, answered `scope.violation`

Held, documented on [Postgres](../postgres.md#setup-as-the-owner) and tested: on a table `EnableScopePartitionReadOnly`
holds, a partition's raw or set-based `UPDATE` or `DELETE` (EF's `ExecuteUpdate` and `ExecuteDelete` among them) changes
no row and answers that it changed none; a tracked EF update or delete, which expects its row, fails its save with EF's
concurrency exception, which Levee answers `store.stale`; an `INSERT` answers `scope.violation`. No new trigger, policy or
refusal code.

**Why:** row-level security leaves a row a scope may read but not write out of its update and delete, so Postgres reports
no row, not a refusal, and nothing past the policy runs to tell the two apart; a trigger or a policy of another shape would
change what a 0.12.0 Host's start holds the table to, in a fix release. A client that retries `store.stale` with a fresh
read fails the same way, so an app that writes such a table writes it from a platform operation, never a scope's.
