---
status: built
release: 0.13.1
from: a trial
---

# Guests declared with no record for their tokens to become

Superseded by [Guests declared whose mapping can never make a guest, refused however the mapping is
shared](guests-mapped-to-no-record-refused-whatever-the-fixture.md): since 0.14.0 LEVEE178 judges a mapping by what it
can hand back, wherever it's written.

Built: LEVEE178. A Host, or a test that composes one, that declares guests (`o.SignIn.Guests(...)`) is refused at build
when the app maps its tokens by its `[SignedIn]` records, its own or its Composition's, and none is a guest's. Its Fix is
the guest's record, beside the others in the assembly that marks them; where an `IGuestPrincipal` record is there unmarked,
the message names it and the Fix is its mark. A guest's principal the Host makes in a mapping of its own, an unmarked one
in the Composition where the Host's mapping is the app's own (or is composed outside it), and an app that marks no record
at all, aren't judged.

The reverse isn't refused: a guest's record with guests not declared is an app that turned them off, a legitimate choice. A
token issued before still maps through the record until it lapses, its refresh refused once the guest isn't live, and the
provider starts no more; a web that asks it for one is answered `guest.refused`, logged, on its own server.

**Why:** the app built and started, the provider issued a guest its tokens, and the mapping, with no record of that kind,
made each one no one: every call a guest made was 401. A guest's record that lost its mark did the same, and wasn't refused
at first, since a record in the Composition might be made by code there the Host's build can't see; the Host's own
mapping says whether anything but the generated one could. The build is where both are seen, the `Guests(...)` call in the
Host and the records in it or the Composition it references; the Host's start knows guests are declared but not which
mapping reads the tokens, so it would refuse a Host that maps its guests itself. A Composition that declares guests is
left alone, since it sees neither its Host's records nor its mapping.
