---
status: built
release: 0.0.1-alpha.1
from: a fork
---

# Isolation: RLS, query filters, or membership checks

Row-level security keyed on the operation's scope, with membership as an `IAdmission`.

**Why:** A query filter forgotten in one query leaks; a table or view the app maps that row-level security doesn't hold
fails before the first operation.
