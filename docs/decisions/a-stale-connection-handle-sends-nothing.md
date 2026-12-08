---
status: open
release: next
from: an audit
---

# A connection's handle loaded before its grant changed sends nothing

Open, slotted into [0.12.0](../roadmap.md#0120): an operation that loaded a connection's row before another removed it
or replaced its grant can't start a consent with that handle, or send with it, once the change has committed.

**Why:** 0.11.0 decides each send, handoff and refresh against the grant's row, locked, so a disconnect fences the
consent the connection held: a node that loaded it before sends with it no more
([its decision](a-users-consent-exchanged-and-its-grant-kept.md)). An operation that loaded the row before the change
committed can still start a new consent with that handle and send with it, the one window
[connections](../connections.md#a-users-consent) documents as left.
