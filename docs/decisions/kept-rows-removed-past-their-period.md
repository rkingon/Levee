---
status: built
release: 0.37.0
from: the maintainer
---

# A kept table's rows of an ended partition removed once the period it's kept for has passed

Built: a table declared `KeepAfterEnding(table, reason, KeptFor.Days(n))` loses an ended partition's rows once n days (of
UTC) have passed since the tombstone's `ended_at`, removed by Levee's sweep: its periodic job (`levee_process_keys`) as the
runtime role, and `LeveeSchema.SweepExpiredKeys()` for an app whose processes work no queue. Only an ended partition's rows,
only from a table whose declaration still holds (`to_regclass(name) = relation`), and never where a row of another table
references them (the ending's own check, shared: a key whose action would reach rows a policy hides from the sweep, or that's
deferred, holds them). `KeptFor.Ever` is never removed. A table the sweep can't clear is a warning in the log, with why and
the fix, and the rest are cleared; every sweep tries it again. Each partition cleared is marked under the declaration in
force (`levee_partition_expired`), so a sweep reads only what's newly past its period; a row the app writes into an ended
partition after that is its own to remove.

Two limits hold the scope to what retention needs. **An ordinary table alone:** a period is refused where it's declared for a
table that's partitioned, a partition, inherits or is inherited from, is isolated by more than one column, or carries a
policy of the app's own that could hide a row from the sweep, and one that
becomes so later is passed over and logged: no declaration is guessed for a row, and keeping a row too long, said so, is the
safe side. **A role only where it's needed:** a table both append-only and kept for a period keeps refusing every update
and delete, the runtime role's and any function of the owner's, but a delete of a row past its period by the installation's
own non-login role (`levee_expiry_<16 hex of its database and schema>`), the owner of the one function Levee's sweep deletes
through; its own trigger function, `levee_partition_kept_append_only()`, admits that and nothing else. The owner makes the
role as it declares such a table (in either order with `MakeAppendOnly`); an owner that can't make roles is refused that
declaration alone, with what a role that makes roles runs, and installs, upgrades, declares every other table and sweeps
all the same. An aggregate's child table, whose removal writes its root, can't be both. The audit's append-only trigger is
untouched.

**Why:** the maintainer asked for kept data, and kept with no end is a problem of its own: a table kept seven years for the
law has to lose those rows after seven years, with no app writing its own sweep for every kept table. It's Levee's sweep
because the tombstone and the declaration are Levee's, and the period is the owner's, declared once beside the reason.
