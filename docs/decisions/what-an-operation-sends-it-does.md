---
status: built
release: 0.0.1-alpha.4
from: an audit
---

# What an operation sends, it does

What an operation does is what it declares, with everything it sends: the dispatcher refuses, before the child's handler
runs, a child declaring an effect its sender doesn't, or one that may not run again sent from one that may. A check (an
access policy, an admission, an authorization asked alone) decides and doesn't act: LEVEE117 refuses one that holds the
dispatcher, `IJobs`, Oxbow's client, a provider client or a service lookup, directly or through the app's classes and
ports it holds.

**Why:** A read-only job dispatched an External child from its handler; the parent's retry ran the child's charge again,
since the runner consults only the queued operation. LEVEE117 sees as far as the build sees (at a composition root,
through the adapters only it sees), walking each constructed type once, by how it was reached, with no depth limit. The
runtime bound stays because the build can't see every edge (an interface that isn't a port, a framework type's members,
a hand-registered implementation, a port whose adapters no compiled root references): the dispatcher runs each check in
a holder of its own, so what it sends is held as a read's is, a job is enqueued only from the running handler, and a
task a check or a handler left running after it returned sends nothing. Oxbow's transaction accessor is held to the
running handler as `IJobs` is, so a check reaching `IOxbowClient` by a path the build can't see inserts nothing.
