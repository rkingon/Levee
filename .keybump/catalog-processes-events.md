---
bump: minor
---

## Upgrading
- **A null inside a list, a map's value or a generic record's member is refused where the contract says it isn't
  nullable:** `List<string>` takes no `[null]` now, as `List<string?>` does; a caller sending one is answered
  `invalid_input` naming where (`$.lines[2]`), and a handler answering one fails `internal`. `dotnet levee diff` names
  each such place (`input.lines[] no longer takes null`); declare it nullable where a null is meant, then write the
  catalog again ([decision](docs/decisions/nullability-inside-result-collections.md)).

## Levee.Oxbow
- **A process that gives up, recorded:** `IDiscardedAs<TDiscard>` on a process's input sends its discard once as the process
  ends unfinished (its attempts spent, its caller no longer restored), its success recorded as its run returns, and its
  billed sends named by its job so the end says whether one may have reached its vendor ([Jobs](docs/jobs.md#a-job-that-ends-unfinished)).
- **A request host's observations drained:** a Host that works no queue (`AddLeveeOxbow(jobs: null)`) registers its
  drains, schedules none of their jobs, and sends the reads, refusals and streams it observes on each drain's own role
  ([Drains](docs/events.md#drains)).

## Levee
- **Nullability at every depth:** the contract wire, its schemas and the catalog hold a list's items, a map's values and
  a generic record's members to the contract's annotations, as they held a member and a result
  ([Clients](docs/clients.md#whats-in-it)).
- **A retried write's self-committing child is sent once:** a keyed write that rolled back and is retried is answered
  what each write its handler sent committed on its own, matched by its place among the parent's sends of that operation
  ([A record that outlives its operation's rollback](docs/operations.md#a-record-that-outlives-its-operations-rollback)).
- **A member's unit:** `[property: Unit("USD")]` on a contract record's numeric member, published with the catalog
  (`"unit": "USD"`) so a warehouse reads the value by it ([In the catalog](docs/events.md#in-the-catalog)).

## Levee.Cli
- **What a process keeps is in the catalog:** `catalog.json` gains `processes`, each process's input and its steps'
  results by name, and `dotnet levee diff` and `check` hold them as a queued job's input and a kept answer, a retirement
  dropped there included ([What's in it](docs/clients.md#whats-in-it)). Writing the catalog again records them.
- **`dotnet levee diff` holds a member's unit:** one changed or no longer said is breaking, one added isn't.

## Levee.Analyzers
- **LEVEE104 and LEVEE119 refuse a `[Unit]` that names nothing, or one on what isn't a number.**
- **LEVEE123 holds a process's input's discard** as it holds a job's operation's, in any scope kind.
