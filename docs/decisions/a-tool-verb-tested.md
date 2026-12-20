---
status: built
release: 0.20.0
from: a trial
---

# A Tool's verb, tested

Built: a verb of the Tool's (`first-member`) is tested by running the Tool's own code in process, from a pipeline test
that references the Tool, on the test's database ([Testing](../testing.md#a-tools-verb-tested)). LEVEE017 says what the
roles hold: nothing that ships references a Tool, and a pipeline test may, to run its verbs in process (a browser test and
TestSupport may too, LEVEE002).

**Why:** the roles already let a test reference a Tool, and the docs' own test did, while LEVEE017's message said nothing
references one: a rule's message that contradicts the build breaks "the build is the instructions". Calling the Tool's owner
work directly exercises the verb, and every deploy step before it, with no process started for it; how the Tool's
`Program.cs` reads its arguments and settings is a test of its own where an app wants one.
