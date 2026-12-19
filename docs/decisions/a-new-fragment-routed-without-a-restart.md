---
status: held
release: 0.12.0
from: a consumer
---

# A new fragment routed without restarting the web

Superseded by [a new fragment answering as soon as it hot-reloads](a-new-fragment-mapped-as-it-hot-reloads.md): built in 0.14.0, so the restart below is no longer needed.

Held: a web maps each `[Fragment]` component's route once, as it starts. `dotnet watch` applies a new fragment, or a
changed route, to the running web as a hot reload, so the component is there and its route isn't until the web starts
again: stop `dotnet levee dev` and run it again, or press Ctrl+R in a `dotnet watch` of the web alone
([The dev loop](../web.md#the-dev-loop)).

**Why:** a route table rebuilt on a hot reload would be a second way fragments are mapped, one only development runs, and
what it would map is the bindings each fragment's route and parameters are checked against as the web starts, so a
fragment the start would refuse would answer until the next restart. A restart maps it the one way every environment does,
once per fragment added, and a page's markup, a fragment's body and its styles still reload as they're saved.
