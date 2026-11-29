---
status: held
release: 0.0.1-alpha.1
from: app-a
---

# Sign-in endpoints that run internal operations as a principal taken from the request

Keep them in the Host.

**Why:** Turning credentials into a principal is authentication, the Host's job. They dispatch internal operations,
which `/ops` rightly refuses.
