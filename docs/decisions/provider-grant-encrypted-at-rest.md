---
status: open
release: 0.0.1-alpha.6.1
from: the maintainer
---

# A vendor's OAuth grant encrypted where it's kept

Open: a grant is kept as Levee writes it, its refresh token in the clear, in `levee_provider_grant` (or a store of the
app's). The runtime role has no privilege on the table and reaches a grant only through Levee's writers, under its
scope, but a backup, a replica or the owner reads it whole. ASP.NET Core's Data Protection would encrypt it in Levee.Http
before any store sees it, and the store's contract (opaque bytes) already leaves room for that. Waits on where the key
ring lives: every node must read the same one and keep it across deploys, or every grant is lost with it, and where an
app keeps it (its database, a vault, a cloud's key service) and what protects it are the app's choice, which
`AddLeveeOAuth` would then refuse to start without.

**Why:** a refresh token is a standing credential to a tenant's account at the vendor, so it shouldn't be readable
wherever the database is. But a key ring Levee chose for the app (the default, a directory on each node) loses every
grant on the first deploy to a new node, which is worse than the risk it covers: the decision is where the ring lives,
not whether to encrypt.
