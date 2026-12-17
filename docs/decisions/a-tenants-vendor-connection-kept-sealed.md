---
status: built
release: 0.0.1-alpha.6.10
from: apps
---

# A vendor connection as a first-class citizen: a tenant's own credential, kept and sent by Levee

Built: the connection is the app's own aggregate, and its credential a value Levee seals on it. A `[Credential]` record of
text, its secrets marked (LEVEE125), held as `Sealed<TCredential>`: sealed as the unit of work saves it, under the app's Data
Protection key ring, bound to its database, schema, table, column and row; bound again as its entity loads to the operation that
loaded it; opened only at the send, by the adapter's `ProviderCredential.Bearer(sealed, c => c.Key)` (`.Header`, `.Headers`,
`.Query`, `.Path`), which reads each member from the opened record by name, and names the row on the billed send's record. A
tenant's own OAuth client is `ProviderCredential.ClientCredentials(sealed)`, its provider registered with
`AddLeveeConnectionClientCredentials`: Levee's own client-credentials exchange, a token kept per connection and per
credential. A credential sealed by an operation isn't sent by it; its first send is a job.

Not taken, each its own decision: [a connection table kept by Levee](a-connection-table-kept-by-levee.md) (declined),
[a secret referenced in a vault](a-secret-referenced-in-a-vault.md) (held), [inbound deliveries from a
connection](inbound-from-a-connection.md) (built later), and an organization's own connection, a write at a parent's level
([built](a-scope-at-the-parent-level.md), on a table opened to its members).

**Why:** every app with tenants that bring a vendor account writes the row and keeps its secret in it, and wrong code
compiled: a secret in a plaintext column, which a `[Secret]` mark only kept out of the audit; a send naming a connection
other than the one whose secret it carried, since the connection was text the adapter passed; and a token cache per tenant
of the app's own. Levee held the wire and not the row. The row's other concerns (who owns it, whether it's on, which one a
call uses) are the product's, so the row stays the app's aggregate and the credential becomes Levee's value on it.
