---
status: built
release: 0.14.0
from: the maintainer
supersedes: third-party-clients-need-a-delegate-record
---

# A Host's delegate record judged by its mapping, at build

Built: LEVEE180. A Host, or a test that composes one, that takes third-party clients (`o.ThirdPartyClients()`, its own or
a Composition's setup it calls) is refused at build where the app maps its tokens by its `[SignedIn]` records and its
mapping can make no delegate's: judged as LEVEE178 judges guests. Its Fix is the record's shape, beside the others; an
`IDelegatePrincipal` left unmarked is named, its Fix the mark. A delegate the Host makes in a mapping of its own, a mapping
that may make one where the build can't see, and an app that marks no record at all, aren't judged. The start no longer
refuses it, and keeps what only a running Host knows: its issuer, where client documents come from, the partition's
naming read, the words a resource offers.

**Why:** the start can't see the Host's mapping, so it refused a Host that makes its delegates in a mapping of its own,
which works; a refusal of an app that works is a wrong rule. The build sees the declaration, the records and the mapping
together, and a delegate is the same question LEVEE178 answers for a guest.
