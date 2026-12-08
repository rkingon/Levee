---
status: open
release: next
from: a trial
---

# A job's id taken from the caller's input compiles

Open, slotted into [0.12.0](../roadmap.md#0120): whether a rule refuses `IJobs.CancelAsync` handed an id read from the
operation's input.

**Why:** [the guide](../jobs.md#a-job-cancelled-by-a-write) says the id is the one its enqueue answered, kept by what
the write changes, never taken from the caller, yet an operation taking it from its input builds and passes `check`.
The scope holds, another scope's id cancelling nothing, so what's left open is a caller cancelling a job of their own
scope they didn't start.
