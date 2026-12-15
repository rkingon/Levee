---
bump: patch
---

## Upgrading
- **Run Levee's grants again** (`dotnet levee db grants`): a job's cancel compares a job queued before 0.17 by its holder too.
- **`IHeldPrincipal` is an `IScopedPrincipal`:** a principal declaring `IHeldPrincipal` alone implements `ScopeKey` now (its
  scope from its credentials); one declaring both, as every held caller does, is unchanged.

## Levee
- **A job queued before 0.17 runs holding none, whatever its operation declares now:** one whose operation has since come to
  reach every holder (`Holders.Any`), or whose input now names a holder, is refused `scope.violation` instead of running
  across holders. A row from before targets were kept is held to the partition its end names.

## Levee.Oxbow
- **A job queued before 0.17 is cancelled by a caller holding none, or one reaching every holder:** an agent's key is
  answered `None` for it, as for any job held by none.
