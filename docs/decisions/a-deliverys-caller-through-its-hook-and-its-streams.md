---
status: built
release: 0.9.0
from: an audit
---

# A delivery's caller held through its hook itself and each item of a stream its handlers open

Built: what a delivery's hook sends itself is held as its handlers' sends are. While `DeliverAsync` runs, a send made
outside any handler (a Composition service the hook calls, dispatching as its own) as anyone but the delivery's caller is
refused before it runs, a bug thrown as `SentAsAnother` names it. Each item of a stream a delivery's handler opens runs
as the stream's caller, the delivery's: a send from it as another principal, in the same scope or not, is refused the
same way, and one as the caller is held to the delivery's binding, `scope.violation` outside it.

**Why:** both were open to every binding, a tenant's included, and were before the platform's; held apart from the
release that added it rather than riding it.
