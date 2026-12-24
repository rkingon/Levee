---
status: open
release: 0.22.0
from: a trial
---

# A barrier at a process's step

Open: `AddLeveeJobBarrier()` holds a job's run before its unit of work opens, so a test reads the state between the write
that queued it and the run with no timed wait. A process's step has no job of its own to hold: a test of a state between
two steps (a reply drafted, a wait before it's sent) has no hold there. Asked for: a barrier a test sets on a process's
step, by its name, holding the run before or after it.

**Why:** not yet. A step is a name a process records its result under, not a run the dispatcher authorizes, so a hold
there is a seam in every step the runtime records, its rerun and its long step included, and the only consumer asking
held a timed wait, which a fake clock already removes: a process resolved from the Host's services may hold a
`TimeProvider` (LEVEE003 lets a process, and no handler, hold one), so a delay it waits through it,
`await Task.Delay(wait, time, ct)`, is the test's `FakeTimeProvider`'s to advance. A snooze isn't: `context.Snooze`'s due
time is computed by Oxbow from its own `TimeProvider` as it's scheduled, but the run is taken again by Postgres's
`now()`, which no fake moves. Decided once a test needs to hold a step that neither a fake clock nor a job barrier reaches.

A trial since found the fake clock's limit: a frozen `FakeTimeProvider` on a Worker that also drains events or works
queues stalls those. Levee.Testing ships the clock that trial used ([a clock a test moves
ahead](a-clock-a-test-moves-ahead.md)): `AddLeveeRunningClock()` runs at the system's pace and a test moves it past a
step's timed wait, the drains and queues running meanwhile. That covers the timed wait; a hold at a step a test reads
mid-run, with no wait to skip, is still this decision's.
