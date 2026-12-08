---
status: open
release: next
from: a trial
---

# A job cancelled on purpose logged as a failed attempt

Open, slotted into [0.12.0](../roadmap.md#0120): a job or process cancelled by `IJobs.CancelAsync` is logged as
cancelled, not as a failed attempt at Warning.

**Why:** the run ends as [the guide](../jobs.md#a-job-cancelled-by-a-write) says, never run again, but the log reads as
a fault, and an alert on the job store's warnings fires on a cancel the app asked for.
