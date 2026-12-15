---
bump: minor
---

## Levee
- **The Host side of a module of Levee's own:** a package declaring `[assembly: LeveeModuleHost("<module>")]`, which a
  Host references beside the module, activates with its `Add…` and maps with its `Map…`, each where it declares one; a worker sharing the
  Composition serves none of it ([a module's Host side, its hooks and its jobs](docs/decisions/a-modules-host-side-its-hooks-and-its-jobs.md)).
- **A module's registration takes part in every process that composes it:** its `IAdmission`s, `IOperationOutcome`s and
  hosted services, as any package's.

## Levee.Oxbow
- **A module's work on the queue is registered at Oxbow's builder with Levee's own**, wherever `AddLeveeJobs` runs and
  whichever of it and the composition comes first: its workers, its queued jobs, and periodic ones scheduled only where
  the process works a queue.

## Levee.Cli
- **`dotnet levee dev` reads the modules each Host composes from its build:** an app composing one with tables and no
  Tool to install it is refused before a Tool or Host starts, and one whose Tool ran and left a module uninstalled or older than
  its package after, naming each module and its version.

## Levee.Analyzers
- **LEVEE002** refuses the Host side of a module of Levee's own referenced by anything but a Host or its Tool.
- **LEVEE196** holds a Host referencing a module's Host side to calling its mapping and its activation, each where it
  declares one; **LEVEE198** to composing its module.
