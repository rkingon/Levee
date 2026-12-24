---
status: open
release: 0.22.0
from: a trial
---

# A held row's grant handed to a port, refused at build

Open: [LEVEE216](../rules.md#levee216-a-held-credential-is-opened-by-its-holders-call) refuses at build a handler of an
operation reaching every holder (`Holders = Holders.Any`) that hands a held row's sealed credential to a port, but not its
`OAuthGrant`. A grant handed the same way is refused only as it runs, when the adapter sends with it. Asked for: the build
to refuse a grant handed to a port by such a handler, as it refuses a sealed credential.

**Why:** not yet, because the same handoff is legitimate there: an operation reaching every holder manages credentials,
and disconnecting a held row's grant (`AuthorizationCode<T>.DisconnectAsync(grant)`, through a port of the app's) hands
the grant to a port exactly as sending with it would. A sealed credential has no such use, so its handoff alone says it's
sent; a grant's says nothing until the port's method says whether it manages the grant or sends under it. A build rule
needs that declared on the port (a marker on the method, or a parameter type for each), which is a contract change every
app with a grant port would make, decided when it's built. Meanwhile the run-time refusal holds: no send under a held
row's grant leaves from a call that doesn't hold its holder.
