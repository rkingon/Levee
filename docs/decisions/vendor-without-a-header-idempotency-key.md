---
status: built
release: 0.9.0
from: an audit
---

# A vendor with no idempotency key for an action that acts, or one that takes its key in the body

A fourth kind, `Acts.Once`: Levee holds the action to one send per key by a marker of its own, committed before anything
leaves, beside the operation, as a billed send's record is. It's sent with `SendAsync(request.WithIdempotencyKey(sendId),
landed, ct)`, `landed` a read of the vendor's answering `Landing.Of(record)`, `Landing<T>.Absent` or `Landing<T>.Unknown`.
One run holds the marker at a time, by a claim with a lease checked again at the last handler before each hand-off; the
wire's evidence ends it (its own 2xx landed, nothing handed over or its credential refused unsent, anything else
pending); a later run sends again only where the read says absent, and answers `effect.may_have_acted` where it can't
tell. A key in the body (or the query) is built in 0.0.1-alpha.6.6: [where an action's key goes](where-an-actions-key-goes.md).

**Why:** Such an action can't be declared `Acts.ByKey`, and declaring it `Acts.Reads` or `Acts.Idempotently` would be
untrue: its sends repeat at the vendor. A marker alone isn't enough: a run that finds one pending can't tell a send that
landed from one that never left, so the vendor's read decides, and only a read that says absent sends again, since a
vendor still at work past the call's timeout would otherwise be sent the act twice. What can't be told is left to the
job's discard or an operator, never guessed.
