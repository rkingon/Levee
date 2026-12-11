---
status: open
release: next
from: a consumer
---

# A billed send from a long step

Open, for [0.13.0](../roadmap.md#0130) if there's room, else the release after: a long step's adapter makes a billed
send, its record held to the process and the scope the step runs in, as an operation's is.

**Why:** a billed send's record is opened beside an operation's transaction, and a long step runs outside any, so the send
is refused there; a vendor call that runs for minutes and bills is exactly what a long step is for.
