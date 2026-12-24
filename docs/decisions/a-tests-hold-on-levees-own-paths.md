---
status: built
release: 0.22.0
from: a trial
---

# A test's hold on Levee's own paths: a grant store that fails, Levee's failures made, a job held before it runs

Built, in Levee.Testing: `AddLeveeGrantStoreFaults()` fails the grant store on a send's path (whether a token may be sent, or
its handoff to the wire), once (`FailNext`) or until disposed (`Fail`), for one scope; `LeveeRefusals` makes each of
`LeveeErrors`' codes as the kind Levee answers it as, the dispatcher's bug answer (`Internal`), and either thrown where no
result carries it (`Failed`); `AddLeveeJobBarrier()` holds the next run of one operation's job in one scope before its unit
of work opens, until the test releases it. The scaffold's `PipelineFixture` exposes the first and the last beside its wires
([What Levee holds, failed or held by a test](../testing.md#what-levee-holds-failed-or-held-by-a-test)). A send the grant
store fails is answered `store.unavailable`, the store's, apart from a vendor's `provider.unavailable`, as production's is
from 0.22.

**Why:** a consumer's tools couldn't test their unavailable path (a grant store that doesn't answer), its fakes couldn't hand
back some of Levee's failures without firing the real path (a nested write, to get its refusal), and a test of a reply
queued and not yet sent waited 40 seconds on a timer. Each is Levee's own path, so each hook is Levee's, kept in the one
package nothing that ships references.

Not taken:
- **A fault host-wide, or a decorator of the store:** the fixture's Host is every test's, and its classes run in parallel,
  so a fault is one scope's; and a decorator would hide the store from the Host's start check of its grants, so the store
  asks the hook itself.
- **`Error.Internal` public, or the dispatcher's codes forgeable in production:** a bug's answer is the dispatcher's alone;
  a test makes one through Levee.Testing, which LEVEE002 keeps out of what ships.
- **A barrier inside Oxbow's runner:** Oxbow is its own package; Levee's dispatcher holds the run where it's authorized, which
  covers a job's operation and its discard alike.
