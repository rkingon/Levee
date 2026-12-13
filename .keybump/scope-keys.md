---
bump: major
---

## Upgrading
- **0.14 and 0.15 don't run side by side:** a 0.14 process proves a table's isolation again as it works (a sealed row's
  handover, an inbound root, an OAuth grant) and refuses the policy the upgrade writes. Drain and stop every 0.14 Host and
  worker on the database, run the Tool (the migration with `UpgradeLeveeSchema()`, then the grants), then start 0.15
  ([From 0.14 to 0.15](docs/deploying.md#from-014-to-015)).
- **Levee's schema is upgraded, as the owner, before a Host starts:** `migrationBuilder.UpgradeLeveeSchema()` in a
  migration (`LeveeSchema.Upgrade`), then Levee's grants again. It moves each isolation policy an earlier installer
  wrote on the app's tables to the key compared exactly, maps each partition's parent again where the mapping kept another
  spelling, and moves every kept read on; an integer's policy keyed through another integer type (`columnType: "bigint"`
  on an `integer` column) moves too. Until it runs, a Host doesn't start; a policy under Levee's name it leaves (written by
  hand, or changed since) is named at start, and the installer again in a migration takes its place. One keyed by a column
  of no key's type (a `numeric`, a `citext`) is left as it was, and named at start with the migration that moves it: its
  policy dropped, the column altered to a key's type that keeps each owner one value (`bigint` where every value is a
  whole number, `text` in one spelling per owner otherwise; a parent's with the parent mapping's column, then
  `EnableScopeParents` again), then the installer.
- **Every key is compared exactly, as its column's own text:** an app that keyed a uuid table by a Guid spelled upper
  case or in braces, an integer's by `01`, or text under a case-insensitive collation by another case, now reads and
  writes none of those rows. A key is the column's spelling: `Guid.ToString()`, an integer's digits, text as stored.
- **`EnableScopeIsolation`, `EnableScopePartitionIsolation`, `EnableScopePartitionReadOnly`, `EnableScopeParentIsolation`
  and their `LeveeSchema` methods take no column type:** drop the third argument (`"uuid"`); a schema of Levee's own is
  named, `schema: "billing"` ([LEVEE189](docs/rules.md#levee189-an-isolations-schema-is-named)). `dotnet levee db isolate`
  refuses `--type`. A key column of another type than text, varchar, uuid, smallint, integer or bigint is refused.
- **A child's and its root's scope column under a nondeterministic collation is refused**, by `HoldChildToRoot` and at
  start: alter it to a deterministic one (`collate "default"`). A child's key that compares the scope by an operator class
  of the app's is refused at start: rebuild the index it rests on with the column's own, then each key resting on it as it was.
- **Founding judges a partition by its key as spelled:** a partition `01` is no longer taken by rows or a parent of `1`'s.
- **`levee_partition_key` is gone:** a Tool that looked a partition's parent up through it (a first member's seed)
  compares the mapping with the partition as spelled, `where partition = $1`.

## Levee.EntityFrameworkCore
- **A scope key compared exactly in every isolation:** one scope's, a partition's, a partition's read-only rows and a
  parent's, installed or declared, compare the key with the owner column's own text under `"C"`, so two spellings of one
  value never reach the same rows. Each installer takes the place of Levee's own policies on its table and moves kept reads
  on. The start refuses a policy under Levee's name that compares less exactly, two installers' policies on one table, a write
  policy whose read is gone, a key column of no key's type (with the migration that moves it), a child keyed to its root
  over a scope column a nondeterministic collation or an equality of the app's own compares, and a schema from before this
  release; the inbound roots' and OAuth
  grants' proofs of a table's policy recognise the exact predicate alone.

## Levee.Cli
- **`dotnet levee db isolate` takes no `--type`:** every key is compared as its column's text.

## Levee.Analyzers
- **[LEVEE189](docs/rules.md#levee189-an-isolations-schema-is-named):** an isolation's schema passed by position, where
  a column's type went before 0.15.0, is refused; it's named.

## Docs
- **[Postgres & RLS](docs/postgres.md#setup-as-the-owner):** a key compared exactly, the key column's types, and upgrading
  to it; [Aggregates](docs/aggregates.md) on a child's key under a collation.
- **[A scope key compared exactly in every isolation](docs/decisions/scope-keys-compared-exactly-in-every-isolation.md):** built.
