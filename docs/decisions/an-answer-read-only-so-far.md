---
status: built
release: 0.9.0
from: an audit
---

# A vendor's answer read only so far

Built: every provider's answer is read up to `ProviderOptions.MaxAnswerBytes` (4 MiB, set per registration, 1 KiB to
256 MiB), where it was read whole. One whose `Content-Length` says more is never read, and one that runs past it is read no
further; the send is then `provider.unexpected_response`, never tried again within its call. It holds for a tenant's
endpoint, a token endpoint and a body a handler of the app's answers itself, and a billed send's record keeps the status
the vendor answered.

**Why:** an unbounded read is a bug against any vendor, trusted or not: a vendor's fault, or a tenant's endpoint that
answers without end, holds a worker's memory as long as it's sent. What an action reads is a record, and no record a
platform reads is megabytes; one that is raises the cap where it's registered.
