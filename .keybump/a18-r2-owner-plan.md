---
bump: patch
---

## Levee
- **A plan of no drain never takes the place of the app's:** `AddLevee` registers its empty `LeveeOwnerPlan` only where no
  composition registered one, and a composition's replaces it, so a registration that calls `AddLevee` after the generated
  `AddLeveeOperations` no longer reads as declaring no drain, which a Tool's `LeveeSchema.Drains` would have taken back.

## Levee.Cli
- **`dotnet levee dev` reads what the Tool granted as drains from the database its run left:** never from the Tool's
  source, where an alias, a helper or a comment misread it. Dev grants and takes back no drain; a role the Tool's
  `LeveeSchema.Drains` recorded as declared is the Tool's to take back, and any other reading the audit is held to the
  one the Hosts name.
- **The scaffold's pipeline fixture reads its plan over the Host's own settings:** Development, the Host's appsettings and
  user secrets and the environment, as the Host under test reads them, where it read an empty configuration.
