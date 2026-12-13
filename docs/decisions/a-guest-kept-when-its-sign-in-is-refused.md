---
status: open
release: next
from: an audit
---

# A guest kept when the sign-in it promotes into is refused

Open, slotted into [0.15.0](../roadmap.md#0150): an external sign-in promotes the browser's guest into the account before provisioning or the app's admission is
judged, so a sign-in then refused ("isn't admitted here", or a provisioning that couldn't finish) has already moved the
guest's work into an account the person can't sign into. The guest is promoted only once the sign-in is admitted, and
a refused one leaves the guest and its work where they were.

**Why:** a guest's work is what the person came to keep; a refusal should cost them the sign-in, not the work.
