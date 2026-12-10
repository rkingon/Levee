---
status: built
release: 0.12.0
from: the maintainer
---

# A number's unit in JSON Schema, OpenAPI and MCP, not only the catalog

Built: every JSON schema Levee publishes (`GET /ops`, the OpenAPI document, an MCP tool's input) carries a number's
`[Unit]` where the number is, as `"x-levee-unit": "USD"`: on a member, on a list's `items`, on a value object's schema
wherever it's carried, an operation's result included. A value object's own unit is what it's counted in, so it's
published over a member's that disagrees (which the build refuses in a contract; a type only a route reads isn't the
build's), and a unit that names nothing publishes nothing. A list or a map of value objects now shows each as its wire's
scalar, where its schema said nothing of them.

**Why:** a client, an agent or a warehouse reading a schema reads the number, and the unit was the catalog's alone
([a unit on a value object's type](a-unit-on-a-value-objects-type.md)), so whoever read a projection read dollars and cents
alike. The key is Levee's own annotation, as the OpenAPI document's `x-levee-*` are: JSON Schema has no unit, and a bare
keyword is one a strict reader may refuse.
