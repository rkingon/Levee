---
status: held
release: 0.12.0
from: a trial
---

# A job's id taken from the caller's input compiles

Held: no rule refuses `IJobs.CancelAsync` handed an id read from the operation's input. The id is what the enqueue
answered, kept by what the write changes, and the cancel is held to the write's own scope, so a caller cancels at most a
job of their own scope; an operation that lets them name one is the app's to write against
[the guide](../jobs.md#a-job-cancelled-by-a-write).

**Why:** the id is a `long`, which carries nowhere it came from. A rule could refuse only `operation.JobId` passed
straight in, while the same id through a local, a helper or a row the write loaded by the caller's input passes, and the
right shape (the id kept on the aggregate the write changes) reads just like the last: a rule that moves the wrong code
around without stopping it teaches the wrong lesson. Refusing it soundly would take a job-id type `Enqueued` hands out
that an operation's input can't hold, a change to every app's enqueue for a harm the scope already bounds.
