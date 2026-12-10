---
bump: patch
---

## Levee.Web
- **A live page's stream keeps its time on the app's `TimeProvider`:** its push deadline, coalescing, keep-alive and
  recheck, where its deadline was read from the session's clock and compared with the wall clock's.

## Levee.Testing
- **`AddLeveeOnceRecorder()`'s recorder runs on the composition's `TimeProvider`,** not the wall clock, so a test that
  registers a `FakeTimeProvider` moves its markers' leases and waits with the calls'. It still returns the instance it
  registers.

## Docs
- **[Providers](docs/providers.md#timeouts-and-retries):** a stream's idle timeout is moved in a test by the composition's
  `FakeTimeProvider`, once the events before the silence are read.

## Repository
- **The tests of a live push's deadline, the once recorder and a stream's idle timeout move a clock rather than race
  one,** and `TestShapes` no longer excepts `FragmentSignInTests`.
