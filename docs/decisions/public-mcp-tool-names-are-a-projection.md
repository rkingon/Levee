---
status: held
release: 0.0.1-alpha.1
from: app-b
---

# MCP tool names chosen per tool, for names outside clients already call

Held: a tool whose name outside clients already call is a public API, the app's own `Projection`: a tool of the MCP
SDK's, named as the product names it, that sends its operation through the `Dispatcher` and answers a failure with
`ProblemView.From`, registered beside Levee's tools where the Host composes MCP
([Public MCP tools](../clients.md#public-mcp-tools)).

**Why:** `Levee.Mcp` names each operation's tool by one fixed rule, a projection of the catalog that moves with it; a
public tool name is a product's contract, kept as the catalog changes under it.
