---
status: held
release: 0.9.0
from: the maintainer
---

# A unit on a list's numeric items

Held: `[property: Unit("USD")]` goes on a numeric member alone, and LEVEE104 (LEVEE119 for a declared event) refuses it on
a list ([a member's unit in the catalog](a-members-unit-in-the-catalog.md)). A list whose items carry a unit says so in
its `[Description]` until then. Slotted into [0.10.0](../roadmap.md#0100): the unit on an `IReadOnlyList<decimal>`,
published on its items in `catalog.json` and held by `levee diff` as a member's is.

**Why:** a member's unit was built for what a warehouse reads first, a number by itself; a list's items need the catalog
to say where on the member a unit sits, which waited for a consumer's list.
