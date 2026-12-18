---
bump: patch
---

## Upgrading
- **A Host refuses a schema 0.18.0's upgrade didn't reach:** where `levee_policies_read_once()`, which
  `UpgradeLeveeSchema()` installs, isn't in Levee's schema, the Host's start names it (a `Levee018` migration recorded
  without the call left the policies reading per row, and 0.18.0 started on it unnoticed). Before rolling 0.18.1, add a
  new migration as the owner (`dotnet ef migrations add LeveeUpgrade`) whose `Up` is
  `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` for a schema of the app's) and run the Tool
  as every deploy does; the applied empty migration isn't run again, so the call can't go in it. A schema 0.18.0's
  upgrade reached, or one made fresh, needs nothing; a 0.18.0 Host on the upgraded schema runs as before
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).

## Levee.EntityFrameworkCore
- **The start refuses a Levee schema without 0.18.0's upgrade** (`levee_policies_read_once()` missing), its Fix a new
  owner migration calling `UpgradeLeveeSchema()` ([startup checks](docs/reference/startup-checks.md)).

## Docs
- **From 0.17.2 to 0.18.0:** `dotnet levee catalog <Host project> --write` records the modules' `levee.*` operations
  before the final `dotnet levee check`; in 0.18.0 `t.Staff()` fails the build (LEVEE180) while a mapping's
  `.LeveeStaffAccess(...)` refuses the start; a `Levee018` recorded without `UpgradeLeveeSchema()` passes 0.18.0
  unnoticed and is refused from 0.18.1 ([deploying](docs/deploying.md#from-0172-to-0180)).
