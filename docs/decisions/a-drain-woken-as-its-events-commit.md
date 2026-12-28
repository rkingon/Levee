---
status: built
release: 0.27.0
from: a consumer
---

# A drain's run started as its events commit, rather than at its next interval

Built, opt-in: `d.WakeOnCommit = true` starts the drain's run as soon as a write that may hold an event it takes commits
([Woken as it commits](../events.md#woken-as-it-commits)). The writer's process sends a wake after the commit, a process
working the drain's queue enqueues the drain's job as its schedule does, and the schedule stays as the backstop. Off,
nothing changes: no write is told of its commit, nothing listens, and the scheduled job is as it was.

**Why:** a consumer saw work downstream of a drain start anywhere from at once to a whole `Interval` after the write, and
read it as inconsistent. Shortening the interval runs every drain more often whether anything committed or not.

**Not a job in the event's transaction:** the drain's job is unique while one is live, and the unique skip is decided as
the insert runs, before the write commits. A write that met a live job skipped its insert, so if that job's run had
already read past where the write would land, nothing followed it: the wake was lost. And every write of a woken drain's
events would take the same unique key's lock until it committed, serialising writers on one row. After the commit, the
wake costs the write nothing and is decided against a job that's running or not, never one still to be decided.

**What `Where` costs:** the writer decides which drains to wake in memory as it commits, from what it knows then: the
operation, what it tracked, its subject's kind. A `Where` predicate reads the event as the audit builds it (its id, its
time, its aggregates' versions), which the database writes, so it isn't asked there. A drain with one is woken by whatever
its other selectors take, and its `Where` decides what's delivered, as before: a run with nothing to deliver, a job row
each time. Narrow it by `On<T>()`, `Outcomes` or `WithoutSubjects` too where it can be.
