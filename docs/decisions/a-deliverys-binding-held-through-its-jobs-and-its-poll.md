---
status: open
release: next
from: a consumer
---

# A delivery's binding held through the jobs its handlers enqueue and its poll's hook

Open, slotted into [0.11.0](../roadmap.md#0110): every job a delivery's handler enqueues, and what a poll's hook sends,
runs held to the binding the delivery was accepted under, as the handlers' own sends and their streams already are.

**Why:** 0.10 held a delivery's own sends and streams to its binding and left its jobs and its poll's hook as not yet.
