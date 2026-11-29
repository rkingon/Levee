---
status: built
release: 0.0.1-alpha.1
from: a consumer
---

# Code several adapters share (a vendor transport)

The `Infrastructure` role: Kernel only, referenced by adapters and roots.

**Why:** Adapters still never reference each other; what they share sees nothing of the application. With it, every
project an app references must use Levee with a role: a project outside was a side door.
