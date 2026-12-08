---
bump: minor
---

## Levee
- **`[Port(RunsLong = true)]` and `ProcessContext.LongStepAsync<TPort, T>(name, run, ct)`:** a process's
  step that runs for minutes outside the platform (a CLI, a build, a model's loop), outside any transaction, its adapter
  resolved for the step alone and disposed as it ends, the run kept alive as it goes and cancelled with it, rescued from a
  dead node, its result recorded and replayed as a step's is. What it changes in the platform is still an operation it
  sends. It refuses, before it acts, a start inside an operation's call, a port not marked to run long (a set, a
  repository) and a result declaring a `[Secret]`, sealed process or not
  ([decision](docs/decisions/a-step-that-runs-for-minutes.md)).

## Levee.Oxbow
- **A process's long step heartbeats as often as Oxbow writes one** (a tenth of `RescueStuckJobsAfter`, at most every 30
  seconds), and is handed the run's token whatever the process passes.

## Levee.Analyzers
- **LEVEE142:** a port that runs long is called only from a long step, with the token it was handed, which a helper it's
  handed to is handed beside it: held nowhere (a
  member, a local, a lambda's or local function's capture, a factory's answer, a locator, an adapter made by hand), never
  made a delegate.
- **LEVEE143:** a long step calls a port marked to run long through an adapter of its own (no set, repository, singleton,
  shared adapter or hand registration), directly, from a process no other project derives from; the catalog publishes its
  result for `levee diff`.
- **LEVEE144:** a long step's result carries no secret.

## Docs
- [Jobs](docs/jobs.md#a-step-that-runs-for-minutes) shows a step that runs for minutes: the port, the process, the CLI's
  adapter, and what it does when rescued or cancelled.
