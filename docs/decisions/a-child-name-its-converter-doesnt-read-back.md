---
status: held
release: 0.12.1
from: an audit
---

# A child's name whose converter doesn't read back what it writes

Held: a child is listed by its name as the model reads it, and polled by that name converted back to the stored value, so
a name's converter reads back what it writes ([per child](../inbound.md#per-child)). A converter that doesn't (stored
`GENERAL`, read `general`, written `general`) lists a child its own poll then answers gone.

**Why:** `InboundPoll.Child` is the name the app's model holds, never the text it's stored as, and a converter that
round-trips is what EF needs of it anyway; carrying the stored value from the listing to the poll instead would make a
poll's child the stored text, for a converter that's wrong everywhere else it's used too.
