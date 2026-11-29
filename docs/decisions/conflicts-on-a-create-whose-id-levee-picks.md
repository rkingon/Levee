---
status: open
release: 0.0.1-alpha.3.1
from: a trial
---

# `Conflicts` on a create whose id Levee picks

Open: LEVEE105's fix names a caller-chosen id or a natural key.

**Why:** A trial's agent declared every create `Conflicts`, though `context.NewId()` picked each id, so a repeat makes a
second row. The build can't tell who picks an id.
