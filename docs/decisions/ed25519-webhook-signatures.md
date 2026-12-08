---
status: open
release: next
from: a consumer
---

# Ed25519 webhook signatures (Telnyx, Discord, others)

Open, slotted into [0.11.0](../roadmap.md#0110): an Ed25519 verifier beside the HMAC and Standard Webhooks helpers, over
the raw body and the vendor's timestamp, with the connection's public keys.

**Why:** vendors that sign with Ed25519 leave each app writing the verification itself, the timestamp's window and the
key's encoding each its own way.
