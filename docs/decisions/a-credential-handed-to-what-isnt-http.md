---
status: open
release: next
from: app-a
---

# A sealed credential handed to what isn't an HTTP send

Open, slotted into [0.11.0](../roadmap.md#0110): a sealed credential opened into an adapter marked for it (a process's
environment, a socket's handshake, a machine's grant), from an `External` operation or a step that runs for minutes,
told to `ICredentialOpenings`, and never answered to the app's code.

**Why:** a credential opens only as a typed provider client sends it ([where it's opened](../connections.md#where-its-opened)),
so an app whose credential goes to a CLI it runs, a socket it holds or a machine it starts writes a reader that opens any
connection for anything, which is the hole sealing closes.
