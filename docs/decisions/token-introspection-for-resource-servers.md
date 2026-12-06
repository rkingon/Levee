---
status: built
release: 0.8.0
from: apps
---

# A resource server that isn't the Host checking a token it's handed

Built: `connect/introspect`, OpenIddict's, for a resource server the Tool registers (`ResourceServerAsync`), which gets no
token of its own. It checks any access token the Host issued, told Levee's claims alone (`sub`, `client_id`, `exp`, `iat`,
`levee_caller`, `levee_scope`, `levee_access`); a refresh token, a token that doesn't verify or was revoked, or anything
else is `active: false` and nothing more. Each resource server asks at a bounded rate, counted once it has authenticated,
and is answered 429 past it.

**Why:** Levee's access tokens are encrypted for the Host, so another service can't read one; introspection is the
standard way it asks. OpenIddict lets a client introspect only tokens issued for it as an audience, and every Levee token's
audience is the Host, so out of the box no resource server could; and what it would tell is every claim the token carries.
Levee decides once who may ask and what they're told.
