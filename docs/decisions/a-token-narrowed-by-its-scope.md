---
status: built
release: 0.12.0
from: a consumer
---

# A client's token narrowed by its request's `scope=` to some of its access words

Built: a client-credentials request may name some of the client's access words as its `scope`, and the token's
`levee_access` carries those alone, so the dispatcher holds every call to them; naming none, it carries every word, as before.
It's the provider's own checks that refuse what isn't the client's: every access word that's an OAuth scope token is
registered with OpenIddict (an unknown word is `invalid_scope`), and each client's copy, and the Tool's scope and platform
clients, are permitted their own words (another client's is `invalid_request`); a copy made before 0.12.0 is brought up to its
words at its next token request. OpenID Connect's own words (`openid`, `offline_access`) are never a client credential's, and
discovery lists none of the access words, since a connector can't ask for them.

**Why:** the token was issued `SetScopes(request.GetScopes())` with every registered word, so a server asking for less was
told it had less and could still do everything; the scope it asked for has to be what's held.

Not taken:
- **A narrowing honored by Hosts from before 0.12.0:** while one still issues tokens during a rollout, the token it issues
  carries every word the client was registered for (never more); anything relying on narrowing takes a fresh token once
  none does.
