---
bump: minor
---

## Levee.Events
- **`DrainOptions.WakeOnCommit`:** a drain's run starts as soon as a write that may hold an event it takes commits, rather
  than at its next `Interval`: tens of milliseconds on a quiet queue. Off unless set. The writer's process sends the wake
  after the commit (a rolled-back write sends none), a process working the drain's queue enqueues the drain's job as its
  schedule does (one live at a time, Oxbow's pause, timeout and retries as for any run), and a commit that lands while a
  run reads is delivered by the run after it. The schedule stays the backstop. Counted on `levee.events.runs` (by
  `levee.events.trigger`, `scheduled` or `wake`) and `levee.events.coalesced`. Turn it on once every worker runs this
  release; a process listening for wakes needs a jobs pool of 3 or more, refused at start otherwise
  ([Woken as it commits](docs/events.md#woken-as-it-commits), [the decision](docs/decisions/a-drain-woken-as-its-events-commit.md)).
