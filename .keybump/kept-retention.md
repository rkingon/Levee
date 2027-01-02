---
bump: minor
---

## Upgrading
- **A table declared `KeepAfterEnding` with a period loses an ended partition's rows once it passes**, by Levee's periodic job
  or the owner's `LeveeSchema.SweepExpiredKeys()`, once the Tool has upgraded the schema and run the grants. A period on a
  table that's partitioned, inherits or is inherited from, is isolated by more than one column, or carries a policy of the
  app's own is refused where it's declared: declare it `KeptFor.Ever` and remove its rows yourself.
- **An owner declaring a table both append-only and kept for a period makes a role** (`levee_expiry_…`, non-login): one that
  can't make roles is refused that declaration, its hint naming what a role that makes roles runs. Nothing else needs it.

## Levee.EntityFrameworkCore
- **`KeepAfterEnding(table, reason, KeptFor.Days(n))` is a retention:** its rows of an ended partition are removed once n days
  have passed since the ending, never where another table's row references them; a table that can't be cleared is a
  warning in the log, and the rest are
  ([Rows when a partition ends](docs/postgres.md#rows-when-a-partition-ends)).
- **`MakeAppendOnly` on a table kept for a period** admits Levee's removal of its rows past the period, by the installation's
  own expiry role alone; the runtime role and any other function of the owner's are refused as before. The audit's tables are
  unchanged.
- **An ending's removal holds a row referenced through a key a policy hides from it, or a deferred one**, rather than
  cascading into what it can't see or failing at commit.
