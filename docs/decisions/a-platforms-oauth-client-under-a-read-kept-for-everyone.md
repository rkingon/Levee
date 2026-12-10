---
status: built
release: 0.12.0
from: a consumer
---

# A platform's OAuth client sent under a read kept for everyone

Built: a read kept `AcrossScopes` may be sent with the platform's own OAuth client, sealed on a connection of a table
`ShareAcrossScopes` keeps and sent `ProviderCredential.ClientCredentials`. Loaded by the fill itself, it's sent once and
every caller is answered from what it had; loaded and sent by a platform read the fill sends, which keeps nothing, it's
sent for each caller under the one token. Either way its token is exchanged once and kept for the connection, and each
send is recorded under the platform's connection. A tenant's own client under the same fill, once the platform's token is
held, is still refused before anything is exchanged or sent. It's what
[0.10's decision](a-platforms-connection-sent-under-a-read-kept-for-everyone.md) left "not yet": the pipeline test.

**Why:** a vendor that bills per lookup and authenticates only by OAuth client credentials gave the platform no way to
pay for a lookup once for every tenant but the provider's one registered client. Nothing more had to be built: a client
sealed on such a table is the platform's as the fill's proof marks it, judged as the action is sent like any sealed
credential; the exchange runs on no caller's time, outside the fill, holding only the token; and a token is kept per
connection and its credential as sealed, so a tenant's client never reaches the platform's token, nor the platform's a
tenant's.

Not yet:
- **A signed send's rotation sent through the pipeline under a fill:** its all-platform check is held on its own, as
  0.10 left it (`SealedTests`: a rotation's two slots are the platform's only when both rows are). Proving it through
  the pipeline takes a signed read of its own, a wire that checks both signatures and a rotation's rows on each kind of
  table: a test suite's worth, not a release gate's.
