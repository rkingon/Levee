---
bump: minor
---

## Levee.Web
- **A fragment answers as soon as it hot-reloads:** a web maps its `[Fragment]` components again on each hot reload, the
  way its start does, so one `dotnet watch` adds, or a route or parameter it changes, answers without a restart. A change
  the start would refuse is logged with its `Fix:` and maps nothing; the last mapping that held stays in service. See
  [the decision](docs/decisions/a-new-fragment-mapped-as-it-hot-reloads.md).
- **A fragment route ASP.NET's routing refuses is refused as the web starts:** one it can't parse, or a constraint it
  doesn't know or can't make (`{id:nosuch}`, `{id:min(1,2)}`), or a regex pattern that doesn't parse
  (`{id:regex(^[a-z$)}`), fails `MapLeveeWeb` naming the fragment, where it was
  mapped and failed every request; on a hot reload it's logged and the last mapping serves on.

## Docs
- **[A module's tables](docs/postgres.md#a-modules-tables):** the module's mapping keys its rows by the id the module
  assigns (`ValueGeneratedNever()`), which a row keeping a sealed credential needs to migrate.
- **[Its client secret](docs/sign-in.md#its-client-secret):** the provider's mapping keys it the same way.
- **[From the scaffold](docs/sign-in.md#from-the-scaffold), [A module](docs/modules.md#its-parts):** what the app keeps for
  sign-in, or a module's tables, needs the migration setup the scaffold doesn't make: `dotnet ef`, the design-time
  factory and a first migration with `AddLeveeSchema()`.
- **[The dev loop](docs/web.md#the-dev-loop):** an app that exits after it was up waits on its watch for the next save.
