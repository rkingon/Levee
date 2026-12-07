---
status: built
release: 0.9.0
from: an audit
---

# A retired name in what only a process keeps

Built: the catalog publishes each process beside the operations, under `processes`, by the name a queued job finds it by:
its input, and each step's result by its name (a template where the name is interpolated, `publish:{}`; each page of a
walk as `<name>:{}`; null where it's computed). `diff` and `check` hold the input as a queued job's, read strictly, and a
step's result as a kept answer, read tolerantly, so a retirement dropped there is breaking as it is in an operation. A
process gone, or its input renamed, is breaking; a step gone isn't, unless its name is computed, when it's held by its
result. A step written in a process's base or in a helper it hands its context to is the process's too.

**Why:** [`[Retired]`](retired-member-names-reserved.md) holds a process's input and a step's recorded result as
declared (LEVEE115), but the catalog didn't publish what a process keeps, so a retirement dropped there, and the name
taken again with another type, was a change `diff` and `check` never compared: a process started before both resumes
reading the old member as the new, and is stuck until its record is gone.
