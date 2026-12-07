---
status: built
release: 0.8.0
from: the maintainer
---

# The repository's sample apps among its test suites

Built: the apps Levee's own tests run against live under `tests/Fixtures`: the sample consumer in five roles
(`tests/Fixtures/Sample`), the sample web and its contracts, and the identity stand-in. `tests/` holds the suites; the
brief, the guides and `AGENTS.md` point an agent at `tests/Fixtures/Sample`.

**Why:** beside the suites, an app read like one more of them, and an agent sent to read a whole consumer had to tell
which directories were apps. A directory of its own says what they are; names and namespaces stay, so nothing an app
reads changes.
