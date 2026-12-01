---
status: declined
release: 0.0.1-alpha.6.1
from: the maintainer
---

# Invalidating a cached entry in every process's memory

Not Levee's: an invalidation's generation reaches the distributed store and the process that made it; another process reads
the generations it knows until its local expiry (`LocalCacheExpiration`, or a key's `LocalExpirySeconds`), then the store's.

**Why:** HybridCache has no backplane, and one of Levee's would be a channel every process listens on, with its own
delivery to hold. A short local expiry bounds how stale another process can be, which is what most apps need; one that
needs none sets the key's local expiry to what it can bear.
