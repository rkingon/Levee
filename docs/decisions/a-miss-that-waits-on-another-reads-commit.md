---
status: open
release: 0.0.1-alpha.6.1
from: the maintainer
---

# Concurrent misses of one key waiting on one read

Open: each miss runs its own factory, in its own operation. A miss could wait, bounded, for a read of the same key already
running to commit and keep what it read, then read that, and run its own factory only when the wait ends without it.

**Why:** HybridCache's stampede protection hands a factory's answer to every caller waiting on it, which is one
transaction's read answered in another, and runs the factory outside its operation
([the cache](caching-over-hybridcache.md)). A wait for what another read kept answers only what committed, but the waiting
read then lasts as long as the other operation does, the rest of its handler included; whether a cold key's extra reads
cost more than that is what an app's measurements decide.
