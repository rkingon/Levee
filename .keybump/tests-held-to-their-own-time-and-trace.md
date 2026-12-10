---
bump: patch
---

## Repository
- **Tests hold to what Levee promises, not a margin of time, another test's telemetry, or a coincidence in random hex:**
  the client's two "not waited for" tests run on a clock that never moves, where they raced a stopwatch; the outcome
  recorder that blocks, or is slow to build, holds its thread until the test lets it go, so the dispatcher answering
  while it's held is the proof, where a 3-second sleep raced a 2-second stopwatch. `TransportResendTests`,
  `JobRetryTests` and `SealedCredentialTests`' span listeners keep only their own test's trace (or the spans linked to
  it), as `Traced` does. The provider's no-body-in-logs test looks for the card number whole, and `InboundPollTests` for
  its unread value as a word, not digits a call id's hex beside them can hold.
- **A check refuses those shapes where the source shows them:** `TestShapesTests` (Levee.Docs.Tests) fails naming the
  file, line and fix for a `Thread.Sleep` or `Stopwatch` in any test project, and for a span listener or measurement
  callback registered in a member that compares no `TraceId`. `FragmentSignInTests`' slow render is excepted, with why,
  until `LeveeLive` holds a push to the session's end on the session's `TimeProvider`.
- **The integration suite shares one Postgres server per run,** a database of its own per class, set up one at a
  time; a class that changes the server's roles, settings or backends, or waits out the transactions every database of
  it shares (a feed, a drain), keeps a server of its own. Every server a run starts takes one of the machine's few
  slots, so test runs side by side in several worktrees queue for Docker rather than starve it.
- **CI's CLI suite runs in three shards,** split by class on measured time, the last everything the first two don't
  name.
