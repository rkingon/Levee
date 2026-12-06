---
status: built
release: 0.8.0
from: the maintainer
---

# What the catalog declares, a test asserts

Built: a Test project that references Levee.Testing fails the build naming each declared outcome no test asserts
(LEVEE127): each operation the projects it references declare and handle, internal ones too, sent through the dispatcher;
each code an operation declares asserted on that operation's send with `Outcomes.Failed`; each status a vendor action
reads its answer by answered on that vendor's wire. It's read from what a test method runs, never from a label, and a code
asserted on a result no send in the test answered counts for nothing and is refused (LEVEE128). A Test project beside the
app's own sets `<LeveeSecondaryTests>true</LeveeSecondaryTests>` and is held to nothing. A Host's catalog records what
every Test project asserts, a secondary one's too, and `levee diff` fails when an outcome a test asserted, still declared,
is asserted by none.

**Why:** strictness holds an operation's shape, and nothing held what it does once an agent deleted the test that showed
it. What must be tested follows from what's declared, so the declaration is what the build holds the tests to; a test
project deleted whole fires nothing in a build of its own, so the catalog, reviewed as the contract is, is the guarantee.
Coverage is per operation and per code, so one test can't stand in for fifty; an app that splits its unit and pipeline
tests holds only the pipeline's project to it, and the catalog unions both.
