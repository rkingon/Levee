---
status: built
release: 0.0.1-alpha.2
from: a trial
---

# Built for alpha.2 from the alpha.1 trials

A `TestSupport` role; an optional port's `Default`; Composition calling an adapter's own registration; a Tool binding
only the ports it references; the composition's plumbing refused by hand (LEVEE020); `Levee.Testing`; `[ValueObject]`
and `[Description]` in every schema; `[SeparateContext]` for a bounded context Levee doesn't model (identity);
`IChangeSignals` over Levee's own LISTEN connection; processes (`IProcess<TInput>`) for long-running work. `check` fails
on suppressions; internal by default.

**Why:** Each is a shape the alpha.1 migrations needed and Levee didn't have (see [every wall inside
Levee](every-wall-inside-levee.md)).
