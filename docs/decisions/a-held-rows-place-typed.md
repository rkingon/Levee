---
status: held
release: 0.12.1
from: an audit
---

# A held child row's place, typed across the adapter

Held: a polled child's rows, held for share as a page is kept, are named by their place (`tableoid`, `ctid`) written as
text and compared as text. The text is the pair, so two places compare equal only when both halves do: a row in another
partition at the same `ctid` differs by its `tableoid` either way. Nothing an app writes or reads sees it.

**Why:** typing the pair means `tid` parameters written as Npgsql's `NpgsqlTid` explicitly, since none is inferred, or
keeping the held places in the database, for a comparison text already makes exactly.
