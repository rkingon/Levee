---
status: open
release: 0.0.1-alpha.6.1
from: the maintainer
---

# A tenant's own OAuth client (its client id and secret), exchanged per connection

Open: `AddLeveeOAuth` takes one client per provider, the app's, and a client's own grant (`OAuthGrant.ClientCredentials`)
is the provider's, so a request naming a connection on such a provider is refused before anything is sent. A tenant that
brings its own client to a client-credentials vendor sends with a credential the app chose per call
([`ProviderCredential`](per-call-credentials.md)), its token had by the adapter. Waits for an app whose tenants do: then
the client handed in through `ProviderGrants<TClient>` as a connection's grant is, and kept in the grant store.

**Why:** the client's secret would be a standing credential kept where the grants are, so it waits on the same
[encryption at rest](provider-grant-encrypted-at-rest.md), and no app has asked for it yet.
