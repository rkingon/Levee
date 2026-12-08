---
status: open
release: next
from: the maintainer
---

# The brief restructured, its rules one line each

Open, slotted into [0.12.0](../roadmap.md#0120): each rule in the brief becomes one line, its number and what it holds,
its full fix staying in the build's message and `dotnet levee explain`. The needs index stays, each need trimmed to its
call, its `page#heading` pointer carrying the depth. The stance, the roles, the pipeline and the error codes stay whole.
The target is about 80k characters under the unchanged 140k budget, held only if a trial of fresh agents building from
the new brief does no worse than from the old: no more build errors before the code is right, no more needs missed.

**Why:** after 0.11.0 the brief sat at 136k characters of its 140k, its text already at a floor short of cutting what it
says, so 0.12.0's features would have no room. A rule's fix is read where the build refuses the code; the brief only
needs to say the rule is there.
