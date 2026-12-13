---
status: open
release: next
from: a trial
---

# A provider id another tenant holds, answered by its own code

Open, slotted into [0.15.0](../roadmap.md#0150): in the Examples, `sign_on.configure` answers the generic `conflict` when another tenant already holds the provider id. It declares a code for that refusal, as `sign_on.verify_domain` declares `sign_on.domain_taken` when a second tenant tries to verify a domain, and the docs show it; Levee's generic uniqueness answer stays the fallback.

**Why:** a generic conflict tells the person nothing they can act on, and an agent copying the example learns to leave it that way.
