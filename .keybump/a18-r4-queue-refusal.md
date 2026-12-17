---
bump: patch
---

## Levee
- **A client staff connected that enqueues is refused whatever its handler makes of it:** a job enqueued or a process
  started as a staff delegate was refused (`staff.connection_queued`) to the handler, which could ignore the refusal and
  commit its write. The refusal now holds for the call that asked, and for every handler's call that sent it: the call
  answers `staff.connection_queued` and its write rolls back, whatever the handler returns.
