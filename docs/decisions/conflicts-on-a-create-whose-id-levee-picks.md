---
status: open
release: 0.8.0
from: a trial
---

# `Conflicts` on a create whose id Levee picks

Slotted into 0.9.0, among the gaps a trial found: a `Conflicts` create that can succeed twice refused: its new root's id is
`context.NewId()` and no unique natural key refuses the repeat. Until then LEVEE105's fix names a caller-chosen id, and a
create keyed by `context.NewId()` declares `Conflicts` only where a unique natural key refuses its repeat.

**Why:** A trial's agent declared every create `Conflicts`, though `context.NewId()` picked each id, so a repeat makes a
second row. The build can't tell who picks an id.
