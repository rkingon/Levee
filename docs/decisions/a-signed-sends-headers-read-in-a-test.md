---
status: built
release: 0.17.0
from: a trial
---

# A signed send's headers and bytes read in a test

Built ([Webhooks](../webhooks.md#testing-it), [Providers](../providers.md)): `VendorSend.Header(name)` reads a signed send's
`webhook-id`, `webhook-timestamp` and `webhook-signature` (`ProviderCredential.Signed`, as Levee's outbound webhooks send),
and `VendorSend.Bytes` is the body's bytes exactly as sent (a client-credentials exchange's with its secret left out, as
`Body` is), so a test verifies a Standard Webhooks signature by hand, as the tenant's receiver does. Every other header a
handler set is still compared, never read.

Not taken:
- **Every header a handler set read:** an `Authorization` or an API key's header is a credential, and an assertion's message
  would print it.
- **A verifier of Levee's own in Levee.Testing:** `SignedWith(secret)` is one; what the trial wanted is to check the bytes the
  receiver gets with the receiver's own steps.
- **An `HttpMessageHandler` of the test's allowed under the fake:** the faked wire is the whole transport, so nothing of the
  app's sends what the test faked.

**Why:** a trial checking the signature itself found `Header("webhook-timestamp")` refused, and guessed the timestamp by
comparing each recent second; none of the three headers is the secret: they're what the receiver verifies by.
