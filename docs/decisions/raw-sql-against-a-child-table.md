---
status: built
release: 0.9.0
from: the maintainer
---

# Raw SQL against a child table

Built: each child table's triggers (`HoldAggregates`) write its root's row after every statement that inserts, updates or
deletes its rows, so a raw write of a child moves its root's version as a save through the root does. A row moved to another
root, or a root's write a trigger of the app's drops, is refused. `ExecuteUpdate` and `ExecuteDelete` against a child table
stay refused as they're compiled, where the message can name the root to go through.

**Why:** An `update` of a root's row moves its `xmin`, but a raw `insert`, `update` or `delete` of a child's row moved no
version at all, so an edit held to the version from before it committed over it. Levee's own save locks and writes the root
once, and tells the trigger which roots it holds, so a child's write under one isn't a second write of its root.
