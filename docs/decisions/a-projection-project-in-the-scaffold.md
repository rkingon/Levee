---
status: held
release: 0.12.0
from: a consumer
---

# A Projection project in a new app, and `generate` for one

Held: `dotnet levee new` makes no Projection project, and `generate` has no command for one. An app that needs one (its
own public API, or a source's poll) adds a project with `<LeveeRole>Projection</LeveeRole>` and its references, as
[the shape of an app](../shape.md) shows, and the role's rules hold it from its first build.

**Why:** most new apps project nothing beyond the generated HTTP and MCP, so a Projection project in every scaffold would
sit empty. What goes in one (routes, a poll) is the app's choice, and the role's references and analyzers already say what
it may hold. A `generate` for it is worth adding once apps converge on what one first holds.
