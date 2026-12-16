---
status: built
release: 0.17.0
from: the maintainer
---

# A module from a package: Levee's own features composed by one reference, with their schema and their options

Built ([A module of Levee's own](../modules.md#a-module-of-levees-own)): a package of Levee's declares the module it holds
(`[assembly: LeveeModule(...)]`, its name and its schema's version), and an app composes it by one reference to the package
from the Adapter project that declares its context, as an app's own module with tables is composed. Each composition root's
generated `LeveeComposition.Modules` lists what it composes, and `AddLeveeOperations` registers each once, after the app's
options: a module's options are its own extension on `LeveeOptions` (`o => o.<Module>(...)`), delegates included, and
options for a module the app doesn't compose refuse the start. A root composing a module with tables its context's project
doesn't reference fails the build (LEVEE210); a module made, or its composition called, by hand is the generator's
(LEVEE020).

A module's part of the database is installed by the owner after the app's migrations and before the roles' grants, every
deploy, by `LeveeSchema.Modules(LeveeComposition.Modules)`: in the Tool (`dotnet levee new`'s runs it), and in
`Levee.Testing` (`LeveePostgresOptions.Modules`). Its tables take Levee's own isolation or are reached through its functions
alone; each function is declared with the role that executes it, the runtime role or a drain's, recorded beside the module's
version in Levee's schema (`levee_module`, `levee_module_function`), and granted again by `LeveeSchema.Grants` and
`LeveeSchema.DrainGrants` after each resets its role. The install is one batch under one lock, refused before it changes
anything where the installed schema is newer than the package or Levee's own records no modules; a module the app doesn't
compose installs nothing. The Host's start refuses a composed module that isn't installed, is older than its package, or
whose functions the app's role isn't granted, and asks each module's own checks, with the isolation check (every first
operation of a Host never started too) or at start alone.

Levee's packages derive `LeveeModule` and reach what Levee keeps internal through `InternalsVisibleTo`: they ship in
lockstep, so the contract between them holds within a release, not across releases. A feature that moves out of core into
a module keeps its tables' names, and its install takes over what core's upgrade made, rows and all; an app's migration
that calls the feature's owner SQL keeps working, as that SQL stays in `Levee.EntityFrameworkCore` until a release names
its removal.

A module with a Host side (endpoints, middleware, authentication schemes) takes a second reference, in the Host: the 0.14
Host part's contract. Only a Host references it, or the Tool for the module's owner verbs alone; LEVEE196 holds that the
Host calls its activation and its mapping, each where it declares one, LEVEE198 that its module is composed, and each
process decides what it serves, so a worker sharing the Composition never runs a sign-in server it doesn't serve.

Not taken:
- **A migration per module** (`migrationBuilder.Add<Module>Schema()`): the app would write one for each module and again for
  each upgrade of it, where the Tool's one line installs every module the app composes, today's and later ones.
- **A module's schema in core's `LeveeSchema.Upgrade`:** every app would get every feature's tables, composed or not.
- **Grants a module makes itself after Levee's:** the next `LeveeSchema.Grants`, `dotnet levee db grants` included, would
  take them back, and a drain's role can't be named by the module.
- **Module types moved out of `Levee` for an app's own code** (a port its Application uses): an Application references
  Levee's core alone (LEVEE008), so the app would write a second reference per module, in its Application.
- **A contract for a third party's package:** Levee's own ship in lockstep; one stable across releases waits for a third
  party's module to show what it is ([A module of the app's own](a-module-of-the-apps-own.md)).

**Why:** a feature an app opts into came with Levee's core whether the app used it or not: its services registered by
`AddLeveePostgres`, its tables installed by `LeveeSchema.Upgrade`, its options on `LeveeOptions`. A module's boundary puts
each where it composes, so what moves out of core in 0.17 moves as a whole, and every extraction uses the same seams, mapped feature by feature in `docs/module-capabilities.md`.
