---
status: built
release: 0.0.1-alpha.3
from: the maintainer
---

# Durable process steps

`ProcessContext.StepAsync` records each step's success with Oxbow (0.2.0-alpha.5), as Inngest and Temporal do, answering
a `Result` so a failure is retried rather than recorded; each write a process sends locks its attempt first, so a
superseded run can't commit.

**Why:** A process that resumed by reading its state needed an operation for every point it could stop at. Oxbow's steps
made a durable step Levee's to offer.
