---
status: open
release: next
from: a trial
---

# A provider id another tenant holds, answered by its own code

Open, slotted into [0.15.0](../roadmap.md#0150): a tenant configuring a provider whose id another tenant's row already holds is answered Levee's generic
`conflict`, where one domain verified by two tenants has the declared `sign_on.domain_taken`. The conventional shape
answers both with a code the operation declares, and the docs show it.

**Why:** a generic conflict tells the person nothing they can act on, and an agent copying the example learns to leave
it that way.
