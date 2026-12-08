---
status: open
release: 0.11.0
from: an audit
---

# An authorization code exchanged exactly as registered

Open, slotted into [0.12.0](../roadmap.md#0120): the token request goes to the token endpoint's path exactly as
configured, and the redirect URI is sent exactly as it was registered, never normalized.

**Why:** 0.11.0's release audit found both normalized; a vendor that compares the redirect URI byte for byte refuses the
exchange, and a code is spent once.
