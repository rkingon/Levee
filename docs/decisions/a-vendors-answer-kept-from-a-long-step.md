---
status: held
release: 0.29.0
from: the maintainer
---

# A kept answer sent from a long step

Held: a kept action sent from a process's long step (or from an access policy, an admission, a hosted loop) is sent each
time, never looked up or kept, and logged once per action as not kept.

**Why:** a kept answer's tokens are read in the operation's own transaction, with whether the credential it loaded is still
its row's; a long step runs outside any unit, holding no transaction or connection by design, so there's no snapshot to
read them in. Reading them beside it would key an answer to tokens newer than the credential it was sent with. Send the
lookup from the operation that starts the step, or from one the step sends, which keeps it.
