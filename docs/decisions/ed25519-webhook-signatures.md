---
status: built
release: 0.11.0
from: a consumer
---

# Ed25519 webhook signatures (Telnyx, Discord, others)

Built: `InboundSignatures.Ed25519` beside the HMAC and Standard Webhooks helpers, over the vendor's timestamp, its separator
and the raw body, in a window, with any of the connection's public keys while one rotates; the keys sealed and opened as any
webhook key, `InboundKeyText.Base64` or `Hex` as the vendor issues them ([Signed with Ed25519](../inbound.md#signed-with-ed25519)).
.NET has no Ed25519, so core verifies with its own, verification alone, held to RFC 8032 and Wycheproof and as strict as
libsodium, rather than take a package or a native library for it.

**Why:** vendors that sign with Ed25519 leave each app writing the verification itself, the timestamp's window and the
key's encoding each its own way.
