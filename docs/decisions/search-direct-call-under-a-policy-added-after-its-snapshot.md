---
status: held
release: next
from: a proof of record search
---

# A direct call to `levee_search` from a snapshot older than a policy added to its table

Held: a restrictive policy added to a searched table after a caller's snapshot was taken (a repeatable read or serializable
transaction begun before it) isn't seen by that caller's direct call to `levee_search` until its next snapshot. Under a policy
`to` the app's role it can answer the key and rank of a row the new policy hides; under one `to public` it can answer
truncated, with no key. `SearchAsync` never returns that row, since the app's own read of the table is planned under the
policy, and a direct call never crosses scopes: each row's stored scope is compared with the caller's as the table's own
policy compares it, whatever else was added ([what holds it](../search.md#what-holds-it)).

**Why:** an added policy reaches Postgres's planner through its current catalog, but SQL run in the older snapshot can't read
the new catalog row, so the function can't tell it's there; and asking the planner from inside the function (its own
`EXPLAIN`) plans as the function's owner, so a policy made for the app's role wouldn't show. A policy *replaced* or dropped
since the snapshot is seen (its old catalog row carries the change), and is refused with `LVS04`.

Not taken:
- **Refusing every direct call from a snapshot older than the table's last catalog change:** Postgres records no such time a
  function can read for a policy added, which is the case held here.
