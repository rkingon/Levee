---
status: built
release: 0.0.1-alpha.6.6
from: a consumer
---

# A vendor that reads a connection's credential from several headers together (an account's id and its key)

Built: `ProviderCredential.Headers(connection, (name, value), ...)`, one credential of several headers under one
connection, sent `WithCredential` as any other. The billed send's record names the connection once; every header goes
on every attempt and is held at the last handler before the wire, a rewrite of any one refused there naming that header.
None is logged, traced or thrown, and a test's `VendorSend` compares them all (`Carries`) and reads none (`Header`).
`reply.CredentialRefused()` refuses the credential whole, and a `ProviderCredentialExchange` has it again whole; one
handed back the same, its headers in another order or case, is sent nothing more. Refused where it's made: no headers,
one named twice, one the last handler takes off every request (the trace's); before anything is sent or recorded: a part
set by `WithHeader` beside it, or one in the action's key or send id header. A secret sent by `WithHeader` under a name
of its own isn't recognizable as one, so it's held to none of this: the guide sends every part in the credential.

**Why:** one header was all a credential could be, so an adapter of such a vendor sent the second part by `WithHeader`,
where it was the action's text: logged nowhere by Levee, but held at no wire, compared by no test and named by no record,
and a refusal had again only half of it.
