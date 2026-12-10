---
bump: minor
---

## Levee
- **A number's `[Unit]` in every JSON schema:** `GET /ops`, the OpenAPI document and each MCP tool's input carry it where
  the number is, as `"x-levee-unit": "USD"` (a member, a list's `items`, a value object's schema wherever it's carried),
  as `catalog.json` does ([its decision](docs/decisions/a-unit-in-json-schema-openapi-and-mcp.md)).
- **A list or a map of value objects shows each as its wire's scalar** in those schemas, where it said nothing of them.
