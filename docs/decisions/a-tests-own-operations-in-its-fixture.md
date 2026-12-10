---
status: built
release: 0.12.1
from: a trial
---

# Where a fixture adds a test's own operations

Built as documentation: a Test project's own operations are added in the fixture's `ConfigureTestServices` with the
generated `services.AddLeveeTestOperations()`, on top of the Host's catalog, and the Host's catalog never lists them
([Testing](../testing.md#you-write), compiled in the docs' fixture).

**Why:** the trial's fixture got there by guessing from one sentence on the operations page.
