---
status: built
release: 0.0.1-alpha.1
from: the maintainer
---

# A job honours its failure's `RetryAfter`

A job failing with a `RetryAfter` comes back then. Built in Oxbow first (`JobRetryException`, 0.2.0-alpha.3), since a
worker choosing its delay is Oxbow's to offer.

**Why:** A vendor's rate limit says when to come back; Oxbow's backoff would guess. Asked with the failure contract.
