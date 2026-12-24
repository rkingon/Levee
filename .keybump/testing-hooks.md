---
bump: minor
---

## Levee.Testing
- **`AddLeveeGrantStoreFaults()`:** the grant store failing on demand for one scope, at a send's decision or its handoff,
  once (`FailNext`) or until the fault is disposed (`Fail`), as a store that doesn't answer does: a tool's unavailable path,
  tested, in a Host every test shares ([What Levee holds, failed or held by a test](docs/testing.md#what-levee-holds-failed-or-held-by-a-test)).
- **`LeveeRefusals`:** Levee's own failures for a test's fake: each code of `LeveeErrors` as the kind Levee answers it as
  (`Of`), the dispatcher's bug answer with its trace (`Internal`), and either thrown where no result carries it (`Failed`).
- **`AddLeveeJobBarrier()`:** the next run of one operation's job in one scope held before it runs, until the test releases
  it (`Hold<TOperation>(scope)`, `ReachedAsync`, `Release`): a state mid-flight read with no timed wait.

## Levee.Cli
- **The scaffold's `PipelineFixture` exposes `GrantStore`, and `Jobs` with jobs,** registered beside its other hooks.

## Docs
- **[A test's hold on Levee's own paths](docs/decisions/a-tests-hold-on-levees-own-paths.md)**, built.
