---
status: built
release: 0.11.0
from: the maintainer
supersedes: oauth-authorization-code-and-refresh-token-grants
---

# A user's consent exchanged, and its grant kept and refreshed between nodes

Built: `AddLeveeAuthorizationCode<TSettings>` registers a provider whose calls carry each connection's grant, an
`OAuthGrant` on the app's connection aggregate (a UUID column, made with the row). The adapter consents with
`AuthorizationCode<TClient>.ConsentAsync(connection.Grant, code, ct, verifier)`, disconnects with `DisconnectAsync`, and
sends `WithCredential(ProviderCredential.Granted(connection.Grant))`. What [the first build's reviews](oauth-authorization-code-and-refresh-token-grants.md)
found such a grant must hold, held:

- **A consent's generation:** whether a token may be sent is one decision, the store's (`levee_oauth_grant_decide`), made
  with the grant held against the consent the call holds and the grant's state, answered one of a closed set
  (`levee_oauth_verdict`) the code matches whole. A send carries only a token the store chose; each attempt, a retry's
  included, is asked again as it's handed to the wire; a reconnect or a disconnect since answers
  `provider.consent_superseded`, and a 401's retry under a changed consent is never sent (the first send's answer stands).
- **A refresh in progress, fenced in the store:** claimed and committed before the form leaves, ended under its claim and a
  live lease, on no caller's time and nothing of the operation's, so a caller that stops waiting, or whose time runs out,
  never leaves its token spent. What it had is sent only as the store's answer to its end: an end the store never answered
  sends nothing, and a lapsed or displaced claim confers nothing.
- **Spent, never sent again:** the token endpoint's pipeline is Levee's alone (no handler or configuration of the app's
  reaches it, its transport reuses no connection and answers no challenge), so what it reads is the wire's. A refresh token
  goes back into play only when nothing of it was written, or the wire's own answer refused the client; anything else handed
  over is `provider.consent_required`, and LEVEE150 refuses one exchanged by hand.
- **A code consumed once:** recorded before it leaves, across scopes; LEVEE151 refuses one exchanged by hand.
- **A grant's scope:** its row's, the one the operation loaded, never one it made, on a root isolated by scope or by
  partition as the table's installed policy proves: kept under the operation's scope, or the partition a root's subscopes
  share, so one consent holds, and one disconnect fences, in every subscope; another scope's ask, a scope spelled another
  way included, is refused. A grant replaced, or its row removed, is disconnected in the same transaction or the save is
  refused (matched by its row and grant both), so a node that loaded it before sends with it no more, and a row made again
  under the same key starts with none; an operation that loaded it before the change committed may still consent with that
  handle and send.
- **Encrypted at rest, a durable store, the runtime role through Levee's writers alone:** the store of 0.11.0, which the Host
  starts without only if `AddLeveePostgres` keeps grants; its start checks run whether or not the unit of work's package
  runs them.

The authorization request is the app's: its URL, scopes, `state` and PKCE's verifier, held by the browser that began it
([A user's consent](../connections.md#a-users-consent)). Levee takes the code, and the verifier where one was sent.

Not taken: refusing grants on roots every subscope of a partition shares. The row is the partition's, so its consent is
too; keeping it once is what makes a disconnect in one mode hold in the other.

**Why:** what every app with a user's consent ends up writing, a token store, a refresh lock, a 401 retry, is where each
transition the reviews found missing goes wrong: a grant revoked, or a write sent to another account.
