---
bump: patch
---

## Levee.Identity.Host
- **A credential staff asked for is taken under their grant held:** the staff grant is held in the credential's own
  transaction to its commit (`levee_staff_hold`), as an approval's spend holds it: a revocation of the grant commits
  before the credential is read, which then takes nothing, or after its write, never between.

## Levee.Identity
- **`levee_staff_hold(uuid, text)`:** what an approval's spend and a credential's redemption hold the staff grant by, in the
  identity module's schema 2 (unreleased, amended: a database a 0.18 preview Tool installed runs the Tool again).

