---
status: open
release: next
from: the maintainer
---

# An Examples test's schema made as the app makes it

Open, slotted into [0.15.0](../roadmap.md#0150): `AgentToolsTests` keeps its own table definitions, and three 0.14.0 changes had to update that copy. It runs against the schema the Examples' migrations create, as `PipelineFixture` does.

**Why:** a test that holds a second copy of the schema tests the copy.
