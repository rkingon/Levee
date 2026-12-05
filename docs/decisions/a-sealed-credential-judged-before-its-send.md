---
status: held
release: 0.0.1-alpha.6.12
from: a consumer
---

# A sealed credential's open judged before a send: `Sealed<T>.TryOpen`

Held: the send answers the judgement, `provider.credential_unreadable` or `provider.credential_unavailable`, before
anything is recorded or sent, and the app's `ICredentialOpenings` is told each opening's outcome. An app that must know
before it sends (a connection's health on a screen) sends the vendor's cheapest read, or keeps the last outcome its hook
was told.

**Why:** `Sealed<T>` is in Levee's core, with no key ring, and nothing of the app's reads it; a judgement on it would
decrypt into code the app calls, only to throw the plaintext away, and it's check-then-act, since the send judges again
anyway and may come out otherwise. Reopened when a consumer shows a case the send's answer and the openings hook can't
serve.
