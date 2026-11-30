---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# A button on each row of a live list, with no example to adapt

Built: `dotnet levee generate action <Name> --on <Page> --operation <Op>` writes a button on each row of a live page
`generate live` wrote: a post fragment sending the operation as the page's caller, its input filled from the page's
route, the row and `--set`, answering the list read again; the `<HxButton>` at the end of each row; and a test of the
send, the push and a stale version against the stubbed platform. `generate live`'s test also has a value of every member
type the contract language allows, where a `uint` version was written `null`.

**Why:** a trial named a per-row status button its hardest part: four things held at once (the version the reader saw,
the post's answer, the change it signals, the list the stream pushes), with no generated example.

**The answer is the list, the same render the stream pushes.** The button's region is the list's, so the post answers
the list read again as the page's caller, and the push that follows the write renders the same fragment: whichever lands
first, the two agree. The button's URL carries the row's version, so each push renders it with the version the row has
now.

**A stale version answers the list, 422, saying why.** The platform's `store.stale` is a 409, which htmx leaves
unswapped for `<levee-failure>` to show, leaving the row the reader saw stale. Answered as a refusal instead, the region
morphs in the row as it is now with the reason above it, which is what the reader needs to try again. Any other failure
stays the page's failure.

**What a row can't fill is refused.** A member neither the page's route, the row nor `--set` gives (and with no
default), a row value no URL carries, and a versioned operation whose row has no version are refused naming the member,
with the `Fix:`: a button whose operation takes what the reader types is a form.

**A fixture it can't make is a method, not a refusal.** A value object held to a pattern, or a type the tool can't see,
has no sample the tool can know passes its converter. Refusing would leave the page unwritten for a valid contract, so
the test's fixture calls a method named for the member, throwing with its name until it's written, and the command says
so.
