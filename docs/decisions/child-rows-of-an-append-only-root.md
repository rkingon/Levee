---
status: held
release: 0.12.2
from: a consumer
---

# Child rows of an append-only aggregate

Held: `MakeAppendOnly` holds a table no row of which changes; an aggregate whose root gains child rows changes its root's
version, so its rows are a table of their own, append-only, keyed to the root. Reopened once a second app needs it.

**Why:** one app has asked, and what append-only would mean for a root whose version moves is a design of its own.
