---
status: open
release: next
from: a trial
---

# An invitation accepted without Levee.Identity, its verified addresses written by hand

Open, slotted into [0.12.0](../roadmap.md#0120): an app signing people in with another provider registers verified
addresses in Levee's shape, read from the caller's own claims as Levee holds them, and a pipeline test of an invitation's
acceptance has the double it sends through.

**Why:** every agent of wave 0's trial wrote its own `IVerifiedAddresses`, reading `email` and `email_verified` from
the current HTTP request, since [the guide](../security.md#an-invitation-by-address) says only to register the
provider's own; a send through the dispatcher has no request, so two of them couldn't test an acceptance through the
pipeline at all.
