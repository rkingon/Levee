---
status: built
release: 0.9.0
from: an audit
---

# An interrupted run of an External operation

`IExternalEffects.OnceAsync(effect, key, act, landed, ct)`, from an External operation's handler: a pending marker
commits before the act runs, in a transaction of its own, and ends landed when it succeeds, over the store `Acts.Once`
uses. A run that finds it pending runs `landed` and acts again only where it answers absent; one that can't tell, or has
no read, answers `effect.may_have_acted`. A job's discard is told the effect may have reached (`JobDiscarded.MayHaveReached`),
and a platform operation lists the pending markers (`PendingAsync`) and settles one (`SettleAsync`), in a write the audit
records.

**Why:** An effect outside `Levee.Http` (an email over SMTP, an SDK's own call) of a job or a process stopped after it
acted but before its outcome was recorded (a shutdown, a crash, a lost lease) runs again, since delivery is at least
once and nothing in the platform can tell whether it acted. The marker is what tells, so it's Levee's, recorded at the
two points only the caller of the act knows, and committed apart from the operation, so a rollback after the act
doesn't take it. Settling is the platform's operator's, per marker: an External operation in the marker's own scope is
the code that met the ambiguity, not the authority to end it.

The alpha.3.1 trial asked for that marker on every outside call (one agent recorded only the calls answered): a call
recorded and committed before it goes out and finished after, so a call its caller abandons is still recorded. Of the
rest it asked for, a version is held before anything goes out by [a versioned edit refused as its root
loads](versioned-edit-names-its-root.md), and one act per key by `Acts.ByKey`.
