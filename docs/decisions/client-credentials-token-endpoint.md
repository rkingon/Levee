---
status: held
release: 0.0.1-alpha.6.1
from: a consumer
---

# A server-to-server API's client-credentials token endpoint

Held: the token endpoint stays in the Host, as [every sign-in endpoint does](sign-in-endpoints-stay-in-the-host.md), and
reads its clients through an internal operation, as [every read before a caller does](reads-before-a-caller-are-internal-operations.md).
The shape, in one place:

- The endpoint (OpenIddict's token endpoint with passthrough, or the app's own) dispatches one internal operation,
  `clients.authenticate`, read-only and `Platform = true` (the clients table is every tenant's), as a `SystemPrincipal`
  naming the endpoint. Its input is the client's id and its secret, the secret `[Secret]`, so neither the audit nor a log
  keeps it; its result is who the client is (its subject, its scope key, what it may call), never the secret or its hash.
- The endpoint answers from that result in the same request: a principal signed in, or `invalid_client`. Nothing is
  handed between a validation handler and the endpoint (no `HttpContext.Items`), since the operation's answer is the
  grant.
- The operation answers every refusal alike and takes as long for each: an unknown client, an inactive one and a wrong
  secret are one error code and one message, and the secret is verified against a hash whatever was found (the client's
  when there is one, a fixed hash of the same algorithm and cost when there isn't), the comparison
  `CryptographicOperations.FixedTimeEquals`, and whether the client is active is read only after. A refusal that answers
  sooner for a client that doesn't exist tells a caller which ids do.

**Why:** a server-to-server API needs a token endpoint, but whose it is is the app's to choose: its own (OpenIddict, as
here), its identity provider's (where Levee sees only the bearer token), or an API key with no endpoint at all. Levee
holds what every choice shares, which is already built: the endpoint in the Host, the read an internal operation, the
secret `[Secret]`. A hashing primitive of Levee's own would be a second `PasswordHasher`; the timing rule is the
operation's, written once.
