---
status: built
release: 0.0.1-alpha.1
from: apps
---

# Test fakes composed only when marked `[Adapter]`

A test's fakes are composed only when marked `[Adapter]`.

**Why:** A test wires its own fakes; composing them too gave every port a second, unwanted adapter.
