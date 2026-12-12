---
bump: patch
---

## Levee.Identity
- **A tenant-named scheme or trust read holds all it reaches to its partition:** a stream its handler opens, or reads
  (one opened before it too), runs in that partition or in no one's scope, and so does what that stream's admissions send;
  a read its handler sends for a partition of its own narrows the hold, never moves it. Nothing it sends is answered from a
  `[Cached]` read's kept result, joins a fill in flight, or is kept.
