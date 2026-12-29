---
status: held
release: 0.29.0
from: an audit
---

# A kept answer from a tenant's endpoint

Held: a kept action sent to a tenant's endpoint (`ProviderRequest.Get(endpoint)`) is refused before anything is sent.

**Why:** an endpoint's URL is the tenant's sealed value, its credential held to its origin, and the account an answer
stands for there is the endpoint's row and its credential's together; a key for it needs the endpoint opened and its own
identity rules, and an endpoint is rarely a paid lookup another call repeats. A tenant's endpoint that's worth keeping
is a request for this to be built.
