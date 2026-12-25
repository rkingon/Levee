---
bump: patch
---

## Docs
- **A read that records a write of its own, and a read that waits on a lock, each proposed for 0.24:** their decisions,
  still open, now hold the design: a read naming the idempotent, versioned writes it records (`Records`), and a write and
  a read naming one lock (`[OneAtATime]`), the read waiting for the write in flight before it takes its snapshot.
  [The roadmap](docs/roadmap.md) lists them.
- **0.23's trial answered in both:** a record stays its read's caller's (another principal declined, a consent-refusal
  mark of Levee's own left open), may be held to the inputs it observed (`ReadInputs`) instead of its root's version, and
  follows `[OneAtATime]`'s nesting rule; a key taken in a write's handler (`IOneAtATime.WaitAsync`) is proposed beside the
  declared member, and a trimmed key is its value object's.
