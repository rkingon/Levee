---
status: held
release: 0.12.1
from: an audit
---

# A child's name whose converter doesn't read back what it writes

Held for 0.13: a child is listed by its name as the model reads it, and polled by that name converted back to the stored
value. A converter that doesn't read back what it writes (stored `GENERAL`, read `general`, written `general`) lists a child
its own poll then answers gone. The page says a name's converter reads back what it writes
([per child](../inbound.md#per-child)).

**Why:** carrying the stored value from the listing to the poll, so a name needn't round-trip, is a change to what a poll's
child is, not a fix.
