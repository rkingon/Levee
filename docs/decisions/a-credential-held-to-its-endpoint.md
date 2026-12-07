---
status: built
release: 0.9.0
from: the maintainer
---

# A connection's credential held to its endpoint

Built: every sealed credential on a row with a `TenantEndpoint` is sealed with the endpoint's origin in its associated data,
beside the row it's bound to. A changed endpoint, by the app or by hand in the database, leaves it unopenable
(`provider.credential_unreadable`) until the tenant supplies it again. A send to an endpoint takes only a credential from the
endpoint's own row, held to the origin it's sent to; one held to an endpoint is never opened for a vendor's address. One
sealed before its row had an endpoint doesn't open once it has one.

**Why:** whoever can edit the endpoint would otherwise point it at their own host and have the platform send the secret
there. Every credential on the row is held, with no setting to name which, so none is left out by mistake; a vendor's key
the tenant brings lives on a connection of its own.
