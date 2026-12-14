---
bump: minor
---

## Upgrading
- **To hold a table by holder, upgrade Levee's schema first:** `migrationBuilder.UpgradeLeveeSchema()` as the owner adds
  `levee_holder()` and `levee_holders_any()`, then Levee's grants again; `EnableScopeHolderIsolation` refuses a schema
  without them. An app that holds no table changes nothing.

## Levee
- **A holder inside a scope:** `WorkScope.Holder`, an opaque key inside the scope (an app's agent, `agent:{id}`), never part
  of its key. From the caller, `IHeldPrincipal.Holder` (an `IScopedPrincipal` too, held to its own scope's key); from the
  input, `IHeldOperation.HolderKey`, for the platform's own work alone (a `SystemPrincipal` or a job it enqueued). A held
  caller outside its own scope's key, at a parent's level, across every scope, or reaching every holder, and an input's
  holder from anyone else, is refused `scope.holder` (`LeveeErrors.HolderElsewhere`)
  ([a holder below the scope](docs/decisions/a-holder-below-the-scope.md)).
- **`[Operation(..., Holders = Holders.Any)]`:** an operation reaching every holder's rows in its scope, declared, holding
  none of its own; `OperationDescriptor.Holders`.
- **A held call's read isn't kept, and its change signals carry no key,** until the holder is carried by a kept read's key.

## Levee.EntityFrameworkCore
- **`migrationBuilder.EnableScopeHolderIsolation(table, column)`** (`LeveeSchema.HolderIsolation`), after the table's
  scope's or partition's isolation, and **`e.HasScopeHolderIsolation(c => c.Holder)`** on a mapping, installed by
  `EnableDeclaredIsolation`: a restrictive policy, so a held row is reached only by its holder, compared exactly, or by an
  operation reaching every holder; a row with none by every operation in the scope; an operation with no holder, the
  platform's included, sees no held row. The unit of work sets `levee.holder` and `levee.holders` beside the scope.
- **The Host's start holds each held table** to exactly that policy over exactly one scope's or partition's isolation, a
  table its mapping declares held to having it, and a held aggregate root with parts to a holder that's never null.
- **Sharing a held table** (`ShareAcrossScopes`), or making it the platform's, a partition's read-only rows or a parent's,
  fails its migration; isolating its scope again keeps the holder.
- **`LeveeOwner.AcrossScopesAsync` reaches every holder's rows,** and a founding refuses a partition whose only rows are held.

## Levee.Analyzers
- **[LEVEE215](docs/rules.md#levee215-a-holder-named-by-the-input-is-the-platforms-own-operations):** an input naming its
  holder (`IHeldOperation`) on an operation a client can call fails the build; it's `Internal = true`, or the holder is
  the caller's.
- **LEVEE004 refuses setting `levee.holder` or `levee.holders` by hand.**

## Levee.Cli
- **`dotnet levee catalog` shows `holders: any`** for an operation reaching every holder (`every holder` in its table),
  and **`dotnet levee diff`** reports a change to it as breaking.

## Docs
- **[A holder inside a scope](docs/postgres.md#a-holder-inside-a-scope).**
