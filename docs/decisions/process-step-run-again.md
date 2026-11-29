---
status: built
release: 0.0.1-alpha.5
from: an audit
---

# A process's step run again runs its writes once

Each write a process's step sends is kept under an idempotency key Levee derives from the process and the step, so a
rerun of the step (its run died, failed, snoozed or was rescued after the write committed but before the step was
recorded) is answered what the write committed, and its handler doesn't run again.

- **The key** is the process's job id, a hash of the step's name, and which of the step's sends of that operation it
  is (the first, the second), counted as each is sent; the operation is the key's own, as every key is. The same
  process derives the same keys on every run, and no other process, or step, derives them. A read takes none.
- **The loop rule.** A rerun matches each write to its first run's by that count, so a step sends the same writes in the
  same order on every run: what it sends depends only on what's recorded (the input, earlier steps' results). One that
  sends other input at the same count (a fresh id, a read made in the step) is refused before its handler runs, with its
  fix (a run-time check), rather than run twice.
- **Retention.** A step's key has no lifetime: it holds until the process completes, which releases its keys in a
  transaction held to the attempt (a superseded run's release rolls back, so its rescuer keeps them). A process that
  never completes keeps its keys while its job can be retried; `LeveeSchema.SweepEndedProcessKeys` removes them once
  the job is gone. A caller's key keeps its `IdempotencyKeyLifetime`.
- **Secrets.** A sealed process (jobs seal their inputs) keeps a step's answer sealed under the key, with Oxbow's
  protector, as it seals the step's record; an unsealed one can't send a write answering a `[Secret]` from a step, since
  a key that couldn't keep the answer would answer the rerun with nothing.
- **`Idempotency.None` stays refused.** A write sent outside a step isn't keyed and runs on every run, and a step's key
  holds only while the step keeps its name and its sends their order: a deploy that renames a step, or reorders what it
  sends, runs them again. An operation's idempotency is what it declares for every route it arrives by.

**Why:** a step sent its operation with no key, so a run that died after the step committed but before `StepAsync`
recorded it ran the handler again, and what the handler made fresh (`context.NewId()`, a send id) was made again: a
second job, a second charge with a key of its own. The guidance had apps key each send by what durably names it; Levee
holds it instead, with the store retried writes already use. Raised in a review of
[the key guidance](key-names-each-distinct-send.md).
