---
status: held
release: 0.0.1-alpha.1
from: app-b
---

# Read tables before there's a caller (a token endpoint, a status check)

Internal operations.

**Why:** The platform's own operations go through the same pipeline; `Internal` keeps them off every projection.
