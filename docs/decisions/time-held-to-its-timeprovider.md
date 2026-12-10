---
status: open
release: next
from: a trial
---

# Three of Levee's waits on the wall clock, not their TimeProvider

Open, slotted into [0.12.0](../roadmap.md#0120): `LeveeLive` holds a push to the session's end on the session's
`TimeProvider`, the once recorder (`AddLeveeOnceRecorder`) takes the Host's, and a stream's idle timeout is one a test can
move; then the tests on them move a fake clock, and `TestShapes` drops its exception.

**Why:** [wave 0](the-tests-held-to-what-the-code-promises.md) found each a test can only race: `LeveeLive` reads the
session's time from its `TimeProvider` and compares it with `DateTimeOffset.UtcNow`, two clocks for one deadline; the
recorder hard-codes `TimeProvider.System`; and a stream records liveness as its reader consumes bytes, with nothing a test
waits on.
