---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# A vendor credential chosen per call (a tenant's own key) passed into an action as plain text

Built: `ProviderCredential`, a credential with the connection the app keeps it under, made at the adapter's edge
(`ProviderCredential.Bearer(connection, token)`, `.Header(connection, name, value)`, `.Query(connection, name, value)`)
and sent with `ProviderRequest.WithCredential`. It goes where the vendor reads it, on every attempt, and nowhere else;
it prints as its connection alone, so no log, exception or record that writes it holds the credential; and a billed
send's record names its connection, as [`WithConnection`](billed-send-names-its-connection.md) does. A header set by
hand where the credential goes, a second connection on the same request, or a connection named by the credential itself
is refused before anything is sent.

Held: a key the vendor takes in its URL's path. The path is the action's own text, so the key is in every URL anything
records (.NET's own HTTP spans and metrics, a proxy's log), which no type of Levee's can keep it out of: such a vendor's
adapter builds the path, and keeps its key where its own URLs are seen.

**Why:** a handler is fixed where the client is registered, and a credential chosen per call isn't, so adapters passed
the key to their actions as a string, unwrapped from the app's own secret type at the edge and held to nothing after.
Every app that lets a tenant bring its own credential sends calls this way, and the shape that keeps the credential
opaque to the wire is the one place it's made.
