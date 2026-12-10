---
status: open
release: next
from: a trial
---

# LEVEE127 and LEVEE128 disagree on a subscription's test

Open, slotted into [0.12.0](../roadmap.md#0120): a subscription's test that LEVEE127's fix names
(`Dispatcher.SubscribeAsync`) counts as a send for LEVEE128, its refusal asserted as any send's is.

**Why:** a trial agent followed LEVEE127's fix and LEVEE128 then refused `Outcomes.Failed` on `SubscribeAsync`'s
result, so it asserted the error by hand: two rules whose fixes contradict leave the build no instructions.
