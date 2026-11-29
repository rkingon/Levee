---
status: held
release: 0.0.1-alpha.5
from: the maintainer
---

# An event per HTTP request

Held: an operation sent over `MapLeveeOperations` carries its route template and status on its own event, beside
`entry: http`; a request that never reaches the dispatcher (unauthenticated, an unknown operation, a body that won't
bind) is telemetry, and a pageview is `Levee.Web`'s, in alpha.6.

**Why:** Product events are facts about operations, and a request is the transport that carried one: an event of its own
would count each call twice and invent a fact for what did nothing.
