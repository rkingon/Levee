---
status: open
release: 0.17.1
from: a trial
---

# A module's Host side activated by composing it

Not yet; for 0.18. A module is composed by its references, each Host activates its Host side (`Add…`, `Map…`), and the
app's access policy decides what its senders may do ([its Host side](a-modules-host-side-its-hooks-and-its-jobs.md)).
Activating a module's Host side and granting its senders by composition alone would change what a Host serves and what a
caller may do without a line in that Host, which a fix release doesn't do. 0.17.1 ships the scaffold's side: the
generated test fixture and Tool wire the modules an app composes. A drain's grants wait for this too: the scaffold's Tool
grants none, since granting them on a drain's login being named alone would let a login left in its settings read every
tenant's audit where no drain is composed.

Activation is per Host on purpose: each process decides what it serves, so a worker sharing the Composition gets no
endpoints and no credentials. A module's `IAccessGrants` answers for its own words, and the app's policy keeps its veto.
Automatic grants for a module's sender would reach the app's own operations, so it's decided with the module's contract,
not as a default.

**Why:** a trial wrote eleven references across five projects to compose its modules; most of it is what the scaffold
now generates, and the rest is the authorization choice above.
