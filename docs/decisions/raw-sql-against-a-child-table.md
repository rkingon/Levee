---
status: open
release: 0.8.0
from: the maintainer
---

# Raw SQL against a child table

Slotted into 0.9.0, with every write past the unit of work ([one aggregate per
transaction](one-aggregate-per-transaction-in-the-database.md)): a raw write of a child's row moves its root's version.
Until then it's outside the version, as against a root's table, and said in [aggregates.md](../aggregates.md#bypasses);
`ExecuteUpdate` and `ExecuteDelete`, which the model sees, are refused against a child table.

**Why:** An `update` of a root's row moves its `xmin`, so EF's next write of it is stale, but a raw `insert`, `update`
or `delete` of a child's row moves no version at all. A trigger per child table writing its root's row would close it;
that's alpha.3's design taken out (see [one aggregate per
transaction](one-aggregate-per-transaction-in-the-database.md)).
