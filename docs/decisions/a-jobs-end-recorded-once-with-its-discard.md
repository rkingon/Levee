---
status: built
release: 0.0.1-alpha.6.6
from: a consumer
---

# A job that ends unfinished marks what it was for (a message failed once its sends are spent)

Built: `IDiscardedAs<TDiscard>` on a job's operation, which writes, `TDiscard` an internal `Effects.Write` operation of
the same scope kind (LEVEE123, and the catalog as it's made). Levee keeps each such job's end, by the job alone: its
success in its operation's own unit, under the attempt's lock; or, when a run ends it (its attempts spent on a failure
that may pass, a refusal, its deadline, a crash past its attempts), the end recorded once under the same lock, with
`JobDiscarded` frozen (why, the last code and kind, the attempts, whether a billed send of the job's may have reached its
vendor). The discard is made from that and the input once, kept sealed where jobs seal, and delivered once as the job's
caller in the scope it was authorized in; its unit records it delivered. A refusal of it is recorded and logged at
error; a failure that may pass waits, using no attempt. A caller the app's `IJobPrincipals` no longer restores as who
enqueued it is refused with no app code run. A pending end whose job is cancelled or pruned is delivered by Levee's own
periodic settling. A discard sends no write, no billed send and no vendor-changing action. The attempt guard holds an
operation's job too, taken as its unit opens, before anything billed is sent.

The ends are Levee's alone: held to the attempt's lock, the discard's own unit, or a transaction Levee's bookkeeping
marks its own (`levee.job_end`), which runs no app code, and refused to app SQL at build (LEVEE004). A job queued with a
discard its operation no longer declares keeps its recorded end; a pending one is refused `job.discard_undeclared`, and
settling runs wherever the schema keeps ends, whatever the catalog declares now.

Held: the ends Oxbow decides with no run of Levee's (a cancel through its client, a unique key's conflict, the crash
margin spent) are logged and their discard sent through Oxbow's own hook, best-effort, under the same record, not
guaranteed. A job enqueued before 0.0.1-alpha.6.6 has none, and a worker from before it ignores a discard, so workers are
upgraded before a producer enqueues one.

**Why:** Oxbow's discard hook is best-effort (a node that dies loses it, and it may run twice), and what an app writes in
its place (a catch in the handler, a sweep over rows stuck in sending) misses the crash between the operation's
commit and Oxbow's, or marks failed a message whose success committed. The end is the job's one fact, so it's recorded
once where the success is, and the discard follows the record, not the hook. Its effect is its own unit's so that one
record covers it: a discard that reached a vendor would need an end of its own.
