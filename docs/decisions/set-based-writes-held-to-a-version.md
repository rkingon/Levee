---
status: open
release: 0.0.1-alpha.3
from: an audit
---

# Set-based writes held to an expected version

Open. A version-aware set-based path waits for an app that needs one.

**Why:** An `ExecuteUpdate` of a root's table runs past the unit of work, so it moves the root's `xmin` but isn't
compared with a caller's `ExpectedVersion`.
