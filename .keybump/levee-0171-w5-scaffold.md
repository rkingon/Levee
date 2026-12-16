---
bump: patch
---

## Upgrading
- **An app scaffolded before 0.17.1** keeps what it has: nothing of the scaffold is rewritten. To take what a new one
  ships, pin `dotnet-ef` beside `levee.cli`, add the design-time factory and a first migration calling `AddLeveeSchema()`
  ([Migrations](docs/postgres.md#migrations)), and give its Tool the roles and grants of
  [the Tool, whole](docs/postgres.md#the-tool-whole).

## Levee.Cli
- **`new` ships what a first deploy needs:** `dotnet-ef` pinned in the tool manifest at the EF Core Levee is built on (a
  repository's own pin kept), the design-time factory beside the context, and the first migration,
  `00000000000000_Initial`, making Levee's schema with `dotnet ef`'s own snapshot of the scaffold's model; the pipeline
  fixture builds its database from that migration. `--tool` writes the owner's work whole: the migrations, Oxbow's
  tables, the roles the Hosts connect as (a password, where the Tool is given one, set only as it makes the role), then
  the modules, the credential leads and every role's grants in one transaction; a drain's role and grants are the
  app's to add with the drain it composes. With a Tool, `new`'s next steps name it rather than `db schema` and `db grants`
  ([Quickstart](docs/quickstart.md), [the decision](docs/decisions/the-scaffold-ships-its-first-migration-and-the-tools-grants.md)).
