---
status: built
release: 0.20.0
from: a consumer
---

# A vendor's answer read as its bytes

Built: an action's read takes a body that's no record (a PDF, an image, a tenant's export) as its bytes,
`reply.Bytes(expectedMediaType)`, held to that one media type: an answer of another, or none, is
`provider.unexpected_response`. It's the body Levee already read whole within `MaxAnswerBytes`, so nothing streams and the
cap holds. Only an `Acts.Reads` action sent whole reads bytes; one that changes the vendor, or a streamed send, is answered
`provider.unexpected_response` with its fix, never sent again. An action that names its own `Accept` sends only it, so a
vendor that negotiates sends the document asked for.

**Why:** a fixed provider could reach such a body only through a handler of the app's rewriting it into a record after the
capped read, and a tenant's endpoint, which takes no handler, not at all: an app couldn't read a tenant's document in-band.
A JSON body the app reads stays one of the vendor's records: LEVEE023 holds every typed read, though not what an app makes
of bytes it took, so bytes are for a body it keeps as sent. An action that changes the vendor answers what it did, which
the app is held to as a record.
