---
status: built
release: 0.32.0
from: the maintainer
---

# Record search: a module of Levee's own, or Levee's core?

Core, in `Levee.EntityFrameworkCore`: the migration line `EnableDeclaredSearch(TargetModel)` installs everything it calls
(Levee's search functions, the `fuzzystrmatch` extension where it's missing, each table's tables, triggers and fill), as
`AddLeveeSchema` and `EnableFeed` do, and `UpgradeLeveeSchema` brings it up to a later release. Nothing is installed for an
app that declares no search.

**Why:** a migration can't call what a later step installs. The Tool runs `MigrateAsync` before `LeveeSchema.Modules`, so a
migration that installed a searched table's triggers over a module's functions would fail on a clean database, and a
replayed migration or an upgrade from 0.31 likewise. The search is a mapping and a query of the app's own context, as a feed
is, with no operations, host side or composition of its own, which is what a module is for.
