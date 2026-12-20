---
status: held
release: 0.12.1
from: a trial
---

# A source's registration changed while `dotnet levee dev` runs

Held: hot reload applies a change to a Composition file's registration (a polled child's `where`) and says so, but a Host
reads its sources' options once, as it starts, so it keeps the old one until it restarts: a Composition change needs a
restart ([Developing locally](../dev.md#known-limits)).

**Why:** nothing tells a registration a Host reads only as it starts from a change hot reload applies, so a warning would
fire on unrelated edits too; the dev loop's page says to restart instead.
