---
status: open
release: 0.0.1-alpha.4
from: an audit
---

# An interrupted run of an External operation

Open. Waits for an app with such an effect; then an outcome recorded before it acts (a pending marker the next run
reads) is what would hold it.

**Why:** An effect outside `Levee.Http` (an email over SMTP, an SDK's own call) of a job or a process stopped after it
acted but before its outcome was recorded (a shutdown, a crash, a lost lease) runs again, since delivery is at least
once and nothing in the platform can tell whether it acted. A vendor's action through `Levee.Http` is held by its key.

The alpha.3.1 trial asked for that marker on every outside call (one agent recorded only the calls answered): a call
recorded and committed before it goes out and finished after, so a call its caller abandons is still recorded, which
would replace the shared-interface shape Composition implements for a record that outlives the rollback. Of the rest it
asked for, a version is held before anything goes out by [a versioned edit refused as its root
loads](versioned-edit-names-its-root.md), and one act per key by `Acts.ByKey`.
