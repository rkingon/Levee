---
status: built
release: 0.9.0
from: the maintainer
---

# A tenant's endpoint, a value on its connection

Built: a URL a tenant gives the platform to send to is a `TenantEndpoint` on the app's connection aggregate, as a
`Sealed<T>` is, and a client registered with `AddLeveeEndpointProvider` sends only to one (`ProviderRequest.Post(endpoint,
body)`), opened in the operation that loaded its row. `TenantEndpoint.Of(url)` judges its syntax alone: https, no user info
or fragment, no IP literal a tenant may not reach (`provider.endpoint_refused`). Its origin is kept in the clear; its path
and query are sealed on its row, always. Records, logs and spans name the origin and the connection, never the path.

**Why:** a URL a handler passes as a string is a send wherever the handler's input says, so the endpoint is a value the
connection holds, sent where the loaded row points. Its path and query are sealed because a catch-hook's URL is itself a
credential, and an app can't tell which ones are: one shape, so no app forgets to seal the one that is.
