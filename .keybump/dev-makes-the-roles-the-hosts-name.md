---
bump: minor
---

## Upgrading
- **`dotnet levee dev` makes the roles the Hosts name:** a Host whose `Postgres:Logins:app:Username` (or `jobs`) names a
  role other than `app` (or `jobs`) is now given that role, and the database dev kept, granted to `app` and `jobs`, is
  refused: run `dotnet levee dev --reset-database` once.

## Levee.Cli
- **`dotnet levee dev` makes the app's roles as the Hosts name them:** `Postgres:Logins:app:Username` and
  `Postgres:Logins:jobs:Username`, wherever dev reads a Host's settings; a Host naming none takes them, `app` and `jobs`
  where none does, and Hosts that disagree refuse the run. The Tool is given the same keys beside the owner's; a Tool
  that calls `LeveeSchema.Grants` is the one that grants, and dev's grant steps aside; a kept database granted to other
  roles is refused, with `--reset-database` as the fix ([in development](docs/postgres.md#in-development),
  [its decision](docs/decisions/dev-makes-the-roles-the-hosts-name.md)).
