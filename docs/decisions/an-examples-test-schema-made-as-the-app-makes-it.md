---
status: open
release: next
from: the maintainer
---

# An Examples test's schema made as the app makes it

Open, slotted into [0.15.0](../roadmap.md#0150): `AgentToolsTests` writes the Examples' schema by hand, so each table a release adds to the Examples fails it
until someone adds the table there too; three 0.14.0 changes did. Its database is made by the Examples' own
migrations, as every other test's is.

**Why:** a test that holds a second copy of the schema tests the copy.
