---
status: held
release: 0.12.1
from: a trial
---

# A partition's write to a row it only reads, answered `scope.violation`

Held, documented on [Postgres](../postgres.md#read-by-a-partition-written-by-the-platform) and tested: on a table
`EnableScopePartitionReadOnly` holds, a partition's raw or set-based `UPDATE` or `DELETE` (EF's `ExecuteUpdate` and
`ExecuteDelete` among them) changes no row and answers that it changed none; a tracked EF update or delete, which expects
its row, fails its save with EF's concurrency exception, which Levee answers `store.stale`; an `INSERT` answers
`scope.violation`. No new trigger, policy or refusal code.

**Why:** row-level security leaves a row a scope may read but not write out of its update and delete, so Postgres reports
no row, not a refusal, and nothing past the policy runs to tell the two apart. A trigger or a policy of another shape
would be a second check on every write to such a table, and a change to what every Host's start holds it to, for an
answer the app avoids by its shape: a client that retries `store.stale` with a fresh read fails the same way, so an app
that writes such a table writes it from a platform operation, never a scope's.
