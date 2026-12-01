---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# A fake of a vendor's wire every adapter's test writes for itself

Built: `services.AddLeveeVendorWire("acme")` (`Levee.Testing`), the wire of the provider its typed client names, set as
that provider's primary handler alone, so Levee's pipeline (its timeouts and retries, the provider's own handlers, a
billed send's record, a keyed one's key) runs above it as in production, and every other client keeps its own. Each send
takes the next answer the test queued, in order: a status with the vendor's JSON or one of its records, written as the
provider's wire writes it, with a `Retry-After` or other headers; the connection failing; or no answer until the
attempt's timeout. Each attempt is kept as it reached the wire (its action, attempt, method, path, query, headers, body,
key, connection and operation), its body read back as the vendor's record. What the action sent is read; what
authenticated it (the provider's handlers' headers, a [credential chosen per call](per-call-credentials.md)) is only
compared, so nothing the wire prints or refuses with, and no assertion's message, holds a credential. `generate adapter`'s
test fakes the wire with it, and the Sample's Lingo tests do.

A send with no answer left is thrown, naming the send, rather than answered with the last again: an answer that repeats
stands in for a send nobody meant (a retry the test didn't count, a billed action sent twice), and the test passes on an
answer queued for another. A vendor failing every attempt is queued once per attempt, which says how many the test
expects. Held: answering by route. One provider's sends come in the order its adapter makes them, which the queue
follows; an adapter that sends two of one provider's actions at once is the case that would need it, and none has.

**Why:** every adapter's test wrote the same handler (answers in turn, the last repeating, what it was sent kept), and
`generate adapter` wrote one more into every test it made. Each was wired with
`ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(...))`, which fakes every `HttpClient` the
app composes: a second provider (a token endpoint's client beside the API's) took answers queued for the first, and a
client that isn't a provider's was faked without the test saying so. Each kept the request's `Authorization` header as a
string beside its address, so a failing `Assert.Equal` printed the key. The wire is the one piece of an adapter's test
that's the same in every app, and fakes of it drifted in exactly the places Levee's pipeline is particular about.
