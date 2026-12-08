---
status: open
release: next
from: a trial
---

# A connection's source in an app made without a Composition project

Open, slotted into [0.12.0](../roadmap.md#0120): [From a connection](../inbound.md#from-a-connection) says its
registration is Composition's, and LEVEE013's fix, refusing a Domain type in the Host's wiring, says how to add a
Composition project to an app `new` made without one.

**Why:** `ConnectFrom` always names the Domain root the connection is kept in, so registering a connection's source
always needs a Composition project. [The roles](../shape.md#roles) call Composition optional, the Host being the root
without one, and nothing adds one after `new`, so the build's refusal leads nowhere an app can follow.
