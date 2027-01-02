---
status: built
release: 0.37.0
from: the maintainer
---

# An ended partition's jobs and processes end once, never a loop of failed attempts

Built: once a partition has ended, a job of it, scheduled or not, a process and a pending discard each end once with
`scope.ended` recorded, and aren't attempted again ([A job in an ended partition](../jobs.md#a-job-in-an-ended-partition)).
A job's unit is refused as it opens and the job is cancelled; one declaring a discard has its end recorded refused, the
discard never sent. A process is checked before its body runs; one running as the partition ends finishes its step, and
from the first unit it's refused in its partition nothing of that run follows, whatever the process does with the refusal,
a step that acts with no unit to meet (a port's read, a long step) checking the partition first. A retry by hand is refused
the same way, once. Rows from before targets were kept are held by what their envelopes say.

Only an ending that has committed ends work, told by a unit's open in the partition, never by a send's answer, which a
handler may give and the ending's own write gives a writer beside it before it commits. What may pass keeps its retries: an
ending not yet committed, `store.contention`, any transient failure, and a failed read of the partition, which waits without
spending an attempt. The platform's work and another partition's are untouched.

**Why:** an ending refused a job's unit already, and the job was cancelled, but a process threw on the refusal as apps write
them and was retried until its attempts ran out, each run doing again what it does outside the store before its first unit.
What an ended partition's work can still do is nothing, so its end is the one fact to record, once.
