---
status: open
release: next
from: a consumer
---

# A catalog listing a caller what its admission refuses

Open, slotted into [0.11.0](../roadmap.md#0110): `ListsAsync` runs the app's admission beside its access policy, so a
caller the admission would refuse isn't shown the operation.

**Why:** a caller the admission refuses (a suspended organization's member) shouldn't be shown a catalog of what it
can't call.
