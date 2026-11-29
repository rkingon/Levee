---
status: open
release: 0.0.1-alpha.5
from: the maintainer
---

# Raw SQL against a child table

Outside the version, as against a root's table, and said in [aggregates.md](../aggregates.md#bypasses), with what a
save answers when it lands between an operation's load and its save. `ExecuteUpdate` and
`ExecuteDelete`, which the model sees, are refused against a child table. Waits for an app that needs raw writes of
child rows.

**Why:** An `update` of a root's row moves its `xmin`, so EF's next write of it is stale, but a raw `insert`, `update`
or `delete` of a child's row moves no version at all. A trigger per child table writing its root's row would close it;
that's alpha.3's design taken out (see [one aggregate per
transaction](one-aggregate-per-transaction-in-the-database.md)).
