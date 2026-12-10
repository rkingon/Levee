---
status: built
release: 0.12.0
from: a trial
---

# A connection's source in an app made without a Composition project

Built: LEVEE013's fix says where the wiring goes: into the Composition project the Host references, or, for an app `new`
made without one, the Composition project to add (its role, its references, its `InternalsVisibleTo`, the registration
moved out of `Program.cs`, the Host referencing it), as `dotnet levee new --composition` writes it; the rule's section has
the steps. [From a connection](../inbound.md#from-a-connection) says the registration is Composition's and links them.

**Why:** `ConnectFrom` always names the Domain root the connection is kept in, so registering a connection's source
always needs a Composition project. [The roles](../shape.md#roles) call Composition optional, the Host being the root
without one, and nothing adds one after `new`, so the build's refusal led nowhere an app could follow.
