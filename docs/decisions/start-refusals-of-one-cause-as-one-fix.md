---
status: held
release: 0.12.1
from: a trial
---

# A start refused for one cause, with one `Fix:`

Held for 0.13: a Host started on a 0.11.0 installation that keeps OAuth grants and registered clients refuses with each
check that found the schema short, each with its own `Fix:`. The first (the aggregates' hold) is the whole fix, and the
others are a part of it the reader has to notice. Sign-in's store isn't among what the start checks: a Host on
Levee.Identity whose Tool skipped `LeveeIdentitySetup.MigrateAsync` starts.

**Why:** each check names what it found and its own fix, so a refusal never claims more than it checked. Folding the checks
a schema upgrade answers into one refusal, with one fix, is a shape of the startup checks' own, not a fix release's;
[deploying#upgrading](../deploying.md#upgrading) gives the sequence in order meanwhile.
