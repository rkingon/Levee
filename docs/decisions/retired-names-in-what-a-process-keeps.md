---
status: open
release: 0.8.0
from: an audit
---

# A retired name in what only a process keeps

Slotted into 0.9.0, among the gaps an audit found: what a process keeps (each process's input, each step's result) published
beside the operations, with readers of their own (a resumed process reads its input strictly and a step's result
tolerantly), so `diff` and `check` compare a retirement there as they do an operation's: a change to `catalog.json`'s
format and to what `diff` judges.

**Why:** [`[Retired]`](retired-member-names-reserved.md) holds a process's input and a step's recorded result as
declared (LEVEE115), but the catalog doesn't publish what a process keeps, so a retirement dropped there, and the name
taken again with another type, is a change `diff` and `check` never compare: a process started before both resumes
reading the old member as the new, and is stuck until its record is gone.
