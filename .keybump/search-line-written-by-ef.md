---
bump: patch
---

## Levee.EntityFrameworkCore
- **`dotnet ef migrations add` writes `migrationBuilder.EnableDeclaredSearch(TargetModel);` into the migration's `Up`**,
  last, whenever what a search installs changed since the snapshot (a search added, changed or removed, a searched column
  or the key renamed or retyped, Levee's schema moved), where it wrote an empty migration; a migration where no search
  changed gets none, and `Down` never does. Where the same `Up` makes a searched table or changes its declared isolation,
  a comment above the line says the table's isolation goes there. Levee's package names its design-time services in each
  project compiled against it, so an app configures nothing; a migration with the line by hand already is unchanged
  ([why](docs/decisions/search-line-written-by-ef.md)).
- **A searched table with no isolation is refused by its migration saying its isolation goes above
  `EnableDeclaredSearch(TargetModel)`**, naming `EnableDeclaredIsolation(TargetModel)` or `EnableScopeIsolation(...)`.

## Docs
- [Record search](docs/search.md#you-write): `dotnet ef migrations add` writes the search's line, and what it's for.
