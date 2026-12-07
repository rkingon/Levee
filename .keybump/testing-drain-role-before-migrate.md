---
bump: patch
---

## Levee.Testing
- **`LeveePostgres` makes the drains' role before `Migrate`:** `DrainRole` is made with the app's and the jobs role, so a
  migration that names it finds it; its grants still follow Levee's, after the migration
  ([decision](docs/decisions/testing-makes-every-role-before-migrate.md)).
