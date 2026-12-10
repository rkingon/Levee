---
bump: patch
---

## Repository
- **`LiveTests`' rechecks run on the stream's own clock:** a `FakeTimeProvider` moved a recheck at a time, where a
  50 ms `LiveRecheck` raced the test thread, so a recheck no longer depends on how fast a loaded machine runs it, and a
  stream that waited on the wall clock would fail them.
