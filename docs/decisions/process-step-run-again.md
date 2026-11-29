---
status: built
release: 0.0.1-alpha.5
from: an audit
---

# A process's step run again runs its writes once

Each write a process's step sends is kept under an idempotency key made of what it is, so a rerun of the step (its run
died, failed, snoozed or was rescued after the write committed but before the step was recorded, or Oxbow ran the job
again) is answered what the write committed, and its handler doesn't run again.

- **The key** is the process (Oxbow's job table and the job's id: ids are each table's own), then a hash of the step's
  name, the caller's own key when a helper passes one, and the write's input with the kind of scope it runs in. The
  operation, the scope itself and the subject are the key's row's own. A write sent through the context or by a helper
  handed the run's principal is keyed alike; a caller's own key is part of the step's, never instead of it. A read takes
  none.
- **Outside a step** a write gets no step key, and runs again on every run; one a helper sends with a key of its own is
  held to that key, for its lifetime, as any caller's is.
- **What it is, not when it's sent.** A rerun matches each write to its first by what it is, so the order it sends in,
  in parallel or not, and the sends it skips (one refused the first time, a branch not taken) don't matter. The input is
  hashed as it reads, not as it was written: a number by its value (`1.0` is `1.00`, `-0` is `0`), whoever wrote it (a
  value object's own converter too), an instant at UTC, each as a value or a dictionary's key, and a member holding null
  left out, so a nullable member a later release adds leaves a write in flight the same write. Any other default is a
  value like another, written as it is: whether a member has one is the contract's to change, and the same value with or
  without a default is the same write. A rerun that sends another value, or into another scope, sends another write:
  what a step sends is made of what's recorded (the input, earlier steps' results) for its rerun to send it again.
- **Contract changes.** `dotnet levee diff` holds every write a process may send to this: a member added with a default
  that isn't null, or a default changed, is breaking, its message saying a step in flight would send the write again
  under another key; a nullable member added is compatible. A change a queued job couldn't read is breaking already, for
  every operation a process may send, since a job may run each of those.
- **Twice in one run.** The same write sent twice in one run of a step would only be answered as the first, so the
  second is refused before its handler runs, with its fix (make each send's input name what it's for, or send the
  repeat from a step of its own). One answered a failure may be sent again: under the same key, it's answered what
  committed, if anything did, or runs.
- **Retention.** A step's key has no lifetime: it's kept while its job's row is in Oxbow's table, in any state (Oxbow may
  run a job again from any state it keeps, completed included), and removed by the first sweep after the row is gone,
  which Oxbow removes after its retention for completed, discarded and cancelled jobs. The sweep is a periodic job of
  Levee's (`levee_process_keys`, every ten minutes, on the first queue the app works, by name), never the run. It reads
  the job table as the owner of Levee's functions, and only a table the owner named (`LeveeSchema.ProcessJobTable`,
  which `dotnet levee db schema --jobs` prints, and `LeveeSchema.Upgrade` runs for Oxbow's own `public.oxbow_job` where
  it's there, as `LeveePostgres` does with jobs); where row-level security would hide a job from that owner, which would
  read as gone, it's refused and deletes nothing. The runtime role reads none of the job table. A caller's key keeps its
  `IdempotencyKeyLifetime`.
- **Secrets.** A sealed process keeps a step's answer sealed under the key, with Oxbow's protector under a purpose of its
  own, as it seals the step's record. An unsealed one can't send a write answering a `[Secret]` from a step, however it
  sends it: a key that couldn't keep the answer would answer the rerun with nothing.
- **Before the upgrade.** An installation without the functions it needs refuses a step's write before its handler runs,
  naming `LeveeSchema.Upgrade`.
- **`Idempotency.None` stays refused.** A write sent outside a step isn't keyed by its step, and a step's key holds only
  while the step keeps its name and its writes their value: a deploy that renames a step, or changes what it sends, runs
  it again. An operation's idempotency is what it declares for every route it arrives by.

**Why:** a step sent its operation with no key, so a run that died after the step committed but before `StepAsync`
recorded it ran the handler again, and what the handler made fresh (`context.NewId()`, a send id) was made again: a
second job, a second charge with a key of its own. The guidance had apps key each send by what durably names it; Levee
holds it instead, with the store retried writes already use. A key by each write's place among the step's sends was
built first and reviewed: a send that failed, or one sent in parallel, moved every place after it, so a rerun matched a
write to another's key. Raised in a review of [the key guidance](key-names-each-distinct-send.md).
