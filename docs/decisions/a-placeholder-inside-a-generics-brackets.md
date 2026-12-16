---
status: held
release: 0.17.0
from: a trial
---

# `ConsentRefused<<YourConsentRefusedPage>>()` reads as doubled brackets

Held: a Fix's placeholder is angle brackets around a name beginning `Your` ([a rule's message](../contributing.md#a-rules-message)),
so inside a generic's own brackets it reads `<<YourConsentRefusedPage>>`, as `AddLeveeProvider<<YourVendorClient>>` and
`Sealed<<YourClientCredential>>` do. Pasted, it doesn't compile until the page is named, which is the point. A web's
startup check that nests one says first what goes there, "your page's type in place of `<YourConsentRefusedPage>`", so
the doubled brackets read as the placeholder they are.

**Why:** one placeholder form across every message is what an agent pastes from; a second, bracket-less form for a generic
would be a name it could paste and build by accident.
