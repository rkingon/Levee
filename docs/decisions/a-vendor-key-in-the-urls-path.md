---
status: built
release: 0.0.1-alpha.6.2
from: a consumer
---

# A vendor that takes its key in the URL's path, sent with no connection on its billed record

Built: `ProviderCredential.Path(connection, key)`, put where the action's path names `ProviderCredential.InPath`
(`{credential}`), once and before any query, escaped as one segment's data (a key of dots, or a path whose resolution
drops the segment, refused). It's a per-call credential like the others, held by the address it was resolved to, and put
into it only at the last handler before the wire: every handler above, and .NET's own `System.Net.Http` events, which
log a path whole, see `{credential}`; its connection on the billed send's record and the span's `levee.provider.connection`; shown as
`{credential}` by a test's `VendorSend.Path` and compared by `Carries`, never read. A path naming the segment with no path
credential to fill it, or a path credential with no segment named, is refused before anything is sent. No rule refuses a
key interpolated into a path by hand: it's a string like any other segment, and a rule that judged by names would refuse
`keyword` and miss `k`; the guides send it as the credential.

**Why:** [the alpha.6.1 decision](per-call-credentials.md) held this because the path is in every URL anything records,
.NET's own HTTP spans among them. Those spans aren't made for a provider: Levee takes the propagator off its transport,
which takes .NET's diagnostics handler with it, so no `System.Net.Http` span or diagnostic event is made; the
`HttpClient`'s own events, which log the path, run above the last handler, where the key isn't yet; and the factory's
request logs are off; Levee's own logs and spans name a call by its provider and action alone. So the
path is the wire's and the vendor's, as a header is, and the key can be held to it like one. The vendor's adapter
interpolating its key named no connection on the record, so a tenant's send couldn't be told from the platform's.
