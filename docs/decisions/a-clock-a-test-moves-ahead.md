---
status: built
release: 0.23.0
from: a trial
---

# A clock a test moves ahead

Built: `services.AddLeveeRunningClock()` in Levee.Testing makes the Host's `TimeProvider` a `RunningClock`, composed where
the fixture composes its test services. It runs at the system's pace, so a Worker's drains and queues keep running, and
`Advance(by)` or `AdvanceTo(at)` moves it ahead, firing every timer and delay made through it that the skip passes, in the
order they're due; none fires before its due time, and its time and timestamps move together and never back. A move back is
refused, with what to write instead.

**Why:** a trial's acceptance tests advanced a frozen `FakeTimeProvider` past a process's wait
(`await Task.Delay(wait, time, ct)`), and the Worker's drains and queues, waiting on the same clock, stalled while it was
frozen, so the app's mailbox never settled. What worked was a clock at the system's pace a test moves ahead, on the one
pipeline those tests use; every app with a timed wait in a process would write the same one, and its timers' order, their
due times and its rooting are easy to get wrong.

What it doesn't move is Postgres's `now()`: a `context.Snooze`, whose due time is written from the clock but taken again by
the queue's schedule, a periodic job's next run, and every time a store stamps run on the database's time. A skip moves
every test's clock on its Host, so it isn't in the scaffold's fixture, which every pipeline test shares in parallel; an app
composes it on a pipeline of its own. A step held mid-run stays [an open decision](a-barrier-at-a-process-step.md).
