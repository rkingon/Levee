---
status: built
release: 0.32.0
from: the maintainer
---

# What a Levee upgrade, or a changed declaration, does to a table's search

A release that changes the code of a table's search (its triggers' functions, its search) writes it in place:
`UpgradeLeveeSchema` (and `AddLeveeSchema`, which does what it does) writes each generation's code again from what its
installation recorded, with no model, no refill and nothing for the app to declare again; run again, it changes nothing, and a
generation still filling keeps where its fill was. A declaration the app changes (a field, an identifier's kind, the key), or
the table's isolation, makes a new generation, filled beside the old one; the old one answers until the new one is ready, and
is kept by its own triggers all that while, both written by every write, until the cutover drops it in the fill's last
transaction. One that can't be kept (a trigger missing or changed, a column it reads gone, its isolation or key changed) is
dropped at once, and the search says it isn't ready until its replacement is. The one refill an upgrade starts is for words
folded under another version of ICU than the server's now ([why](search-classifies-by-unicode-not-the-databases-locale.md)).

**Why:** a Host refusing to start after a routine upgrade, until the app declares its searches again, would turn every
release into a migration; and a search that stops answering while it's made again would take an app's search box away for as
long as a fill takes. A generation that answers is always kept, so it never answers a row from what it was: another scope's
key, or a personal word cleared since.

Not taken:
- **A storage version that refills every generation on upgrade:** nothing has shipped with another storage; the release that
  first changes how words are stored writes its own move.
