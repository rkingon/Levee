---
status: built
release: 0.10.0
from: a consumer
---

# `LeveePostgres` makes every role it's given before `Migrate`

Built: `LeveePostgres.StartAsync` makes `DrainRole` with the app's role and the jobs role, before `Migrate`, as
`dotnet levee dev` already did (`OwnerSetup.Roles`). The drains' grants (`LeveeSchema.DrainGrants`) still run after
Levee's, once the migration has run: they refuse the runtime role Levee's grants name, and reset the drains' role to
their list, so what a migration granted it beyond that is taken back.

**Why:** an app migration that names the drains' role (a policy, a grant) failed in tests on a role that didn't exist yet,
while the same migration ran in dev and production, where the roles are made before migrating. Dev and Testing share
one definition of the roles so they can't disagree; they had, on when.
