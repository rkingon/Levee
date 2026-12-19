---
status: built
release: 0.16.0
from: a trial
---

# A person signed in from a command line, in an app with no web

Built: an app with no web signs a person in from a command line as any device does, with nothing of a web's. The Tool makes
the person (`LeveeIdentitySetup.PersonAsync`, [a person made by the Tool](a-person-made-by-the-tool.md)) and registers a
device client (`DeviceClientAsync`); the command line asks the Host for a code (`LeveeDeviceSignIn`), and the person
approves it at the Host's own device page, signing in there by the method the Host declares
([A device](../sign-in.md#a-device)). Under `dotnet levee dev`, a code the app's delivery sends is captured and read in
dev's inbox where its send is declared a delivery with its capture registered, and an external scheme signs in at dev's
own provider ([Inbox](../dev.md#inbox), [Sign in](../dev.md#sign-in)), so no mail or account outside the machine is
needed unless the app sends for real (`--real`). A Host that declares no method at all signs no person in, and is
[declined](a-host-that-declares-no-sign-in-method.md).

**Why:** a trial's app had no web, and with no page to sign in from it fell back to a server client from the Tool standing
in for a person. A person signs in on the provider's pages whatever client asked, and a device's is the one a command line
is, so what was missing was a person to sign in as and a way to read their code in development, both built by 0.16.0.
