---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# A vendor credential chosen per call (a tenant's own key), and a billed send that doesn't say which one it was made with

Built: `ProviderCredential`, a credential with the id of the connection the app keeps it under, made at the adapter's
edge (`ProviderCredential.Bearer(connection, token)`, `.Header(connection, name, value)`, `.Query(connection, name,
value)`) and sent with `ProviderRequest.WithCredential`. It goes where the vendor reads it, on every attempt, and nowhere
else, and prints as its connection alone. Its billed send's record keeps the connection
(`levee_billed_send.connection`, read back as `BilledSend.Connection`), and the call's span tags it
`levee.provider.connection`; a send with none was made with the provider's own credentials. The last handler before the
wire holds the credential as it was taken: a handler of the provider's that rewrites it (its own authentication) is
refused there, on any attempt. A credential whose connection is named by the credential itself is refused where it's
made, a header set by hand where it goes and a second credential on one request before anything is sent. An
installation upgrades (`LeveeSchema.Upgrade`) for the column and the writer that keeps it; alpha.6's writer is kept,
forwarding no connection, so an instance of alpha.6 still running records through the upgrade.

Held: a key the vendor takes in its URL's path. The path is the action's own text, so the key is in every URL anything
records (.NET's own HTTP spans and metrics, a proxy's log), which no type of Levee's can keep it out of: such a vendor's
adapter builds the path, and keeps its key where its own URLs are seen. Built in 0.0.1-alpha.6.2: [a key in the path](a-vendor-key-in-the-urls-path.md), once .NET's own spans were
shown not to be made for a provider.

**Why:** a handler is fixed where the client is registered, and a credential chosen per call isn't, so adapters passed
the key to their actions as text and the record couldn't tell a tenant's send from the platform's, so neither invoice
could be reconciled. The connection is named where the credential is, so the record keeps what authenticated the send,
and nothing a vendor would take as the credential; holding it at the wire is what keeps the two the same.

A tenant's own credential kept sealed on the app's connection, and sent naming its row: [built in 0.0.1-alpha.6.10](a-tenants-vendor-connection-kept-sealed.md).
