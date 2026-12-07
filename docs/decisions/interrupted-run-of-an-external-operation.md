---
status: open
release: 0.8.0
from: an audit
---

# An interrupted run of an External operation

Slotted into 0.9.0, among the gaps an audit found, beside `Acts.Once`: a pending marker recorded before an External effect acts, so the next run of a
job or a process stopped between acting and recording knows the effect may have happened, rather than acting again unseen.
A vendor's action through `Levee.Http` is held by its key today.

**Why:** An effect outside `Levee.Http` (an email over SMTP, an SDK's own call) of a job or a process stopped after it
acted but before its outcome was recorded (a shutdown, a crash, a lost lease) runs again, since delivery is at least
once and nothing in the platform can tell whether it acted. A vendor's action through `Levee.Http` is held by its key.

The alpha.3.1 trial asked for that marker on every outside call (one agent recorded only the calls answered): a call
recorded and committed before it goes out and finished after, so a call its caller abandons is still recorded, which
would replace the shared-interface shape Composition implements for a record that outlives the rollback. Of the rest it
asked for, a version is held before anything goes out by [a versioned edit refused as its root
loads](versioned-edit-names-its-root.md), and one act per key by `Acts.ByKey`.
