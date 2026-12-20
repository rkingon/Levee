---
status: held
release: 0.20.0
from: a trial
---

# Every start refusal a schema upgrade answers, folded into one `Fix:`

Held: a Host started on a database its upgrade hasn't finished refuses with each check that found what it needs short,
each with its own `Fix:`, and one step of the upgrade (the Tool's migrations, a module's install, its grants) may answer
several of them. Each check still says what it found and its fix alone, and [Upgrading](../deploying.md#upgrading) gives
the steps in order. Split from [a start refused for one cause](start-refusals-of-one-cause-as-one-fix.md), which asked it
first.

**Why:** each check names what it found and its own fix, so a refusal never claims more than it checked. Folding the
checks one upgrade answers into a single refusal means judging which findings share a cause, across core and every module,
before any of them is reported: a shape of the startup checks' own that no app has needed past the sequence the upgrade
page already gives.
