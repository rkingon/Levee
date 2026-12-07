---
status: open
release: 0.8.0
from: an audit
---

# A delivery's caller held through its hook itself and each item of a stream its handlers open

Slotted into 0.9.0, among the gaps an audit found: a delivery's sends through its `InboundSender`, and what their handlers send,
enqueue or open, are held to its binding, and a handler that sends or opens a stream as another caller is refused. Two
paths aren't: a send the hook itself makes as another principal (a Composition service that dispatches as its own, called
from `DeliverAsync`, outside any operation), and each item of a stream as it's read, which runs as the stream's caller.
Carrying the delivery's caller through both holds them the same.

**Why:** both are open to every binding, a tenant's included, and were before the platform's; held apart from the
release that added it rather than riding it.
