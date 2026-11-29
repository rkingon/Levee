---
status: built
release: 0.0.1-alpha.3
from: a trial
---

# Concurrency, on by default at the aggregate

Every root's version is `xmin` (`AddLeveeConventions()`, refused at start when missing), the aggregate is its root's
row, and an `IVersionedOperation` holds its one root to the version its caller saw (LEVEE114 holds that it writes). It's
in the context's own conventions, not the options, so a Tool's or a migration's model is the host's.

**Why:** Removing `.IsConcurrencyToken()` still built clean and passed a sequential stale-edit test, while overlapping
requests both returned 200 and one edit was lost. Now proved by two requests held to read the same version before either
writes: one commits, one is `store.stale`. An aggregate is its root's row: every part of it a complex type on the root's
own entry, as a document store keeps one (Marten's documents, an event stream), so a change to it is a change of the
root, EF's own concurrency check covers it, and nothing is inferred. Owned types were allowed on the row too, and taken
out: they're entities with keys of their own, so a change to one isn't the root's and a key on one escaped the cascade
check.

Two designs were built and taken out first: Postgres triggers holding [one aggregate per transaction for every
writer](one-aggregate-per-transaction-in-the-database.md), and then a unit of work that worked out from EF's change
tracker which roots a child's change should move. Six audit rounds kept finding shapes around an aggregate rebuilt from
a freely mapped graph (split tables, many-to-many links, two navigations to one type, save callbacks). One aggregate per
operation stays the convention, held for an `IVersionedOperation` by whose version its saves moved. Reopened in alpha.5
for [parts that need a table of their own](aggregate-parts-as-child-rows.md).
