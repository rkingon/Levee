---
status: built
release: 0.9.0
from: the maintainer
---

# A send signed by the tenant's secret

Built: `ProviderCredential.Signed([connection.SecretA, connection.SecretB], s => s.Secret)` signs a send as Standard
Webhooks do (`webhook-id`, `webhook-timestamp`, `webhook-signature`), the outbound twin of
`InboundSignatures.StandardWebhooks`, computed at the last handler before the wire for each attempt over the bytes it
sends. Every live slot of a rotation signs. A write's `webhook-id` is its `Acts.ByKey` key, the same across retries and
reruns; a read's is minted for the call; a write that isn't keyed isn't signed. `VendorSend.SignedWith(secret)` asserts it.

**Why:** every app that sends webhooks writes the same HMAC by hand, and an app's code holding the secret is where it
leaks. The id is the key so the tenant deduplicates one act however often it's sent; doing so is the tenant's, which the
app's published contract says.
