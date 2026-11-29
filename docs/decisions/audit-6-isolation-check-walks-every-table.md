---
status: built
release: 0.0.1-alpha.1
from: an audit
---

# The sixth independent audit's findings

The isolation check walks every table EF writes (split, beside a view, through the search path) and fails on one it
can't find; an injected connection or data source is LEVEE018; any exception from an input's own type is
`input.invalid`; a result is serialized before the commit; `store.stale` and `store.invalid_value` for refusals that
aren't transient; recorders bounded however they block; indexers count for LEVEE016; bound MCP inputs in any casing;
check goes on past a generator finding.

**Why:** The same stance as [the second audit's](audit-2-runtime-guard-and-database-stamped-audit.md): each claim a
probe could still falsify is held now, by a test that fires and one that doesn't, or restated as exactly as strong as
the code.
