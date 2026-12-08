---
status: built
release: 0.11.0
from: app-a
---

# A running job cancelled by the write that makes it pointless

Built: `IJobs.CancelAsync(jobId, ct)`, from the handler of the write that makes a job or a process pointless, committed
with it: a job still waiting never runs, and a running one's cancellation token is signalled on whichever node runs it,
only once the write commits. Held to the jobs of the write's own scope, as each was authorized when it was enqueued
(recorded on its row, so an operation scoped by its input, or the platform's job enqueued from a tenant's write, is its
target's to cancel); the platform's write cancels any, and is the only one that cancels a job of no one's scope. A run
holding a write of its own open is cancelled once that write ends ([the guide](../jobs.md#a-job-cancelled-by-a-write)).

**Why:** a newer request superseding a running one, an undo and a stop each need the running job ended now, not at its
next check. Oxbow's client is no app code's (LEVEE018), so an app polled for it from the job, each its own way.
