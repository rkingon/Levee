---
status: held
release: 0.0.1-alpha.1
from: app-a
---

# A hand-built HTTP envelope for the app's own clients

`MapLeveeOperations`, or name what it can't do.

**Why:** Projections are generated, with no logic of their own; a second wire shape is a second set of rules. Only the
app's own SDK called the envelope, and that's what `/ops` is for. An app's own typed routes reuse `LeveeProblems`.
