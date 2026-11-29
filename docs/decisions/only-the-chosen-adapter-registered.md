---
status: built
release: 0.0.1-alpha.1
from: app-b
---

# Only the chosen adapter registered

Only the adapter a port's selection chooses is registered.

**Why:** An adapter a deployment doesn't use shouldn't need its dependencies to resolve.
