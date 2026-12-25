---
status: built
release: 0.23.0
from: a trial
---

# Observed events captured in a test

Built: `services.AddLeveeObservedEvents()` in Levee.Testing returns an `ObservedEventCapture` holding every observed product
event the Host built (`usage`, `provider.attempt`, an operation's, a stream's), as Levee built it, whatever the app's drains
take, and a drain receives the same events as without it. `OfKind(kind)` reads them so far; `WaitForAsync(kind, match, ct)`
answers the first that matches, captured already or once it is. The scaffold's fixture composes it as `Observed`, beside
`GrantStore` and `Jobs` ([testing](../testing.md#what-levee-holds-failed-or-held-by-a-test)).

**Why:** a trial's tests of `usage` attribution could check it only by widening the app's own drain to observed events and
reading what it delivered: a production setting changed for a test, and a drain's batching waited on. What the dispatcher
built is what a test asserts; every app testing its metering or its vendors' attempts would write the same tap.

**Instead of:** a capture per test, which the pipeline's one Host can't scope (a test matches its own tenant, as the other
hooks are held to one); and a bounded buffer, since a test suite's events are few and one dropped would be a flaky assert.
