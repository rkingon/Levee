---
status: open
release: 0.0.1-alpha.4
from: an audit
---

# A vendor with no idempotency key for an action that acts, or one that takes its key in the body

Open. Waits for an app that needs one; then a body-field key, or a pending marker recorded before the send, is what
would hold it.

**Why:** Such an action can't be declared `Acts.ByKey`, and declaring it `Acts.Reads` or `Acts.Idempotently` would be
untrue: its sends repeat at the vendor.
