---
status: held
release: 0.12.2
from: a consumer
---

# A running job cancelled at once, even while it holds a write open

Held: work that runs for minutes is a long step (`context.LongStepAsync`), which holds no write open and whose token is
signalled once the cancelling write commits; a job's own write is short, and its cancel waits for it to end ([Jobs](../jobs.md#a-job-cancelled-by-a-write)).

**Why:** cancelling the statement under an open write would roll back what the run decided mid-write, and a run's writes
are the shape a cancel waits for on purpose: the long work goes in the step built to be stopped.
