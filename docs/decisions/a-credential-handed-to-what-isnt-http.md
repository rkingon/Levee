---
status: built
release: 0.11.0
from: app-a
---

# A sealed credential handed to what isn't an HTTP send

Built: an adapter marked `[Adapter(TakesCredentials = true)]` takes `ICredentialHandover` and is handed a sealed credential
in a call of its own, the members it uses selected and judged first: in a process's long step by its row's key, read as the
step's caller in a short transaction of its own that has ended before the adapter uses it, and handed only to that step's
adapter while the step runs; in an `External` operation's handler, as that operation loaded it. Each is told to
`ICredentialOpenings` as that adapter's. The build holds who takes it (LEVEE152) and that nothing handed leaves the call
(LEVEE153), and a long step's result that carries it is refused before it's recorded
([Handed to what isn't HTTP](../connections.md#handed-to-what-isnt-http)).

**Why:** a credential opened only as a typed provider client sent it, so an app whose credential goes to a CLI it runs, a
socket it holds or a machine it starts wrote a reader that opens any connection for anything, which is the hole sealing
closes.
