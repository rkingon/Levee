---
status: held
release: 0.29.0
from: an audit
---

# A kept answer sent with a connection's OAuth grant

Held: a kept action sent with `ProviderCredential.Granted(grant)` (or a pending consent) is refused before anything is
sent. Send it with the provider's own credential or one sealed on the connection, or keep the answer in the app.

**Why:** a hit sends nothing and makes no token exchange, but whether a grant's consent still stands (disconnected,
spent, consented afresh to another account) is told only by the grant store's decision as its token is had, which is the
exchange a hit must not make. A key holding the consent's generation alone would answer a spent consent, and a miss sent
under a consent that changed meanwhile would keep its answer under the old one. A token-free decision of the store's is a
design of its own.
