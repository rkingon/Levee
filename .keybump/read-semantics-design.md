---
bump: patch
---

## Docs
- **A read that records a write of its own, and a read that waits on a lock, each proposed for 0.24:** their decisions,
  still open, now hold the design: a read naming the idempotent, versioned writes it records (`Records`), and a write and
  a read naming one lock (`[OneAtATime]`), the read waiting for the write in flight before it takes its snapshot.
  [The roadmap](docs/roadmap.md) lists them.
