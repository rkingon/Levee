---
status: open
release: 0.0.1-alpha.6.10
from: the maintainer
---

# A webhook's delivery verified and bound from a connection Levee keeps sealed

Open: an inbound source's `Connect` reads the connection where the app keeps it, and makes its binding and material itself
(its namespace one that changes when the connection is reassigned). With the connection's signing secret sealed, its
material, and a namespace from its row and owner, could come from the connection itself.

**Why:** not yet. `Connect` runs before any operation, as the delivery is accepted, where a sealed credential isn't
opened, so reading one there is a shape of its own; and the namespace's rule (new when the owner changes) is the app's
until Levee knows which column is the owner.
