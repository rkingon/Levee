---
status: held
release: 0.12.0
from: a consumer
---

# A person signed in from the command line in development, once the Host runs Levee.Identity

Held: `dotnet levee token` prints Development's stand-in token, which only the Host's `AddLeveeDevelopment()` reads, and a
Host on Levee.Identity takes the provider's tokens alone. A command line signs a person in to it as any device does: the
Tool registers a device client (`LeveeIdentitySetup.DeviceClientAsync`), the command line asks `connect/device` for a code
(`LeveeDeviceSignIn`), and the person approves it at `/Identity/Account/Device` in the browser dev lists
([A device](../sign-in.md#a-device)). The platform's own work calls as its client, by client credentials
([Clients](../sign-in.md#clients)); a test sends the dispatcher its `[SignedIn]` record.

**Why:** a token Levee minted beside the provider would be a second issuer the Host trusts, past what the provider holds a
person to: the app's sign-in decision, a staff grant and its revocation, a session ended everywhere. The device grant
already signs a person in from a command line, through all of it, and runs in development as it does in production.
