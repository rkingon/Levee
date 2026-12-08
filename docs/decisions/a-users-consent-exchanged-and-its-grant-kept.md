---
status: built
release: next
from: the maintainer
supersedes: oauth-authorization-code-and-refresh-token-grants
---

# A user's consent exchanged, and its grant kept and refreshed between nodes

Built: `AddLeveeAuthorizationCode<TSettings>` registers a provider whose calls carry each connection's grant, an
`OAuthGrant` on the app's connection aggregate (a UUID column, made with the row). The adapter consents with
`AuthorizationCode<TClient>.ConsentAsync(connection.Grant, code, ct, verifier)`, disconnects with `DisconnectAsync`, and
sends `WithCredential(ProviderCredential.Granted(connection.Grant))`. What [the first build's reviews](oauth-authorization-code-and-refresh-token-grants.md)
found such a grant must hold, held:

- **A consent's generation:** a call reads its grant from the store as it starts (no token is kept in the process) and
  every step after is under that read's consent: a reconnect meanwhile answers `provider.consent_superseded`, and a 401's
  retry under a changed consent is never sent (the first send's answer stands).
- **A refresh in progress, fenced in the store:** claimed and committed before the form leaves, ended under its claim and a
  live lease, on no caller's time, so a caller that stops waiting never leaves its token spent.
- **Spent, never sent again:** the token endpoint's pipeline is Levee's alone (no handler or configuration of the app's
  reaches it, its transport reuses no connection and answers no challenge), so what it reads is the wire's. A refresh token
  goes back into play only when nothing of it was written, or the wire's own answer refused the client; anything else handed
  over is `provider.consent_required`, and LEVEE150 refuses one exchanged by hand.
- **A code consumed once:** recorded before it leaves, across scopes; LEVEE151 refuses one exchanged by hand.
- **A grant's scope:** the operation's, its row the one the operation loaded, never one it made; a grant replaced, or its
  row removed, is disconnected in the same transaction or the save is refused, so a node that loaded it before sends with it
  no more, and a row made again under the same key starts with none.
- **Encrypted at rest, a durable store, the runtime role through Levee's writers alone:** the store of 0.11.0, which the Host
  starts without only if `AddLeveePostgres` keeps grants; its start checks run whether or not the unit of work's package
  runs them.

The authorization request is the app's: its URL, scopes, `state` and PKCE's verifier, held by the browser that began it
([A user's consent](../connections.md#a-users-consent)). Levee takes the code, and the verifier where one was sent.

**Why:** what every app with a user's consent ends up writing, a token store, a refresh lock, a 401 retry, is where each
transition the reviews found missing goes wrong: a grant revoked, or a write sent to another account.
