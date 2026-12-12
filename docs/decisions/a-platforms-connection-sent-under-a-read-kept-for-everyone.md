---
status: built
release: 0.13.1
from: a consumer
---

# A read kept across scopes sent with the platform's own connection

Built: a read kept `AcrossScopes` (a ZIP lookup every tenant asks alike) may be sent with a credential sealed on a
connection the platform holds: a row of a table `ShareAcrossScopes` keeps, in the column its entity maps there. As the
fill's transaction begins, and that of anything it sends, Levee proves the table's policies are exactly
`ShareAcrossScopes`'s, with the proof an inbound root's table is held to, unchanged, and marks each credential it loads
from such a column the platform's; the send still opens it only in the operation that loaded it. Under the fill, however
many sends down, every other credential is refused before it opens, has a token or is sent, as before: a tenant's
connection's (one a platform operation loaded included), its own OAuth client's, a signed send's rotation with any key
not the platform's, one made from text, an exchange's whatever it would hand back, a header that authenticates set by
hand, a tenant's endpoint. A read held to a member or a parent that the fill sends reads in one snapshot taken before it
locks the table, so its proof counts only where a unit it was sent under (the fill's, or a read between) holds the same
table on the same database and connection settings since before that snapshot began; anywhere else (a connection chosen
per call to another database) the credential is refused, saying why, before it opens.

**Why:** a lookup billed per send and answered alike to every tenant was paid once per tenant, or kept by hand outside
Levee, because the only credential a fill took was the provider's own setting, and the platform's account was a
connection like a tenant's. A table only the platform writes makes every row on it the platform's, and that's a fact the
database's policies prove, where a row's slot (its table, column and key) says where a credential is, never whose.

**Costs:** a fill's transaction, and each it sends, takes a share lock and a catalog query per such table as it begins,
in an app that keeps a credential on one. Proven there rather than once per Host, a migration moving the table off
`ShareAcrossScopes` waits for the fills that proved it and holds from the next, old Hosts' included; a table of the same
name put ahead of it on the search path proves nothing from then, its credentials refused. Whether the vendor's
terms let its answer be kept for every tenant is the app's to read in its contract; Levee holds whose credential it's had
with, not the licence.

Not taken:
- **A connection on a table only the platform reaches (`EnablePlatformOnly`):** held. Its policy isn't one the inbound
  roots' proof recognizes, and a fill, `Unscoped`, sees none of its rows: only a platform operation the fill sends loads
  one. Extending the proof to it waits for an app that needs it; until then the platform's connection is on a
  `ShareAcrossScopes` table.
- **An exchange handing back the platform's credential:** an exchange is refused under a fill before it runs, since what
  it has isn't known until it's had; a credential the platform holds is sent as itself.

Not yet:
- **A table of the same name put ahead on the search path while a fill's transaction is open:** the proof is taken as
  the transaction begins, so a later query in it that reaches the new table reads its credentials as the proven one's.
  A table mapped with its schema, or none put ahead of it on the search path, leaves nothing to race.
- **The platform's own OAuth client, and a signed send's rotation, sent through the pipeline under a fill:** the tests
  hold a tenant's OAuth client's refusal and the rotation's all-platform check on its own, not either one's send.
