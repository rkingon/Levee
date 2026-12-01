---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# A billed send's record names the credential it was made with

Built: a request names the connection it's authenticated with, `WithConnection(id)`, by the app's id for it (a tenant's
own credential, the platform's), and its billed send keeps it: `levee_billed_send.connection`, read back as
`BilledSend.Connection` through `IBilledSends`, and tagged on the call's span as `levee.provider.connection`. A send
with none was made with the provider's own credentials, those configured where it's registered. A connection named by
a value the request also sends (a header, a scheme's token, its query, its key, a form's field) is refused before
anything is recorded or sent, since that's the credential. An installation upgrades (`LeveeSchema.Upgrade`) for the
column and the writer that keeps it.

**Why:** where tenants bring their own vendor credential, each credential is billed apart, and a record that can't tell
a tenant's send from the platform's can't be reconciled against either invoice. Which credential a call uses is the
app's choice, made per call, so the request is where it's named; the record keeps the name and nothing a vendor would
take as the credential.
