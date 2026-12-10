---
status: held
release: 0.12.1
from: an audit
---

# A held child row's place, typed across the adapter

Held for 0.13: a polled child's rows, held for share as a page is kept, are named by their place (`tableoid`, `ctid`)
written as text and compared as text, and no test moves a row to another partition at the same `ctid`.

**Why:** Npgsql writes no `tid` parameter by default, so typing the pair means a type mapping of its own or keeping the held
places in the database; with the test of a namesake at the same place, a change of its own.
