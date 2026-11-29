---
status: held
release: 0.0.1-alpha.5
from: a trial
---

# A row-lock LINQ operator (`.ForUpdate()`)

Not now: a rule across rows is a method on the one aggregate whose child rows they are, whose version every change
moves; work split across workers is one job per item, its handler checking what's persisted
([a rule across rows, without a row lock](../aggregates.md#a-rule-across-rows-without-a-row-lock)).

**Why:** EF Core 10 and Npgsql's provider have none, so each alpha.5 trial agent wrote `FromSql(... for update)`, raw
SQL a renamed column breaks only at run time. Each lock held what a shape already holds: a parent row locked so two
concurrent changes to two of its children couldn't both break a rule between them, which the parent holding them as
child rows holds through its version; and a batch a worker claimed, which Oxbow's queue spreads, `Unique` keeping a
duplicate from being queued while one is live and the job's check of what's persisted keeping a rerun from acting twice.
Built when an app has a real hot-row case: one row whose current state a decision of several steps reads, many writers
at once, and measured retries costing more than waiting. Not a counter, which Postgres already serializes.
