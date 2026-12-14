---
bump: minor
---

## Levee.Cli
- **`dotnet levee dev jobs [--failed] [--stuck]`** lists the checkout's queue newest first, read by the collector from
  dev's database as the jobs role through Oxbow's own client; **`dotnet levee dev jobs <id>`** shows one job's attempts
  (how each ended, what it threw by type, Levee's own code) and the call that enqueued it; **`dotnet levee dev jobs retry
  <id>`** runs one that isn't running again ([jobs](docs/dev.md#jobs)).

## Docs
- **[Developing locally](docs/dev.md#jobs):** the queue under `dotnet levee dev`
  ([the decision](docs/decisions/dev-reads-the-queue-and-retries-a-job.md)).
