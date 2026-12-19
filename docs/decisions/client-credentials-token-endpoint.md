---
status: held
release: 0.0.1-alpha.6.1
from: a consumer
---

# A server-to-server API's client-credentials token endpoint

Superseded by [the token endpoint composed by Levee](client-credentials-through-the-identity-provider.md): since 0.8.0 OpenIddict's token endpoint, composed by `AddLeveeIdentity`, keeps the clients and verifies their secrets against the hash it keeps; the Tool registers each (`LeveeIdentitySetup.ScopedClientAsync`, `PlatformClientAsync`). No hand-written hash, constant-time comparison or `clients.authenticate` operation is the app's.

Held: the token endpoint stays in the Host, as [every sign-in endpoint does](sign-in-endpoints-stay-in-the-host.md),
and reads its clients through an internal operation, as [every read before a caller does](reads-before-a-caller-are-internal-operations.md),
which answers every refusal alike and as slowly.

**Why:** a server-to-server API needs a token endpoint, but whose it is is the app's to choose: its own (OpenIddict, as
here), its identity provider's (where Levee sees only the bearer token), or an API key with no endpoint at all. Levee
holds what every choice shares: the endpoint in the Host, the read an internal operation, the secret `[Secret]`.
