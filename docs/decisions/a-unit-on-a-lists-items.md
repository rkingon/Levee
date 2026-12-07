---
status: built
release: 0.10.0
from: the maintainer
---

# A unit on a list's numeric items

Built: `[property: Unit("USD")]` on a list of numbers (an array but `byte[]`, a list or a set; its items nullable or not;
a value object written as a number among them) counts its items. The catalog publishes it on the member as a number's
(`{"name": "amounts", "type": "list<decimal>", "unit": "USD"}`): the member's type says where the numbers are, and a
list isn't one, so the unit is each non-null item's. `dotnet levee diff` holds it at the items, `amounts[]`, as a
member's: said where none was strands no one; changed or no longer said is breaking. A list of lists and a map's values
are still refused (LEVEE104, LEVEE119 for a declared event): no consumer has one, and each needs the catalog to say which
level a unit counts. Held in 0.9.0 until a consumer's list.

**Why:** a member's unit was built for what a warehouse reads first, a number by itself; a list of numbers is read the
same way, item by item, and its type already says where the numbers are, so the catalog needs no new place to say it.
