---
status: open
release: next
from: a consumer
---

# `LeveeClient.SendAsync` taking an idempotency key

Open, slotted into [0.11.0](../roadmap.md#0110): `LeveeClient.SendAsync` takes an idempotency key, sent as
`Idempotency-Key`, so a web resends a write whose answer was lost and gets the first one's.

**Why:** the dispatcher already answers a keyed repeat, but a web's client had no way to send the key, so a lost write's
retry wrote twice or wasn't tried.
