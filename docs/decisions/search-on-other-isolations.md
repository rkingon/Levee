---
status: open
release: 0.32.0
from: the maintainer
---

# A record search on a table under another isolation than one scope's

Open: `EnableDeclaredSearch` refuses, with its fix, a table under any isolation but `EnableScopeIsolation` alone: a
partition's, a partition's read-only rows, a parent's, a shared or platform-only table, a holder's inside a scope, and a
partitioned or inherited table. Search an exact-scope table meanwhile.

**Why:** the search authorizes by comparing each stored row's own scope with the caller's as the table's policy does; each
other isolation reads another key (a partition, a parent, every scope, none), and each is searched only once a test calling
the function directly as the app's role proves it answers what that policy shows and nothing more.
