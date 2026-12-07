---
status: built
release: 0.9.0
from: an audit
---

# Set-based writes held to an expected version

Built, with every write past the unit of work: in a versioned operation, an `ExecuteUpdate` or `ExecuteDelete` of the named
root's row is held by the root table's trigger (`HoldAggregates`) to the caller's `ExpectedVersion`, its first write compared
before it takes the row, and refused `store.stale` when the root moved; one of any other root's row is refused, `internal`.
Outside a versioned operation it moves the root's version, as before.

**Why:** An `ExecuteUpdate` of a root's table runs past the unit of work, so it moved the root's `xmin` but was never compared
with a caller's `ExpectedVersion`. The comparison is the database's, so it holds whatever runs the statement, with no rewrite
of the query.
