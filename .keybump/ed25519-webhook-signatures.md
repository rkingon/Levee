---
bump: minor
---

## Levee
- **`InboundSignatures.Ed25519`:** a vendor that signs with Ed25519 (Telnyx, Discord's interactions) verified over its
  timestamp, its separator and the raw body, `Ed25519(envelope, material, now, signatureHeader, signatureText,
  timestampHeader, separator, tolerance)`, in a window (5 minutes unless given another), any of the connection's public
  keys verifying while one rotates, a key that isn't one matching nothing; `Ed25519(publicKey, signature, parts)` for a
  message built otherwise. `InboundSignatureText` says how the vendor writes its signature (base64 or hex), and
  `InboundKeyText.Hex` reads a public key issued as hex. .NET has no Ed25519, so core verifies with its own, verification
  alone, held to RFC 8032's vectors and Wycheproof's corpus and as strict as libsodium, with no package
  ([decision](docs/decisions/ed25519-webhook-signatures.md)).

## Docs
- **[Signed with Ed25519](docs/inbound.md#signed-with-ed25519):** a Telnyx source and its registration, Discord's
  interactions as a hand-written route, and a source tested against a vector signed apart from the app where the vendor
  publishes none.
