---
status: built
release: 0.15.0
from: the maintainer
---

# An Examples test's schema made as the app makes it

Built: `AgentToolsTests` runs against the schema the Examples' migrations create, started from the options
`PipelineFixture` starts with (`PipelineFixture.Migrated`: Levee's schema left to the app's first migration, the
migrations run as the owner), with no table of its own. It keeps its own composition and its agent's policy, and connects
as the app's role.

**Why:** a test that holds a second copy of the schema tests the copy.
