---
status: open
release: next
from: the maintainer
---

# The brief grows without a ceiling

Open, slotted into [0.15.0](../roadmap.md#0150): `dotnet levee brief` is held to 100,000 characters and a 100-line index, and 0.14.0 filled both: three of its
workers dropped or trimmed an entry to fit, and a module's model has none. The brief keeps its index whole and short,
and an agent reads a need's entry when it reaches for it (by name, from the index), so a release adds an entry without
taking one away.

**Why:** the brief is how an agent learns Levee's shapes before it writes one; a shape it can't see is one it writes
its own way.
