---
status: open
release: next
from: a consumer
---

# A drain held back by a handler waiting on a vendor

Open, slotted into [0.11.0](../roadmap.md#0110): a drain reads only what's committed, so it no longer waits on a run's
attempt lock while that run's handler waits on a vendor.

**Why:** a consumer found its drains held back while a handler waited on a vendor; what a drain sends out is what's
already committed, so a vendor's wait shouldn't delay it.
