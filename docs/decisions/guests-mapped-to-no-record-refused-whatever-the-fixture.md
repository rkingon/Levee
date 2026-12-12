---
status: open
release: next
from: a trial
---

# Guests declared whose mapping can never make a guest, refused however the mapping is shared

Open, slotted into [0.14.0](../roadmap.md#0140): LEVEE178 refuses `Guests(...)` where the app maps its tokens by its
`[SignedIn]` records and none is a guest's, and leaves alone any mapping the app writes itself, since the build can't
see what that mapping returns. A shared mapping it can't see into still lets a broken app build: a TestSupport or
Composition delegate that can only answer an anonymous principal, a test that reads a fixture's delegate property and
maps by the generated mapping alone, `Guests(...)` called from a Composition. The rule is judged by what the mapping can
return, so it refuses those and still leaves a mapping that can make a guest (by a conversion, a pattern, a factory) alone.

**Why:** narrowing the rule by the mapping's declared types in 0.13.1 refused a working mapper (one returning a guest
through a user-defined conversion) and stopped refusing a case it caught (`LeveeSignIn.Principal(...) as Member`), so
0.13.1 shipped the scope it could hold: a TestSupport project read as a Composition is
([its decision](guests-declared-with-no-record-to-sign-in-as.md)).
