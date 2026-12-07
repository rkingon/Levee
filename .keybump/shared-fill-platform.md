---
bump: minor
---

## Levee.Http
- **A read kept `AcrossScopes` is sent with a credential sealed on a connection the platform holds**, its table
  `ShareAcrossScopes`, proven from its policies in the fill's own transaction as an inbound root's table is; any other connection's credential, an
  exchange and a tenant's endpoint are refused under it as before
  ([decision](docs/decisions/a-platforms-connection-sent-under-a-read-kept-for-everyone.md)).

## Levee.EntityFrameworkCore
- **A table keeping a sealed credential is proven `ShareAcrossScopes` or not, held for share, as a read kept across
  scopes, or anything it sends, begins its transaction**, and a credential loaded from such a table there is marked the
  platform's.

## Docs
- **The platform's own connection:** [Connections](docs/connections.md#the-platforms-own-connection) shows the platform's own connection;
  [Caching](docs/caching.md#kept-for-every-tenant) says what a read kept for every tenant may be sent with, and that a
  vendor's licence for keeping its answer is the app's.
