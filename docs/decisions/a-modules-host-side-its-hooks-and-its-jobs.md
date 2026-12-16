---
status: built
release: 0.17.0
from: the maintainer
---

# A module of Levee's own beyond its schema: its Host side, its place in the pipeline, its jobs and its development

Built ([A module of Levee's own](../modules.md#a-module-of-levees-own)), on [a module from a package](a-module-from-a-package.md):

- **Every process that composes it** gets what its registration adds, as any package's: services, an `IAdmission` asked
  beside the app's before each handler, an `IOperationOutcome` told how each operation ended, hosted services.
- **Its work on the queue** is registered at Oxbow's builder with Levee's own, wherever the app adds Levee's jobs and
  whichever of that and the composition comes first: its workers, its queued jobs, and periodic ones it schedules only
  where the process works a queue. Oxbow works them as the jobs login; a worker's database work is the app's role's, in a
  unit of Levee's own. The app's role enqueues only Levee's kinds: a module's job queued with a write is an app operation
  through `IPlatformJobs`, or its own kind inserted by an owner function a runtime grant guards, as inbound's are.
- **Its Host side** (endpoints, an authentication scheme, middleware, a store of its own) is a package of its own
  (`[assembly: LeveeModuleHost("<module>")]`), referenced by a Host, or a Tool for the module's owner verbs, and nothing else
  (LEVEE002), activated by its `Add…` and mapped by its `Map…`, each where it declares one, with the caller the Host
  makes every request's (LEVEE196), its module composed where the Host composes
  (LEVEE198). It is the second reference a module with a Host side takes: the 0.14 Host part's contract, under which each
  process decides what it serves.
- **`dotnet levee dev`** reads the modules each Host composes from what its build publishes, runs none of the app's code,
  and refuses an app with no Tool to install those with tables before a Tool or Host starts, and one whose Tool ran and left one
  uninstalled or older than its package after, naming each module and its version, on a database it makes and on one it
  keeps.

Not taken:
- **A module's endpoints mapped by `MapLeveeOperations`:** a Host serving sign-in without `/ops` would miss them, one
  serving `/ops` would get routes it doesn't serve, and nothing would say which process serves what.
- **A module's Host side activated by the composition:** every process sharing the Composition, a worker among them,
  would run what only a Host serves, and require its credentials.
- **New hooks in the dispatcher** (a join decided by a module, a count before a handler, each step observed): each waits
  for the feature it serves to be extracted, designed against that feature; joins and quotas stay guarantees of the
  pipeline (G5 in `docs/module-capabilities.md`).
- **`dotnet levee dev` installing a module itself:** it would run the app's code, or a second definition of what the
  Tool installs in production.

**Why:** the seams a feature of Levee's needs beyond its schema follow from how Levee already composes: a registration
adds services and hooks, Oxbow's builder takes workers, a Host part is mapped by the Host that serves it, and `dev`
verifies what the owner's Tool did. A module uses each without a call of its own in the app's composition.
