---
status: built
release: 0.12.0
from: the maintainer
---

# Levee's tests held to what the code promises

Built: each shape a flaky test took is fixed where it's written, and a check refuses what source shows:

- **Real time in place of a controlled clock:** the client's waits run on a clock that never moves, and the outcome
  recorder's slow paths hold their thread until the test lets go, where a sleep raced a stopwatch. `TestShapesTests`
  (Levee.Docs.Tests) refuses a `Thread.Sleep` or `Stopwatch` in any test project. Left, with why: time Postgres keeps
  (a lease, a term, a once-window's `clock_timestamp()`), which no fake clock moves; a delay that can only make a test
  weaker, never fail it; and three that needed the code to take a `TimeProvider` first (`LeveeLive`'s push deadline, the
  once recorder, a stream's idle timeout), which [it now does](time-held-to-its-timeprovider.md).
- **Observation across the process:** three listeners that heard every test's spans keep their own test's trace, as
  `Traced` does; the check refuses a span listener or measurement callback in a member that compares no `TraceId`.
- **A substring matched in random data:** two values looked for beside a call id's hex are matched whole.
- **An order the code doesn't promise:** none found; no check, since none can tell from source.

The integration suite shares one Postgres server per run, a database of its own per class; a class that changes the
server's roles, settings or backends, or reads past the transactions every database shares (a feed, a drain), keeps its
own. A run's servers take slots of the machine's (a file lock each), so runs in several worktrees queue for Docker rather
than starve it. CI's CLI suite, 13 minutes of scaffolds built on a runner's few cores, runs in three shards split by
measured time. No wall-clock gate in CI: a loaded runner would fail it. On CI, over this change's two runs, integration's step took 264 to 398
seconds per Postgres version against 415 before, as noisy as the runners are, and the CLI suite's slowest shard 320 to 414
seconds against 782 for the suite whole.

**Why:** all but one of the flakes 0.11.0 found were bugs in the test, not in Levee, and each cost a re-run and a
diagnosis; a suite that fails for its own reasons teaches whoever runs it to re-run rather than read.
