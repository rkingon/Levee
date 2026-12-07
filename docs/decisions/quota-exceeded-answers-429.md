---
status: built
release: 0.9.0
from: a trial
---

# A spent quota answers 503

`quota.exceeded` answers HTTP 429 with `Retry-After`, its kind still `Unavailable` and transient. A code of Levee's may
carry a status of its own (`[LeveeCode(kind, Status = 429)]`), and a client reads it at that status or its kind's, so a
platform from before is still read; no new kind.

**Why:** it's the caller's own rate, and a generic client, a gateway or a balancer reads 503 as the platform down.
