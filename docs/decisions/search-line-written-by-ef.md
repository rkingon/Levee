---
status: built
release: 0.32.1
from: a consumer
---

# A search's migration that `dotnet ef migrations add` writes empty

`dotnet ef migrations add` writes `migrationBuilder.EnableDeclaredSearch(TargetModel);` itself, last in the migration's
`Up`, whenever what a search installs differs between the snapshot and the model: a search added or removed (its table
dropped too), a field, its kind or the typos changed, a searched column or the key renamed or retyped (a field's length,
which a search doesn't store, isn't), Levee's schema moved, or the scope or holder column a searched table's mapping
declares changed. A migration where no search changed gets no line, and an app upgraded from 0.32.0 with nothing changed
gets an empty migration, as before; one with the line by hand already is unchanged, and the line run twice installs once.
Levee.EntityFrameworkCore's package names its design-time services in each project compiled against it, as pgvector's
does (`[DesignTimeServicesReference]`, written by its build): EF reads that only from the startup project's and the
migrations project's own assemblies, never a package's, so an app configures nothing, in the scaffold's layout (Adapters
both) or with the Host as the startup project.

Where the same `Up` makes a searched table, or changes the isolation its mapping declares, a comment above the line says the
table's isolation goes there (`EnableDeclaredIsolation(TargetModel)`, or `EnableScopeIsolation("<table>", "<YourScopeColumn>")`
where it's written by hand), since a search installs only on a table one scope's alone; a table with no isolation is
refused by its migration saying the same. `Down` gets no line: `TargetModel` is the model `Up` installs, so the line there
would install what `Down` undoes, and the model before is the previous migration's, which this one can't name soundly (it
may have no Designer, be renamed or squashed). A `Down` that drops a searched table runs as before, its search's tables
dropped by the next installation of any search; one that drops a searched column runs, and the table's writes fail, naming
the column, until the search is installed again: the Host's start names it, and the line by hand in a new migration's
`Up` repairs it, as for any change the model can't show (an isolation or a column changed by hand).

**Why:** an empty migration reads as nothing to do and is easily deleted; the line belongs exactly where EF already knows the
model changed, and only Levee knows a search did. The scaffolder's own differ and C# writer are wrapped, not replaced, so an
app's `HasPendingModelChanges`, `Migrate`, `migrations script` and `migrations bundle` are as EF has them, and an app's own
design-time services (its differ, its operation writer, pgvector's, NodaTime's) still run, in any order. Nothing in
Levee.EntityFrameworkCore names a type of EF's design package outside a method body, so a Host without that package
reflects over it as before.

Where it stops:
- **Last in `Up`**, after the tables, columns and keys it reads, and after a new table's seed rows, which go in before its
  isolation. A write in the same `Up` to a table whose search reads a column dropped or renamed above it (a seed's update,
  Npgsql's `UPDATE` inside a column made required with a default) fails the migration, naming the column; move the line
  above that write, or split the migration. Where the migration ran a statement outside its transaction first (a
  concurrent index), what came before it stays applied.
- **An app replacing EF's scaffolding records themselves** (`MigrationsScaffolderDependencies`,
  `CSharpMigrationsGeneratorDependencies`), or its C# migration generator with one not built on them, bypasses the line or
  fails scaffolding with EF's "unknown operation"; a generator for another language fails the same way. An annotation
  generator of the app's that drops Levee's annotation leaves the call fully qualified, so the file still compiles.
- **`HasPendingModelChanges()`**, `dotnet ef migrations has-pending-model-changes` and `Migrate()`'s pending-changes
  warning read EF's own differ, so a changed search doesn't count there.
