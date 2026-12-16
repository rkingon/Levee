---
bump: patch
---

## Levee.Identity
- **A guest's move and a first sign-in's provisioning run holding none:** an operation for either that would hold a holder
  (`IHeldOperation`) or reach every holder (`Holders.Any`) is refused (`scope.violation`) before its handler, since the
  claim that records it is read back holding none. Before, one that committed under a holder could read as never sent
  after a restart.
