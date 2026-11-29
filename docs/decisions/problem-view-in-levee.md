---
status: built
release: 0.0.1-alpha.1
from: app-a
---

# `ProblemView` in `Levee`

`ProblemView`, the one wire shape for a failure, ships in the `Levee` package.

**Why:** A client (an SDK) reads failures with Levee's own type, not a copy that drifts.
