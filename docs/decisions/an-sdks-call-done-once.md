---
status: built
release: 0.27.0
from: a consumer
---

# An SDK's call done once

Built: an `Acts.Once` action's call through its vendor's SDK, `SendAsync(call, sendId, landed, ct)`, under the marker a typed
request's is. The claim is taken as the SDK's request reaches the transport, so a call that builds none claims nothing. Where
an earlier send may have landed the request isn't sent, and what the read finds is the call's answer, whatever the SDK makes of
its request never being answered. LEVEE023 and the client refuse one made without the read.

With it, for every `Acts.Once` action: a 429 leaves the marker unsent, so a later run sends it (answering a request
with no body, or with `Expect: 100-continue`, it stays pending: .NET may have sent that one twice over a closed connection); and a landed marker answers `Unit` where the
read can't tell, for an action that answers nothing. There a 2xx the action's read or SDK made a failure of (S3 answers a
copy's error under a 200) is left pending, so no run is told it was done.

**Why:** Amazon SES takes no idempotency key and finds no mail by anything the app chose, and is reached by its SDK, which signs
its requests; so each mail had to be declared as something it isn't. It was refused because an SDK has no read Levee can run
first; but the read is the app's own delegate, and needn't be the SDK's. With no lookup at all the read can only answer `Unknown`,
which is why a throttled mail and one already landed can't be left for the read to settle.
