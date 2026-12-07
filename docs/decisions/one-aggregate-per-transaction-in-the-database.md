---
status: built
release: 0.9.0
from: an audit
---

# One aggregate per transaction, held by the database

Built: a versioned operation's unit of work names its one aggregate and its caller's version to the database, and each root
table's trigger refuses a write of any other root, a root inserted, or the named root's key changed, whatever writes it (raw
SQL, a set-based write, a child's trigger writing its root), `internal` and not transient. An unversioned operation is free to
change several aggregates, each held to its own version. `migrationBuilder.HoldAggregates<TContext>()` installs the triggers from
the context's model; the Host doesn't start while a mapped root or child table lacks them, or has them other than its model says.

**Why:** alpha.3's triggers were taken out because the aggregate was worked out from a freely mapped graph (split tables,
many-to-many links, two navigations to one type), and six audit rounds kept finding shapes around it. Since alpha.5 an
aggregate is declared: one root on its own table, child rows in one collection each, refused at start in any other shape. The
triggers are generated from that declaration, not inferred, and the start check compares them with it. The settings the unit
of work names are a guard against a mistake, not a boundary: SQL of the app's can set them, as it can any setting.
