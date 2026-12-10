---
status: built
release: 0.10.0
from: a consumer
---

# A unit on a value object's type

Built: `[Unit("cent")]` on a value object written as a number (`[ValueObject(typeof(long))]`) counts it wherever a
contract carries it: a member, a list's items, an operation's result, a declared event, what a process keeps. The catalog
publishes it once, on the type, beside its scalar (`"kind": "value", "wire": "long", "format": null, "pattern": null,
"unit": "cent"`), so a reader takes a number's unit from its member, else from its value object's type, as it takes its
scalar. A member's `[property: Unit]` on a value object that says none counts it there; one that disagrees with its type's
is refused (LEVEE104, LEVEE119 for a declared event), and one that agrees isn't published again. So one unit is said
per number, and moving it from the members to their type changes nothing `dotnet levee diff` holds. The diff holds the
type's unit at every number it counts: said where none was strands no one; changed or no longer said is breaking, at
each member and result that carries the type, with its fix naming where the unit was said. A `[Unit]` on a value object
written as anything but a number, on a record's type, or naming nothing is refused.

A value whose unit varies from one to the next (an amount in its own currency) has no unit of its type: it's data, a
record of the amount and its currency, `record Amount(decimal Value, string Currency)`, as
[Value objects](../value-objects.md#where-it-lives) says of a value with members of its own.

The unit is the catalog's: no JSON schema (`GET /ops`, OpenAPI, an MCP tool) carries it (since 0.12.0 each does,
[a unit in JSON Schema, OpenAPI and MCP](a-unit-in-json-schema-openapi-and-mcp.md)), and the build holds it, not the
host's start, which reads no unit. A `dotnet levee` from before this release refuses a catalog with a value object's
unit, as one from before 0.9.0 refused a member's: the tool is pinned with the packages in the app's manifest.

**Why:** an app's amounts are value objects (`Money`, `Rate`) more often than bare numbers, and every member carrying one
would otherwise repeat its unit, a copy per member that drifts from the next. The type is where the unit is decided, so
it's said there, and the catalog says it once, as it says the type's scalar and pattern once.
