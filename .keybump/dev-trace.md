---
bump: minor
---

## Levee
- **A Host under `dotnet levee dev` records each call it makes** for the checkout's collector: who called, each step
  (scope, authorize, admission, handler, audit, enqueue, commit, rollback), its SQL with every literal stripped, what it
  enqueued and how it ended, a refusal's code and who refused it, and a bug that was one of Levee's checks with its
  `Fix:` ([trace](docs/dev.md#trace)). Never its input, a failure's own message or a literal; nothing in a Host without
  the collector.

## Levee.Oxbow
- **Each attempt of a job, a process or an inbound delivery is a call of its own** in the dev trace, a retry a new one;
  a job's row names the call that enqueued it (`levee:call` in its metadata, only under `dotnet levee dev`), and each
  attempt is linked to it.

## Levee.Cli
- **`dotnet levee dev trace [--last N] [--operation NAME] [--refused] [--json] [CALL]`:** a line a call, newest first,
  a refusal's rule and fix beneath it; one call whole by its id, with the attempts of the jobs it enqueued. The
  collector's `/traces` takes `operation=`, `status=` and `linked=`.

## Docs
- **[Developing locally](docs/dev.md#trace):** the trace, and what it never holds
  ([the decision](docs/decisions/a-trace-of-each-call-in-development.md)).
