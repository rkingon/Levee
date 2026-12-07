---
status: built
release: 0.9.0
from: the maintainer
---

# A member's unit in the catalog

Built: `[property: Unit("USD")]` on a contract record's numeric member (an integer, a decimal or a floating point,
nullable or not), published on the member in `catalog.json` (`"unit": "USD"`), for an operation's input and result and a
declared event alike. `dotnet levee diff` holds it as it holds the member's type: a unit said where none was strands no
one; one changed or no longer said is breaking. A unit that names nothing, or one on what isn't a number, is refused at
build (LEVEE104, LEVEE119 for a declared event). The vocabulary is the app's; a unit on a list's items is
[held](a-unit-on-a-lists-items.md).

**Why:** A warehouse reads a value by its unit, and a description isn't data: dollars and cents, months and days, a rate
as a fraction or a percent read alike as numbers, so a report built on one silently reads the other once it changes.
