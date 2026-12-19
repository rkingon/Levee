---
status: built
release: next
from: a trial
---

# A Tool's verb, tested

Built: a verb of the Tool's (`first-member`) is tested by running the Tool's own code in process, from a pipeline test
that references the Tool, on the test's database ([Testing](../testing.md#a-tools-verb-tested)). LEVEE017 says what the
roles hold: nothing that ships references a Tool, and a pipeline test may, to run its verbs in process (a browser test and
TestSupport may too).

**Why:** the roles already let a test reference a Tool, and the docs' own test did, while LEVEE017's message said nothing
references one: a rule's message that contradicts the build breaks "the build is the instructions". Running the Tool as a
process from a test proves nothing more, costs a build and a process per verb, and can't share the test's database setup.
