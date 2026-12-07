---
status: open
release: 0.8.0
from: an audit
---

# One aggregate per transaction, held by the database

Slotted into 0.9.0, with every write past the unit of work: what alpha.3 built as triggers and took out (see
[Concurrency, on by default at the aggregate](concurrency-on-by-default-at-the-aggregate.md)) comes back in the shape
that holds a versioned operation to one aggregate whatever writes it, [raw SQL against a child
table](raw-sql-against-a-child-table.md) and [set-based writes](set-based-writes-held-to-a-version.md) included.

**Why:** An unversioned operation may change several aggregates by design, each held to its own version, [child
rows](aggregate-parts-as-child-rows.md) included since alpha.5 (each root written before its children, in one order); a
versioned one is held to one by the unit of work, and only a write past it gets around that: raw SQL against a root's
table or a child's, or `ExecuteUpdate` against a root's (one against a child's table is refused).
