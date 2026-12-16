---
bump: major
---

## Upgrading
- **Product events' drains are Levee's events module:** reference `Levee.Events` from the project that declares the app's
  context, and move each drain into `AddLeveeOperations`: `o.Events(e => e.Drain(name, from, create, d => ...))`, where
  `oxbow.AddLeveeEvents(name, from, create, o => ...)` was; `LeveeEventOptions` is `DrainOptions`, its members the same. A
  method that reads the configuration to declare them may take the module's options (`EventsOptions`), as one taking a
  builder does (LEVEE039). Nothing else changes: the drain's job (`levee-events:{name}`), its cursor and its rejections are
  0.16.0's ([deploying](docs/deploying.md#from-016-to-017)).
- **The owner's deploy installs the module before the grants:** `LeveeSchema.Modules(LeveeComposition.Modules)` after the
  migrations, then `LeveeSchema.Grants` and `LeveeSchema.DrainGrants`, as `dotnet levee new`'s Tool runs them. It takes over
  the drains' tables with every row; a drain in the middle of a pass carries on where it was. An app's migrations alone
  (`UpgradeLeveeSchema()`) don't install it: until the owner's step does, a Host composing the module doesn't start, naming
  the fix, and `DrainGrants` refuses a role that reaches those tables and changes nothing, so a drain still working keeps
  its grants and its cursor. An app's own Tool from before 0.17.0 adds the call: nothing reads the Tool for it, and
  `dotnet levee dev` refuses, once the Tool ran, a module not installed at its version ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).
- **A test's database installs it too:** `Modules = LeveeComposition.Modules` on `LeveePostgresOptions` ([deploying](docs/deploying.md#from-016-to-017)).

## Levee.Events
- **The events module:** each drain declared where the app composes (`EventsOptions.Drain`), its committed side an Oxbow
  periodic job scheduled where the process adds Levee's jobs and works a queue, its observed side in every process composing
  it; its tables installed by `LeveeSchema.Modules` ([product events](docs/events.md)).

## Levee.Oxbow
- **`AddLeveeEvents` and `LeveeEventOptions` are gone:** they're the events module's (`Levee.Events`).

## Levee.EntityFrameworkCore
- **A module of Levee's own declares the tables a drain's role reaches**, with what it may do on each, recorded at its install
  (`levee_module_table`): `LeveeSchema.DrainGrants` grants them after its reset and refuses a role that holds more of them
  through any grant, an update of a drain's rejection reached through PUBLIC included.
- **`LeveeSchema.Upgrade` no longer makes the drains' tables:** the events module does.
- **`LeveeSchema.ReplayRejected`** keeps a request where the installation keeps rejections from before the module, and asks
  nothing where it keeps none, so an app's migration calling it replays on an empty database.

## Levee.Cli
- **`dotnet levee dev` makes the drains' role for an app whose Hosts compose the events module**, as MSBuild evaluates their
  references and those of what they reference, where it read `AddLeveeEvents` in the app's sources.

## Levee.Analyzers
- **[LEVEE039](docs/rules.md#levee039-a-setting-is-read-from-its-record-never-by-name)** takes Levee's options, a module's among
  them, as what the app composes with.

## Docs
- **[Product events' drains as a module of Levee's own](docs/decisions/product-events-drains-as-a-module.md).**
