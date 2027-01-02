---
bump: major
---

## Upgrading
- **Run this release's whole deploy before its Hosts:** Levee's schema (`UpgradeLeveeSchema`, in a new migration of the
  app's), every module again (Levee.ApiAccess 6, Levee.Identity 5, Levee.Inbound 5, Levee.Invitations 7, Levee.Plans 2,
  Levee.Webhooks 4), Levee's grants, then sign-in's store (`LeveeIdentitySetup.MigrateAsync`, adding
  `20270101000000_AccountEndings`) and its grants (`LeveeIdentitySetup.Grants`), which readiness asks for. A 0.37 Host
  doesn't start on an older module or store, whether or not the app ends anything, nor, where its catalog declares an
  ending, on a schema the upgrade didn't reach ([From 0.36 to 0.37](docs/deploying.md#from-036-to-037)).
- **The Tool's membership and mapping writes run at read committed**, Postgres's default: `LeveeOwner.GrantMembershipAsync`,
  `GrantParentMembershipAsync` and `AdoptClientAsync`, a platform write mapping a partition under a parent and
  `EnableScopeParents`' first mapping refuse another isolation level (SQLSTATE 25001).
- **Before the app ends a partition, each table held to a scope says what its rows become** (`KeepAfterEnding` or
  `RemoveAtEnding`, in a migration): a row left in a table declared neither fails that ending, and nothing checks before one
  meets it; a declaration before `UpgradeLeveeSchema()` fails the migration, naming the fix
  ([Rows when a partition ends](docs/postgres.md#rows-when-a-partition-ends)).
- **Closing a tenant or deleting an account is offered once every Host, queue worker and Tool runs this release** and no
  process of the one before is left: an older writer isn't held from an ending, and an older Host goes on honoring an ended
  account's tokens. An app that deploys by rolling runs both side by side as it rolls, so it's two deploys: this release
  with no operation that ends one, then, once that has finished, the operation. Each call refuses, changing nothing and
  naming its fix, where the schema, a module or the grants are older.
## Levee
- **`IMemberships.EndAsync()`** ends the operation's partition from its own write declaring it (`[Operation(..., EndsPartition
  = true)]`): every member, the last owner included, its tenant roles, route claims and connections' OAuth grants, in every
  scope of it, and each installed module's rows. From its commit every unit of work in the partition is refused, its key
  for good ([A partition ended](docs/security.md#a-partition-ended)).
- **`scope.partition_held`:** an ending refused, nothing changed, while the partition is under a parent or a module holds it.
- **`scope.ended`:** a read, a write, a founding, a grant or a mapping in an ended partition.

## Levee.EntityFrameworkCore
- **`migrationBuilder.KeepAfterEnding(table, reason, KeptFor.Days(n))`** (or `KeptFor.Ever`) and
  **`migrationBuilder.RemoveAtEnding(table)`**: what each table held to a scope keeps of an ended partition, or has Levee
  remove as the ending finishes. A row left in a table declared neither fails the ending, the tables named in the log; a
  table inheriting from another goes as its own declaration says, never its parent's
  ([Rows when a partition ends](docs/postgres.md#rows-when-a-partition-ends)).

## Levee.AspNetCore
- **The published catalog says `"endsPartition": true`** of an operation that may end its partition.

## Levee.Cli
- **`dotnet levee catalog` marks an ending ("ends it")**, and `catalog diff` calls one that no longer ends its partition
  breaking.

## Levee.Analyzers
- **LEVEE293:** `EndsPartition = true` on a read, a subscription, a write in no partition (`Platform`, `Unscoped`, a
  parent's level) or a joining write fails the build ([LEVEE293](docs/rules.md#levee293-a-partition-is-ended-by-its-own-write)).
- **LEVEE004** refuses SQL of the app's calling the partition's fence or ending, or setting `levee.ends` or `levee.beside_of`.
