---
bump: minor
---

## Upgrading
- **The owner upgrades the schema, then re-runs the runtime role's grants, before a Host counting a quota across a parent
  or the platform starts on 0.12.0, and before a table is made a partition's read-only one:** `LeveeSchema.Upgrade`
  (`migrationBuilder.UpgradeLeveeSchema()`), then `LeveeSchema.Grants` (`dotnet levee db grants`). Until then such a Host
  doesn't start, and `EnableScopePartitionReadOnly` refuses to run.

## Levee
- **`QuotaBy.Parent` and `QuotaBy.Platform`:** a quota counted across every project of one organization (in any subscope,
  and at the organization's own level), or once across the platform. The parent is the one the database pins the call's
  transaction to; a call under none is refused `scope.parent`, never run uncounted.

## Levee.EntityFrameworkCore
- **A partition's read-only rows: `EnableScopePartitionReadOnly(table, column)`** (`LeveeSchema.PartitionReadOnly`), read
  by every subscope of the partition its column names and written by the platform alone. Granted and held at start as
  Levee's other isolations; a delivery from a row of it is bound to its partition, a fill kept for every tenant refuses its
  credential, a scope's write held to a root on it is refused at start, and a row the platform wrote takes its partition
  from a founding.
- **`EnablePlatformOnly` moves every kept read on,** as the other isolations that narrow a table do.

## Levee.Cli
- **`dotnet levee db isolate <table> <column> --partition --read-only`** prints `EnableScopePartitionReadOnly`'s SQL.

## Docs
- **[Postgres](docs/postgres.md#setup-as-the-owner):** a partition's read-only rows.
- **[Operations](docs/operations.md#counted-across-an-organization-or-the-platform):** a quota counted across an
  organization or the platform.
