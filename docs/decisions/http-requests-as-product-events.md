---
status: held
release: 0.0.1-alpha.5
from: the maintainer
---

# An event per HTTP request

Held: an operation sent over `MapLeveeOperations` carries its route template and status on its own event, beside
`entry: http`; a request that never reaches the dispatcher (unauthenticated, an unknown operation, a body that won't
bind) is telemetry. The page a web sent a call from is that call's event's `ui` field
([the `ui` field](ui-events-and-the-ui-field.md)), never a pageview of its own.

**Why:** Product events are facts about operations, and a request is the transport that carried one: an event of its own
would count each call twice and invent a fact for what did nothing.
