---
status: built
release: 0.12.0
from: a trial
---

# An Ed25519 source tested through the Host's route, with no way to sign its delivery

Built: `Levee.Testing` signs an Ed25519 delivery for a test, as `LeveeStandardWebhook.Delivery` does an HMAC one:
`LeveeEd25519Webhook.Delivery(path, privateKey, body, signatureHeader, text, timestampHeader, separator)` signs as
`InboundSignatures.Ed25519` verifies with the same arguments, at the Host's time, and `LeveeEd25519Webhook.PublicKey`
gives the connection the key. It's RFC 8032's signing in the test package alone, for a test's own key: not constant time,
and nothing of production's. [Testing it](../inbound.md#testing-it) shows it beside the vendor's kept vector, which still
holds `Verify` to the vendor's bytes.

**Why:** the guide says to post through the Host's route and, where the vendor publishes no vector, to keep one signed
apart. A kept vector's timestamp is outside the five-minute window minutes later, so the route refuses it; moving the
Host's clock moves the job store's with it; and .NET can't sign Ed25519, so a test couldn't make a fresh one itself.
