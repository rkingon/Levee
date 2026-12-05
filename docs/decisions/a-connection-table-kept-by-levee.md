---
status: declined
release: 0.0.1-alpha.6.10
from: apps
---

# A connection table kept by Levee: the connection, its owner, its settings and its lifecycle as Levee's own row

Declined: the connection is the app's aggregate, mapped and isolated as any other, its credential a `Sealed<TCredential>`
Levee seals, binds and opens ([a tenant's vendor connection](a-tenants-vendor-connection-kept-sealed.md)).

**Why:** a connection has behaviour of the product's (enabled, rotated, linked to what it sells, routed by the product's own
rules), which is an aggregate, and aggregates are the app's. A table of Levee's would need operations Levee generated for
its intake, rotation and lifecycle, and the app's settings and links held beside it. What Levee can hold by construction is
the credential: where it's kept, who can open it, and what a send names.
