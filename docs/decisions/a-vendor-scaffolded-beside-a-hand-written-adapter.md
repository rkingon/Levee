---
status: built
release: 0.17.1
from: a trial
---

# A vendor scaffolded beside a hand-written adapter

Built: `dotnet levee generate adapter` over a port with one adapter and no setting to choose among them still writes
nothing, and its Fix now says when each arrangement applies: to replace the adapter, remove it and run again; to keep it
serving beside the vendor, declare the port `[Port(SelectedBy = "Providers:<Name>", Default = "<its-name>")]` and name it
`[Adapter("<its-name>")]`, a name from its class the vendor's doesn't take. Run again, the vendor is scaffolded and the
setting left unset, so the adapter that served still does until a deployment names the vendor
([Scaffolding an adapter](../providers.md#scaffolding-an-adapter)).

Not taken: rewriting the port and the hand-written adapter itself. Both are the app's code, and a port gains its setting
in one deliberate change.

**Why:** the Fix it had, `SelectedBy` and a name on each adapter, followed as written left the setting unset with no
default, so the scaffold wrote the vendor's name into the Host's settings and the Host moved to the new vendor without
being asked; and replacing the adapter, the other way out, wasn't said.
