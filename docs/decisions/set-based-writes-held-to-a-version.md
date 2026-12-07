---
status: open
release: 0.8.0
from: an audit
---

# Set-based writes held to an expected version

Slotted into 0.9.0, with every write past the unit of work (raw SQL against a root's or a child's table,
[one aggregate per transaction](one-aggregate-per-transaction-in-the-database.md)): an `ExecuteUpdate` of a root's table
held to a caller's `ExpectedVersion`, or refused in a versioned operation.

**Why:** An `ExecuteUpdate` of a root's table runs past the unit of work, so it moves the root's `xmin` but isn't
compared with a caller's `ExpectedVersion`.
