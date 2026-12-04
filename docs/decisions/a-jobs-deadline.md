---
status: built
release: 0.0.1-alpha.6.6
from: a consumer
---

# A job whose send is worthless after a time (a text after the appointment it reminds of)

Built: `JobOptions.Deadline`, the latest time Levee hands a send of the job's to a vendor. A run past it doesn't run the
operation; in its handler, an action that changes the vendor is checked before its billed record is opened and again
before each attempt is handed to the transport (after any backoff, and on the resend after a refused credential).
Past it the send is answered `job.deadline_passed`, never transient; a record that had committed is kept as never
reaching the wire. `OperationContext.Deadline` carries it to the handler and what it sends. An operation's job only:
`IJobs.StartAsync` with one is refused. Not part of `Unique`'s comparison. Workers are upgraded before producers set
one, since an older worker ignores it.

**Why:** a deadline checked by the handler, at its start, is crossed during a vendor's backoff or a slow record's commit,
and the late send is the one that costs. Only the client knows the last moment before the transport, so the check is
Levee's, at the same edge the billed record and the key are held at. A read is sent whatever the time: it changes
nothing at the vendor, and the job's own code decides what a stale answer means. A process has no one deadline: each of
its steps commits on its own, and a step that's too late is the step's to judge.
