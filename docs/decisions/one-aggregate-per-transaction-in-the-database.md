---
status: open
release: 0.0.1-alpha.3
from: an audit
---

# One aggregate per transaction, held by the database

Open: built in alpha.3 as Postgres triggers on each root's and child's table, and taken out before it shipped (see
[Concurrency, on by default at the aggregate](concurrency-on-by-default-at-the-aggregate.md)). Waits for an app that
needs the writes past the unit of work held.

**Why:** An unversioned operation may change several aggregates by design, each held to its own version, [child
rows](aggregate-parts-as-child-rows.md) included since alpha.5 (each root written before its children, in one order); a
versioned one is held to one by the unit of work, and only a write past it gets around that: raw SQL against a root's
table or a child's, or `ExecuteUpdate` against a root's (one against a child's table is refused).
