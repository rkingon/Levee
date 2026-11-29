---
status: built
release: 0.0.1-alpha.1
from: an audit
---

# The ninth independent audit's findings

The isolation check holds per target (database, role, search path), not per context type; a throwing scope key, a
cancelled subscription open and an SSE error under backpressure kept to the failure contract; MCP binds only inputs an
operation takes; `generate` reuses a declared result; LEVEE018's endpoints are an endpoint route builder's `Map*`.

**Why:** The same stance as [the second audit's](audit-2-runtime-guard-and-database-stamped-audit.md): each claim a
probe could still falsify is held now, by a test that fires and one that doesn't, or restated as exactly as strong as
the code.
