---
bump: minor
---

## Levee.EntityFrameworkCore
- **`KeepAfterEnding(table, reason, KeptFor.Days(n))` is a retention:** its rows of an ended partition are removed once n days
  have passed since the ending, never where another table's row references them; a table that can't be cleared is a
  warning in the log, and the rest are
  ([Rows when a partition ends](docs/postgres.md#rows-when-a-partition-ends)).
- **A period is refused where it's declared** for a table that's partitioned, inherits or is inherited from, is isolated by
  more than one column, or carries a policy of the app's own: it's kept `KeptFor.Ever`, its rows the app's to remove.
- **`MakeAppendOnly` on a table kept for a period** admits Levee's removal of its rows past the period, by the installation's
  own expiry role alone (`levee_expiry_…`, non-login, made by the owner's migration as it declares the table; an owner that
  can't make roles is refused that declaration alone, its hint the SQL a role that can runs); the runtime role and any other
  function of the owner's are refused as before. The audit's tables are unchanged.
- **An ending's removal holds a row referenced through a key a policy hides from it, or a deferred one**, rather than
  cascading into what it can't see or failing at commit.
