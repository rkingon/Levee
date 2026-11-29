---
status: built
release: 0.0.1-alpha.1
from: app-b
---

# COMMIT is never cancelled by the caller

Once sent, COMMIT runs to its answer whatever the caller's cancellation.

**Why:** A cancel mid-COMMIT leaves nobody knowing whether it happened.
