---
status: built
release: 0.12.0
from: a trial
---

# A job cancelled on purpose logged as a failed attempt

Built: a job's or a process's run that stops on its token because `IJobs.CancelAsync` asked it to during this attempt (the
row's cancel mark, read again for that attempt) is logged at Information as cancelled, and handed to Oxbow as a run not
run, which Oxbow logs as no failure and its completer turns into the cancel the mark asks for. A stop of any other cause
(the node shutting down, a timeout) is Oxbow's as it was.

**Why:** the run ended as [the guide](../jobs.md#a-job-cancelled-by-a-write) says, never run again, but Oxbow logged it
as a failed attempt at Warning, and an alert on the job store's warnings fired on a cancel the app asked for.
