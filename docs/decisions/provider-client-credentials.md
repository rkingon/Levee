---
status: built
release: 0.0.1-alpha.6.1
from: the maintainer
supersedes: oauth-refresh-is-two-sends
---

# A vendor's OAuth 2.0 client-credentials token (exchanged, cached, had again on a 401) written by every app

Built: `AddLeveeClientCredentials<TSettings>(settings => new ClientCredentials(settings.TokenUrl, settings.ClientId,
settings.ClientSecret))` on a provider's registration: the client-credentials grant (RFC 6749 §4.4) and nothing else.
The app's client is read from the adapter's settings record, its secret `[Secret]`, and checked as the Host starts.
Levee exchanges the token through a typed client of its own ([a form](form-encoded-vendor-body.md)), on RFC 6749's
wire whatever the provider's own; keeps it in the process, one per provider's registration, had again a skew before it
expires by one exchange however many sends wait, on no caller's time, so a caller that stops waiting fails it for no
one else; and sends it as the request's one `Authorization`, over https alone, the token endpoint's client held to the
origin registered. A 401 the wire saw has it again and sends once more: [two sends, each
recorded](oauth-refresh-is-two-sends.md). A provider's name is one registration's, its token endpoint's
(`<provider>_client_credentials`) among them, so no token is had for one client and sent by another. This is the
outbound grant; a Host that answers its own clients' client-credentials exchanges is
[another decision](client-credentials-token-endpoint.md).

Held: the token is a cache entry, never durable data: the client's credentials have another whenever one's needed, so a
process's own cache is its store, and a restart or a second node costs one exchange. A vendor that rate-limits its token
endpoint across nodes is what a shared cache, Levee.Caching's when it comes, would answer. A grant for each of the app's
users, by their consent (an authorization code, a refresh token), is [held](oauth-authorization-code-and-refresh-token-grants.md),
and a registration for it would be named for that grant, as this one is for its own. No rule: a token exchange is a form
like any other, and a grant Levee doesn't make (a JWT assertion) is the adapter's to send.

**Why:** every app with a server-to-server vendor wrote the same exchange and cache, and each way to write it wrong
compiled: a token cached without its provider sent by another client; no skew, or no second send after a 401, failing
calls a token's lifetime apart; a secret or a token in a log, a span or an exception; a token endpoint over http. Each
is a key, a check or a redaction Levee already holds for its typed clients, so it's held once here. The name says the
grant, so no reader takes it for a user's consent.
