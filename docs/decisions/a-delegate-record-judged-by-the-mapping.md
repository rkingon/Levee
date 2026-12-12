---
status: open
release: next
from: the maintainer
---

# A Host's delegate record judged by its mapping, at build

Open, slotted into [0.14.0](../roadmap.md#0140): the Host's start refuses third-party clients when its own assembly, or
the Composition it references, marks no `[SignedIn(Caller.Delegate)]` record
([its decision](third-party-clients-need-a-delegate-record.md)). It can't see the Host's mapping, so it refuses a Host
that makes its delegates in a mapping of its own, which works. The check moves to the build, as LEVEE178 judges a
guest's record, where both the declaration and the mapping are seen; the start keeps only what the build can't see.

**Why:** a refusal of an app that works is a wrong rule; LEVEE178 showed the shape for guests, and a delegate is the same
question.
