---
status: built
release: 0.0.1-alpha.3
from: apps
---

# A typed client for `/ops`

`Levee.Client` reads the contract from a Contracts project's catalog and a failure back into Levee's own `Error`, and
keys each write across its retries. Its own package, an adapter outside the hexagon: the reference graph (LEVEE008)
keeps it out of the core roles, with no rule of its own.

**Why:** All three apps' webs are thin consumers of an SDK over the wire, each its own, and alpha.6's `Web` role reaches
the platform only through one.
