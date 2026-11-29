---
status: built
release: 0.0.1-alpha.5
from: a trial
---

# `[Personal]` on a result

It means what it says now: a result is kept (a write's audit record, a read's product event, `IOperationOutcome`), and a
`[Personal]` value there is `"[personal]"`, as on an input ([product analytics](product-analytics-first-party.md)).

**Why:** Both of a trial's agents marked view fields `[Personal]`, when a result wasn't kept anywhere and the mark did
nothing. Once results reach the audit and the drains, the mark is the protection it read as.
