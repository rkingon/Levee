---
status: open
release: 0.8.0
from: an audit
---

# A vendor with no idempotency key for an action that acts, or one that takes its key in the body

Slotted into 0.9.0: `Acts.Once`, a marker recorded before the send and a read naming whether it landed, run before any send
again after a lost answer. A key in the body (or the query) is built in 0.0.1-alpha.6.6: [where an action's key
goes](where-an-actions-key-goes.md).

**Why:** Such an action can't be declared `Acts.ByKey`, and declaring it `Acts.Reads` or `Acts.Idempotently` would be
untrue: its sends repeat at the vendor.
