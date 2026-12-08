---
status: open
release: next
from: app-a
---

# A vendor's answer read as it arrives

Open, slotted into [0.11.0](../roadmap.md#0110): a provider action whose answer is a stream (server-sent events, a
model's tokens), held to an idle timeout and a byte cap rather than the call's total timeout and `MaxAnswerBytes`, its
failures Levee's and its logs the exchange's shape.

**Why:** a model's answer streams, and the provider client reads a whole answer within 30 seconds and 4 MiB, so an app
that streams one calls the vendor around `Levee.Http`, with none of what it holds.
