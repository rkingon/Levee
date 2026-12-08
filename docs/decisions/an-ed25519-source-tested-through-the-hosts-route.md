---
status: open
release: next
from: a trial
---

# An Ed25519 source tested through the Host's route, with no way to sign its delivery

Open, slotted into [0.12.0](../roadmap.md#0120): either `Levee.Testing` signs an Ed25519 delivery for a test, as
`LeveeStandardWebhook.Delivery` does for an HMAC one, or [Testing it](../inbound.md#testing-it) shows the shape that
works without one: `Verify` held to a kept vector at that vector's time, the route to a delivery signed apart at the
test's.

**Why:** the guide says to post through the Host's route and, where the vendor publishes no vector, to keep one signed
apart. A kept vector's timestamp is outside the five-minute window minutes later, so the route refuses it; moving the
Host's clock moves the job store's with it; and .NET can't sign Ed25519, so a test can't make a fresh one itself.
