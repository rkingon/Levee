---
status: built
release: 0.14.0
from: a trial
supersedes: guests-declared-with-no-record-to-sign-in-as
---

# Guests declared whose mapping can never make a guest, refused however the mapping is shared

Built: LEVEE178 judges a mapping by what it can hand back. A delegate the Host or a test writes that returns only what no
guest's could be (an `AnonymousPrincipal`, a person's record, `LeveeSignIn.Principal(user) as Member`, a fixture's
`Func<AnonymousPrincipal>`) makes no guest, and is judged as the generated mapping is where it's installed
(`MapLeveeOperations`, MCP's `Principal`) or reaches `LeveeSignIn.Principal`. What returns a value only widened is read
through to it; a user-defined conversion, a cast or a pattern to a guest's record, a principal read from anywhere else,
and a mapping of a Composition's or fixture's handed on still may make one, and aren't judged. A fixture's mapping read
and only discarded, asked about, or replaced before it's handed on maps nothing. `Guests(...)` called in a Composition
or a TestSupport fixture is judged in the Host or test that calls it: the generator publishes each member there that
declares guests, directly, through another of its own, or handing a setup on as a callback, and the refusal is at the
Host's call; one that declares them only on a branch, a flag its caller passes, is left to its caller.

**Why:** narrowing the rule by the mapping's declared types in 0.13.1 refused a working mapper (one returning a guest
through a user-defined conversion) and stopped refusing a case it caught (`LeveeSignIn.Principal(...) as Member`), by
dropping as no mapping at all a delegate that could make no guest. A mapping that makes no guest is still a mapping, and
what a delegate can return is read from the values it returns, never through a conversion the app wrote. A Composition
sees neither its Host's records nor its mapping, and the Host sees no Composition's body; what the Composition's build
publishes of its own members is what lets the Host's build see both.
