---
status: built
release: 0.12.0
from: a trial
---

# Three of Levee's waits held to their TimeProvider

Built: each keeps its time on the composition's `TimeProvider`, and the tests on it move a `FakeTimeProvider`:

- **`LeveeLive`** reads its push deadline from the session as an instant on the session's clock and keeps its coalescing,
  keep-alive and recheck on the same, where it added what the session said was left to the wall clock's now.
  `FragmentSignInTests`' slow render advances the clock rather than sleeping, and `TestShapes` no longer excepts it.
- **The once recorder** (`AddLeveeOnceRecorder()`) takes the clock of the container that resolves it, and still returns
  the instance it registers. Its test advances the clock past the attempt's timeout as the wire holds the send, and to a
  tick either side of the hand-off's whole timeout, where it waited out a second.
- **A stream's idle timeout** was already on the call's clock; its tests now move it. A test that keeps a stream alive
  waits for each keep-alive to reach the reader (when bytes last did, internal to Levee) before it moves the clock on.

**Why:** [wave 0](the-tests-held-to-what-the-code-promises.md) found each a test can only race: `LeveeLive` compared the
session's time with `DateTimeOffset.UtcNow`, two clocks for one deadline; the recorder hard-coded `TimeProvider.System`;
and a stream records liveness as its reader consumes bytes, with nothing a test waited on.
