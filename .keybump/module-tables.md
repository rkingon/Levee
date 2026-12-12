---
bump: minor
---

## Upgrading
- **The app's context is registered scoped, refused at start otherwise:** `AddLeveePostgres<T>()` registers `DbContext` as
  the scope's own `T`, which a transient `T` would make a second instance the unit of work never commits. Register it with
  `AddDbContext<T>(...)` and no `contextLifetime` argument.

## Levee.EntityFrameworkCore
- **A module's tables in the app's one context:** a module of the app's own declares its model in its Adapters,
  `[ModuleModel] internal static void Map(ModelBuilder modelBuilder)`, and each table's isolation on its mapping,
  `e.HasScopeIsolation(c => c.Tenant)`. The project that declares the app's context references the module's Adapters and
  calls the generated `modelBuilder.MapModules()` in its `OnModelCreating`, so the Host's model, the Tool's, `dotnet ef`'s
  and `HoldAggregates<T>()`'s are one. The module's repositories take `DbContext`, which `AddLeveePostgres<T>()` now
  registers as the operation's own `T`. A migration `dotnet ef` writes has the module's tables;
  `migrationBuilder.EnableDeclaredIsolation(TargetModel)` installs each declared table's isolation from that migration's
  own model, and `HoldAggregates<T>()` its holds. A Guid scope is compared as its own text, so only the key
  `Guid.ToString()` spells reads or writes its rows, never another spelling of it (upper case, braces). The Host's start
  holds a declaring table to exactly that policy, and refuses one that casts the scope to a uuid. An OAuth grant kept on a
  Guid-declared table is proven by the schema's own check once `migrationBuilder.UpgradeLeveeSchema()` has run. See
  [Postgres](docs/postgres.md#a-modules-tables).

## Levee.Analyzers
- **LEVEE185:** a `[ModuleModel]` is an internal static method of an Adapter project taking the one `ModelBuilder`.
- **LEVEE186:** a module's model is mapped by the app's context: each context of the project that references the
  module calls `MapModules()` on its `OnModelCreating`'s `ModelBuilder`, the context `AddLeveePostgres<T>()` makes the
  unit of work maps every module its project sees, and a composition root refuses a module no context it composes maps.
- **LEVEE002** admits an Adapter's reference to a module's Adapters (one that declares a model), and refuses the app's
  code naming anything of them.

## Docs
- **[Postgres](docs/postgres.md#a-modules-tables):** a module's tables, from its mapping to the migration; the docs'
  example app composes a module of its own (Onboarding) and scaffolds its migration with `dotnet ef`.
