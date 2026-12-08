---
bump: major
---

## Upgrading
- **A fixture that names no `Image` runs the app's `<LeveeDevPostgresImage>`**, where it ran `postgres:17-alpine`: an app
  that names one for `dotnet levee dev` and wants its tests elsewhere sets `LeveePostgresOptions.Image`. The property is
  read from the Test project's evaluation, so one named in a Host's project alone moves to `Directory.Build.props`.
- **A fixture on Postgres before 16 is refused as its container starts** (Levee's schema never ran there): an image the
  fixture names, or `<LeveeDevPostgresImage>`, moves to 16 or later.

## Levee.Testing
- **`LeveePostgres` on the app's development Postgres:** `LeveePostgresOptions.Image` defaults to the image
  `dotnet levee dev` runs, so an extension the app's image carries (pgvector) is there in its tests
  ([the decision](docs/decisions/tests-on-the-apps-dev-postgres.md)).
- **An image on Postgres before 16 is refused as its container starts**, naming where it was named, rather than failing in
  Levee's schema.

## Levee
- **A Test project carries `<LeveeDevPostgresImage>` into its run** (its runtimeconfig), where `LeveePostgres` reads it.
