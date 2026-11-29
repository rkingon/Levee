---
status: built
release: 0.0.1-alpha.1
from: a fork
---

# Auth shape

The host establishes a `Principal` (a projection's principal hook, `IJobPrincipals`); `IAccessPolicy` decides.

**Why:** Authentication is the host's; authorization is one decision, in one place.
