---
status: built
release: 0.0.1-alpha.1
from: app-a
---

# SSE keep-alive and recheck

A stream sends keep-alives and rechecks its caller as it runs, running admissions at open and at each recheck.

**Why:** A stream outlives the authorization it opened with: a revoked key or a lost membership ends it, and idle
proxies don't.
