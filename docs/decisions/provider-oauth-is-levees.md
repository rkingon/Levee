---
status: built
release: 0.0.1-alpha.6.1
from: the maintainer
supersedes: oauth-refresh-is-two-sends
---

# A vendor's OAuth tokens (exchanged, cached per connection, refreshed across nodes) written by every app

Built: `AddLeveeOAuth<TSettings>(...)` on a provider's registration: the app's client (its token endpoint, id and secret,
read from a settings record, the secret `[Secret]`) and its grant (the client's own, `OAuthGrant.ClientCredentials`, or
each connection's refresh token, `OAuthGrant.RefreshToken`). Levee
exchanges each token through a typed client of its own (a form, [`PostForm`](form-encoded-vendor-body.md)), keyed by a
type of its own (the provider's registration, the connection the request names, `ProviderCredential.OAuth(connection)`,
and the operation's scope), had again a skew before it expires, by one exchange per key however many sends wait on it,
and sent as the request's one `Authorization`, over https alone, the token endpoint held to the origin it was registered
at. The client's own token is kept in the process; a connection's is read from its store by every send after it starts,
and a send joins only an exchange started from the grant it read, so a disconnect or a reconnect on one node holds on
every node's next send. A provider's name is one registration's (its token endpoint's, `<provider>_oauth`, too), so no token is had for
one client and sent by another. A 401 has it again and sends once more: [two sends, each recorded](oauth-refresh-is-two-sends.md), the
first answered 401. A connection's grant is handed in through `ProviderGrants<TClient>` (the authorization code its
owner's consent was answered with, or a refresh token the app holds already), and kept in an `IProviderGrantStore`:
Postgres by default, `levee_provider_grant` in Levee's schema, which the runtime role reaches only through Levee's
writers, under its scope, on a connection held to what the operations' reached. A refresh leases the grant (a row lock,
on a transaction of its own), reads it again, and exchanges only if it's still stale, so one node refreshes at a time and
the rest send what it got; it writes through the lease, fenced, so a lease that ran out writes nothing, tries a failed
write once more under a new lease, and commits whatever the operation comes to and runs to its end whatever its caller
does. An exchange that spends what it sends (a refresh token, a code) is sent again only after an attempt that failed
before the wire, and a handler that hands it to the wire twice is refused there. A grant the vendor refuses (`invalid_grant`) is forgotten, and its sends answer
`provider.not_connected`. A Host that refreshes connections' grants doesn't start on a store that isn't durable, or an
installation that hasn't the table and its writers. `ProviderGrantStoreConformance` (Levee.Testing) holds any store to
it; Postgres runs it in CI, and a store over a shared cache (`SET NX PX` and a fencing value, a compare-and-set in Lua)
is one that passes it.

Held: an exchange whose answer never came. Whether the vendor received it and rotated the refresh token can't be known,
and sending it again is a reuse a vendor may answer by revoking the grant (RFC 9700 §4.14.2), so the grant is kept
marked spent and answers `provider.not_connected` on every node until its owner consents again; a code exchange the
same. A refresh answered whose grant then couldn't be written, twice, or whose recovery another node beat to the lease,
is lost: no store can close that window, since the vendor's answer and the store's write are two systems. A connection's grant in a platform
operation is refused: its scope is every tenant's.

Held: consent itself (the redirect to the vendor, its `state`, a PKCE verifier) is the Host's, as [every sign-in
endpoint is](sign-in-endpoints-stay-in-the-host.md): its callback dispatches an operation whose adapter hands the code in.
A connection's grant is its scope's, so it's used from that scope's operations (a job per tenant, not a platform
operation over every tenant's). A grant Levee doesn't make (a JWT assertion, a vendor's own) is a form the adapter sends
through a typed client of its own. No rule: a token exchange is a form like any other, and nothing in one says Levee
makes that grant.

**Why:** every app with an OAuth vendor wrote the same exchange and cache, and each way to write it wrong compiled: a
cache keyed without its connection sends one tenant's token on another's call; a refresh written in the operation's unit
of work rolls back the rotated refresh token with it, and the grant is dead; two nodes refreshing one rotating token
have the vendor revoke it; no skew, or no second send after a 401, fails calls a token's lifetime apart; and a token in a
log, a span or an exception is a credential leaked. Each is a key, a transaction or a lease Levee already holds
elsewhere, so it's held once here. [Where the cache was kept](oauth-refresh-is-two-sends.md) depended on what the app
runs only until Levee kept it in what every app runs, its database, behind a hook for one that runs something else.
A grant is [encrypted before any store sees it](provider-grant-encrypted-at-rest.md).
