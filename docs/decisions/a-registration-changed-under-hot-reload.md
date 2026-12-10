---
status: held
release: 0.12.1
from: a trial
---

# A source's registration changed while `dotnet levee dev` runs

Held for 0.13: hot reload applies a change to a Composition file's registration (a polled child's `where`) and says so, but
a Host reads its sources' options once, as it starts, so it keeps the old one until it restarts.

**Why:** which changes a Host reads only as it starts is the dev loop's to restart for; telling them from the ones hot
reload applies is a shape of `dotnet levee dev`'s.
