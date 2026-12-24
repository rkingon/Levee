---
bump: minor
---

## Levee.Testing
- **A clock a test moves ahead, for a pipeline whose Worker also drains and works queues:** `services.AddLeveeRunningClock()`
  makes the Host's `TimeProvider` a `RunningClock` that runs at the system's pace, so drains and queues keep running, and
  that `Advance(by)` or `AdvanceTo(at)` moves ahead, firing every timer and delay it passes in due order, none early. A
  process's `await Task.Delay(wait, time, ct)` ends on a skip. Postgres's `now()` isn't moved: a snooze, the queue's
  schedule and a store's stamps run on the database's time. Compose it on a pipeline of its own: a skip moves every test's
  clock on its Host.

## Docs
- **docs/testing.md** shows the running clock where it told an app to build one.
