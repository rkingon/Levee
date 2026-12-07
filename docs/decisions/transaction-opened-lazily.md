---
status: held
release: 0.8.0
from: app-b
---

# A transaction opened lazily, for operations that never touch the database

Held: every operation opens its unit of work, which scopes, audits and commits it, whether or not it reads;
[benchmarks.md](../benchmarks.md) measures what that costs. Reopened when a measurement shows an app's operations
paying for a transaction they never use.

**Why:** [benchmarks.md](../benchmarks.md) measures what an operation costs today.
