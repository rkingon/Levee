---
bump: minor
---

## Upgrading
- **Every aggregate's tables are held by Levee's triggers, and a Host doesn't start until they are:** add one migration, run
  by the owner, after the ones that create your aggregates' tables, and call it again in each later migration that adds a
  root, a child table, or renames one of their columns:
  `migrationBuilder.UpgradeLeveeSchema(); migrationBuilder.HoldAggregates<YourDbContext>();` (the context is built from its
  `DbContextOptions<YourDbContext>` constructor; for any other, `migrationBuilder.Sql(LeveeSchema.HoldAggregates(model))`).
  Run Levee's grants again after it ([Aggregates](docs/aggregates.md#database-guarantees)).
- **A raw write of a child row now moves its root's version:** one committed after an operation loaded the aggregate and
  before its save is `store.stale` where it was `internal`, and one in the same operation, before a save of that root, makes
  that save stale. Write an aggregate through its root or past the unit of work, and past it last.
- **A versioned operation that writes another aggregate's root past the unit of work** (raw SQL, `ExecuteUpdate`), or
  inserts one, is refused `internal`; one that writes its own root set-based is held to the version its caller saw.
- **A `Conflicts` create keyed by `context.NewId()` with nothing unique to refuse its repeat now fails `internal` as it
  commits:** take the id from the input, declare a unique natural key (`HasIndex(...).IsUnique()`), or declare it
  `Idempotent` ([its decision](docs/decisions/conflicts-on-a-create-whose-id-levee-picks.md)).

## Levee
- **`[Quota(name, By, Limit, WindowSeconds)]`:** an operation's calls counted by subject or scope in fixed windows, a
  write's in its own transaction (a rollback gives the call back, a key's repeat isn't counted), a read's apart (refused
  when it can't be counted, unless `WhenUncounted = Uncounted.Allow`); past the limit, `quota.exceeded` with the time until the
  window ends ([Operations](docs/operations.md#a-quota)).
- **`IReadVersionedOperation<TId>.ReadInputs`:** a write held to the fingerprint of the inputs it read, refused
  `store.stale` only when they moved, not over every write of the root ([A value derived from an aggregate](docs/derived.md#its-inputs)).
- **A flush from a `DetectedAllChanges` handler is refused** as one inside the save is.

## Levee.EntityFrameworkCore
- **`HasInputs(name, ...).WithParts(...)` and `InputsOfAsync(root, name, ct)`:** a root's inputs named in the model, and
  their fingerprint taken where the root is read ([its decision](docs/decisions/a-recompute-held-to-the-inputs-it-read.md)).
- **`EnablePlatformOnly(table)` (`LeveeSchema.PlatformOnly`):** a table only platform operations
  read and write, granted and taken by the start check as Levee's other isolations
  ([its decision](docs/decisions/a-table-only-the-platform-reaches.md)).
- **`HoldAggregates<TContext>()` (`LeveeSchema.HoldAggregates(model)`):** each root's table and child table held by
  triggers: a raw child write moves its root's version, and a versioned operation is held to one aggregate and its caller's
  version whatever writes it ([one aggregate per transaction](docs/decisions/one-aggregate-per-transaction-in-the-database.md),
  [raw SQL against a child table](docs/decisions/raw-sql-against-a-child-table.md),
  [set-based writes](docs/decisions/set-based-writes-held-to-a-version.md)).
- **Each save runs in a savepoint of Levee's own,** so the history names an update whatever EF's `AutoSavepointsEnabled`
  ([its decision](docs/decisions/history-without-automatic-savepoints.md)).
- **`levee_quota` and `levee_quota_take`** in Levee's schema (`UpgradeLeveeSchema`), granted by `Grants`, swept with expired
  keys.

## Levee.Cli
- **`dotnet levee db platform <table>`:** prints `EnablePlatformOnly`'s SQL.

## Docs
- **[A value derived from an aggregate](docs/derived.md)** rewritten around a campaign's estimate held to its inputs, with no
  read-again loop; **[Operations](docs/operations.md#a-quota)** gains a quota.
