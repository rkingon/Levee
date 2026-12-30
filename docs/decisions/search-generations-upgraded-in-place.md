---
status: built
release: next
from: the maintainer
---

# What a Levee upgrade does to a table's search

A release that changes only the code of a table's search (its triggers' functions, its search) writes it in place:
`UpgradeLeveeSchema` (and `AddLeveeSchema`, which does what it does) writes each generation's code again from what its
installation recorded, with no model, no refill and nothing for the app to declare again. A release that changes what's stored
(how words are folded or split, the tables' shape) moves Levee's storage version on, and the upgrade fills a new generation
of each table's words beside the old one, which goes on answering, its triggers dropped, until the new one is ready
(`LeveeSchema.FillSearch()`, the Tool's step after the migrations); then the old one is dropped. A declaration changed by the
app, or the table's isolation, is filled the same way by its migration.

**Why:** a Host refusing to start after a routine upgrade, until the app declares its searches again, would turn every
release into a migration; and a search that stops answering while it's made again would take an app's search box away for
as long as a fill takes. The old generation's words are what it held when its replacement began: a row written since is
found by what it had then, and a row deleted is never answered, since every answer is read back from the table.
