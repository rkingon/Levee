---
status: held
release: 0.12.2
from: a consumer
---

# A hand-written MCP tool that declares the operation it sends, with Levee's schema public

Held: a tool is an operation, listed and called through `WithLeveeOperations`: `BoundInputs` with `Bind` supply what it
takes from the session, `Render` how its result reads, `Include` which operations are tools, and the access policy's and
admissions' `ListsAsync` which a caller is listed ([Clients](../clients.md)). A tool that sends something else is an
operation of its own.

**Why:** MCP is a projection of the catalog with no logic of its own ([its decision](mcp-projection-generated.md)); a
tool written beside it is a second catalog, whose names, schemas and refusals are its own, and a public schema writer would
let it look like Levee's without being held as Levee's are.
