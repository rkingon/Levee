---
status: held
release: next
from: a consumer
---

# A hand-written MCP tool that declares the operation it sends, with Levee's schema public

Held: a tool is an operation, listed and called through `WithLeveeOperations`, whose `Bind`, `Render` and `Include` shape
what it takes from the session, how its result reads and who's listed it; a tool that sends something else is an operation
of its own.

**Why:** MCP is a projection of the catalog with no logic of its own ([its decision](mcp-projection-generated.md)); a
tool written beside it is a second catalog, whose names, schemas and refusals are its own, and a public schema writer would
let it look like Levee's without being held as Levee's are.
