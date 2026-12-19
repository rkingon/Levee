---
status: held
release: 0.0.1-alpha.6.2
from: a trial
---

# Production sign-in the app writes itself: a credential table, tokens hashed by hand, an operation that verifies them

Superseded by [sign-in composed by Levee](sign-in-composed-by-levee.md): since 0.8.0 Levee composes ASP.NET Core Identity and OpenIddict into the Host itself (`AddLeveeIdentity`, Levee.Identity's module since 0.17.0), so the provider below is no longer only the app's to assemble. What holds still: no credential table of the app's, no token hashed by hand, no operation that verifies one.

Held: who the caller is stays the app's hook, and in production it's an identity provider's, never one the app writes.
The web signs its user in with its cookie over OpenID Connect and forwards the access token it saved; the Host validates
it with ASP.NET Core's authentication; the delegate `MapLeveeOperations` takes makes the app's principal from its claims,
the same delegate Development's stand-in goes through. The provider is the app's to choose: an external one, where Levee
sees only its tokens, or its own, ASP.NET Core Identity's users and OpenIddict's server in the Host, each library's
tables a [separate context](../postgres.md#outside-an-operation) on a role of its own. Never a credential table of
the app's with tokens hashed by hand, an operation the Host's delegate sends to verify one, or a session a web makes
from a credential an operation checked. [Sign-in](../sign-in.md) has the shape end to end, and the brief points at it.

**Why:** the brief named Development's sign-in and a separate context for an identity library, and nothing joining them,
so a trial's two agents went two ways. One wrote its own: bearer tokens stored as digests in a table of the app's, an
operation verifying one, sent as a `SystemPrincipal` from the Host's delegate on every request, and a web endpoint that
had an operation check a pasted credential and wrote its own cookie from the answer. The other assumed an external
provider and built nothing to sign in with. A scheme of the app's own is a provider without a provider's protections (a
password hash with a cost, lockout, expiry, revocation, rotated signing keys), and an operation that checks a credential
runs before there's a caller, so the access policy never sees the authentication. What's Levee's is already built: the Host makes
the principal and the policy decides ([auth shape](host-establishes-the-principal-policy-decides.md)), sign-in endpoints
stay in the Host ([held](sign-in-endpoints-stay-in-the-host.md)), a library's tables are a separate context. What
isn't a person signing in keeps its own shape: a server-to-server client's secret, checked at the Host's token endpoint
([client credentials](client-credentials-token-endpoint.md)), and an API key issued to a tenant, an `IScopedPrincipal`.
