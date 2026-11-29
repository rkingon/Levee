---
status: held
release: 0.0.1-alpha.1
from: apps
---

# Follow a handler's helpers in LEVEE110

No: `RefuseUndeclaredErrors` in tests instead.

**Why:** A helper's codes aren't all reachable from every caller: following them would demand codes an operation never
returns. Tests exercise the paths that are.
