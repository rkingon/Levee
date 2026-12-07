---
status: held
release: 0.9.1
from: a consumer
---

# An MCP server for third-party clients on a Host apart from the identity provider

Held: a resource a third-party client is issued a token for is marked on the Host that runs Levee.Identity. A token is
encrypted for that Host alone, so another process can't read it; serving MCP elsewhere means checking each token at
`connect/introspect`, which answers a delegate's as inactive today.

**Why:** a resource apart from the provider is a resource server with its own audience, metadata and step-up, each of
which this release keeps on one Host where the issuer tells every URL. Introspection is the way there when an app needs it.
