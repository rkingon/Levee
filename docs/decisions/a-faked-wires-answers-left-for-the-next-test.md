---
status: built
release: 0.12.0
from: a trial
---

# A faked wire's answers left queued for the next test

Built: `VendorWire.Reset()` (`Levee.Testing`) drops every answer still queued, an `EveryTime()` included, and what the wire
was sent. A test of a Host its collection shares calls it first, in its class's constructor
([Testing](../testing.md#jobs-and-processes)).

**Why:** a wire answers each send in turn, and a fixture's wire belongs to every test of its collection. A test that failed
before its send left its answer queued, and the next test's send took it, so one failure became a run of them. Clearing the
queue as each test starts ends that with one call, and leaves the wire answering in the order the test queued.

Not taken:
- **An answer aimed at one action (`wire.For("<action>").Answers(...)`):** a background job of an earlier test sending the
  same action still takes it, so it moves the leak to a narrower case instead of ending it. It would also double the wire's
  API to queue, repeat and read per action. A test that waits for what its jobs send leaves none of them running into the
  next test, and `Reset()` drops what a failed test left.
