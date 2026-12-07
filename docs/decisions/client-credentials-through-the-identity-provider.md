---
status: built
release: 0.8.0
from: a consumer
supersedes: client-credentials-token-endpoint
---

# A server-to-server API's client-credentials token endpoint

Built: OpenIddict's token endpoint, composed by `AddLeveeIdentity`. The Tool registers a tenant's server as a client bound
to one scope key (`LeveeIdentitySetup.ScopedClientAsync`), mode and all, or the platform's own
(`PlatformClientAsync`); OpenIddict verifies the secret, against the hash it keeps; the token carries the scope key it was
registered for, and the generated mapping makes the app's `[SignedIn(Caller.Client)]` record from it, an
`IScopedPrincipal`, which the policy grants only where `request.Scope.Key` is that key, whole.

**Why:** [the held shape](client-credentials-token-endpoint.md) had the app write the endpoint around an internal
operation that read its clients and verified a hash in constant time, by hand. OpenIddict already keeps the clients,
hashes their secrets and verifies them; once Levee composes it, the operation, its timing rule and the hash are a second
implementation of what's there. Binding a client to a scope key rather than a partition keeps a live credential out of a
tenant's test mode. A client the tenant registers itself, in its scope's write, is
[built](oauth-clients-registered-in-a-scopes-write.md) beside the Tool's.
