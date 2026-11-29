---
status: built
release: 0.0.1-alpha.3.1
from: a trial
---

# A read answers no secret (LEVEE116)

LEVEE116 refuses `[Secret]` on what a read answers: a rule of its own, not a LEVEE104 case, since the operation is well
formed and only the mark is wrong.

**Why:** `[Secret]` on a result means shown once, so a keyed write answering it isn't replayed; marked on a view a read
answers, it broke replay of every edit answering that view and was shown on every read.
