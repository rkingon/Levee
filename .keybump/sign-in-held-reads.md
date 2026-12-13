---
bump: patch
---

## Levee.Identity
- **A tenant-named scheme or trust read holds all it reaches to its partition:** a stream its handler opens, or reads
  (one opened before it too), runs in that partition or in no one's scope, and so does what that stream's admissions send;
  a read its handler sends for a partition of its own narrows the hold, never moves it. A stream's cleanup, run as a held
  read's pull is refused or as it disposes the stream, is held as that read is and as the stream's last pull was (both
  partitions' holds at once leave it no one's scope alone). A read kept across scopes that ends a stream keeps nothing,
  since that cleanup reads for the stream's last reader, not for it. Nothing it sends is answered from a
  `[Cached]` read's kept result, joins a fill in flight, or is kept.
