---
bump: minor
---

## Upgrading
- **Levee's schema is upgraded, as the owner, before a Host of this release composes a module of Levee's own:** it adds
  `levee_module` and `levee_module_function`, owner-only, and `levee_module_version(text)`, executed by the runtime role
  (granted by Levee's grants). An app that composes no module needs nothing more ([deploying](docs/deploying.md#from-016-to-017)).
- **The owner's Tool installs the modules the app composes, every deploy, after the migrations and before the grants:**
  `LeveeSchema.Modules(LeveeComposition.Modules)`, empty where the app composes none; `dotnet levee new`'s Tool runs it, and
  an app's own Tool adds the call before it composes its first module, as `docs/Examples` does in its grants' transaction
  ([a module of Levee's own](docs/modules.md#a-module-of-levees-own); [from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).

## Levee
- **A module of Levee's own, composed by one reference to its package:** the package declares it,
  `[assembly: LeveeModule(...)]`; each composition root's generated `LeveeComposition.Modules` lists those it composes, and
  `AddLeveeOperations` registers each once, after the app's options (`AddLeveeComposition`, the generator's). A module's
  options are its own extension on `LeveeOptions`, delegates included; options for a module the app doesn't compose, a
  second composition on one Host's services, a module two packages declare, or one whose requirement isn't composed
  refuse the start ([a module from a package](docs/decisions/a-module-from-a-package.md)).

## Levee.EntityFrameworkCore
- **`LeveeSchema.Modules(modules, schema)`:** the composed modules' part of the database, after Levee's own, in the order
  they follow one another, one batch under one lock; refused before it changes anything where an installed module is
  newer than its package, or Levee's schema records no modules. `LeveeSchema.Grants` and `LeveeSchema.DrainGrants` grant
  each role the functions its modules declare, after its reset.
- **A Host composing a module of Levee's own starts only where the database holds it:** installed, at its package's
  version or later, its functions granted to the app's role, and what the module checks of its own part.

## Levee.Testing
- **`LeveePostgresOptions.Modules`:** the modules the app composes, installed after `Sql` and before the grants, as the
  owner's deploy step installs them.

## Levee.Cli
- **`dotnet levee new`'s Tool installs the modules of Levee's own the app composes**, after its migrations, and its
  pipeline fixture passes `LeveeComposition.Modules` to `LeveePostgres`.

## Levee.Analyzers
- **[LEVEE210](docs/rules.md#levee210-a-module-of-levees-own-is-referenced-where-the-apps-context-is):** a composition
  root composing a module of Levee's own with tables that the project declaring the app's context doesn't reference
  fails the build: the Tool, which composes through that project, wouldn't install it.
- **LEVEE020 holds a module of Levee's own to the generator:** making one, calling `AddLeveeComposition`, or writing
  `[assembly: LeveeModule]`, `LeveeComposedModule` or `LeveeComposesModule` in the app's code is refused.

## Docs
- **[A module of Levee's own](docs/modules.md#a-module-of-levees-own)**, its decision, and `docs/module-capabilities.md`:
  each feature 0.17 may move into a module, mapped to the module system's capabilities, and the gaps each wave closes.
