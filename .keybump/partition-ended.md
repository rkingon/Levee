---
bump: minor
---

## Upgrading
- **Ending a partition is this release's:** run the Tool (Levee's schema by `UpgradeLeveeSchema`, the modules, the runtime
  role's grants) before the Hosts, as on any release, and end no partition until every Host, worker and Tool runs this
  release and every unit of work begun before the upgrade has ended: one of a release before holds no partition from its
  ending. A schema not yet upgraded refuses an ending, with its fix; a module keeping partitions' rows installed from before
  it ends them refuses every ending until the Tool installs it again.
- **A platform's write mapping a partition under a parent, and `EnableScopeParents`' first mapping, run at read committed**
  (the default), and the Tool's `LeveeOwner.GrantMembershipAsync` too: each refuses a transaction at another level.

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
