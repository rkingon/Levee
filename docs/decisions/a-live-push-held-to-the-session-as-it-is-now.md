---
status: open
release: 0.11.0
from: an audit
---

# A live push held to the session as it is now

Open, slotted into [0.12.0](../roadmap.md#0120): a push made after the stream's `Recheck` interval is sent only with the
session's current token, never the one the stream opened with.

**Why:** 0.11.0's release audit found a live push still using its opening token past the interval; #158 ended a stream
at its token's refresh, and this closes the window before it.
