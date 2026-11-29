---
status: open
release: 0.0.1-alpha.5
from: an audit
---

# A retired name in what only a process keeps

Open. Holding it means publishing those shapes (each process's input, each step's result) beside the operations, with
readers of their own (a resumed process reads its input strictly and a step's result tolerantly): a change to
`catalog.json`'s format and to what `diff` judges, a feature of its own rather than part of retirement.

**Why:** [`[Retired]`](retired-member-names-reserved.md) holds a process's input and a step's recorded result as
declared (LEVEE115), but the catalog doesn't publish what a process keeps, so a retirement dropped there, and the name
taken again with another type, is a change `diff` and `check` never compare: a process started before both resumes
reading the old member as the new, and is stuck until its record is gone.
