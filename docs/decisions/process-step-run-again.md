---
status: built
release: 0.0.1-alpha.5
from: an audit
---

# A process's step run again runs its writes once

Each write a process's step sends is kept under an idempotency key made of what it is, so a rerun of the step (its run
died, failed, snoozed or was rescued after the write committed but before the step was recorded) is answered what the
write committed, and its handler doesn't run again.

- **The key** is the process (Oxbow's job table and the job's id: ids are each table's own), then a hash of the step's
  name, the caller's own key when a helper passes one, and the write's input with the kind of scope it runs in. The
  operation, the scope itself and the subject are the key's row's own. A write sent through the context or by a helper
  handed the run's principal is keyed alike; a caller's own key is part of the step's, never instead of it. A read takes
  none, nor a write sent outside a step, which runs on every run.
- **What it is, not when it's sent.** A rerun matches each write to its first by what it is, so the order it sends in,
  in parallel or not, and the sends it skips (one that failed the first time, a branch not taken) don't matter. A rerun
  that sends other input, or into another scope, sends another write: what a step sends is made of what's recorded (the
  input, earlier steps' results) for its rerun to send it again.
- **Twice in one run.** The same write sent twice in one run of a step would only be answered as the first, so the
  second is refused before its handler runs, with its fix (make each send's input name what it's for, or send the
  repeat from a step of its own). One that failed, nothing of it committed, may be sent again.
- **Retention.** A step's key has no lifetime. A periodic job of Levee's (`levee_process_keys`, every ten minutes, on the
  first queue the app works) removes a process's keys once Oxbow has written that its job completed, or the job is gone.
  Never the run itself: its completion isn't durable until Oxbow writes it, and a rescue in between reruns any step left
  unrecorded. A discarded or cancelled job keeps its keys while it's there to be retried. Oxbow's table is read by the
  schema's owner, in a function that answers nothing, so the app's role, which sees only the jobs its own transaction
  enqueued, reads none of it. A caller's key keeps its `IdempotencyKeyLifetime`.
- **Secrets.** A sealed process keeps a step's answer sealed under the key, with Oxbow's protector under a purpose of its
  own, as it seals the step's record. An unsealed one can't send a write answering a `[Secret]` from a step, however it
  sends it: a key that couldn't keep the answer would answer the rerun with nothing.
- **Before the upgrade.** An installation without the functions it needs refuses a step's write before its handler runs,
  naming `LeveeSchema.Upgrade`.
- **`Idempotency.None` stays refused.** A write sent outside a step isn't keyed and runs on every run, and a step's key
  holds only while the step keeps its name and its writes their input: a deploy that renames a step, or changes what it
  sends, runs it again. An operation's idempotency is what it declares for every route it arrives by.

**Why:** a step sent its operation with no key, so a run that died after the step committed but before `StepAsync`
recorded it ran the handler again, and what the handler made fresh (`context.NewId()`, a send id) was made again: a
second job, a second charge with a key of its own. The guidance had apps key each send by what durably names it; Levee
holds it instead, with the store retried writes already use. A key by each write's place among the step's sends was
built first and reviewed: a send that failed, or one sent in parallel, moved every place after it, so a rerun matched a
write to another's key. Raised in a review of [the key guidance](key-names-each-distinct-send.md).
