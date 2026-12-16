---
bump: major
---

## Upgrading
- **A module of Levee's own left out fails the build:** a handler, process, helper, check, grant or adapter taking a port a
  module provides (`IWebhooks`, `IApiKeys`, `IRegisteredClients`, `IInboundDeliveries`, `IPlans`, `IInvitations`, `IStaff`)
  in a root that composes no module providing it is LEVEE235, naming the package to reference. An app that built with such
  a part and never called it references the package, or drops the part ([deploying](docs/deploying.md#from-016-to-017)).
- **Levee.ApiAccess replaces `IApiKeys` and `IRegisteredClients`,** as every module replaces its ports: a fake of either
  registered before `AddLeveeOperations` is the module's now; register it after ([deploying](docs/deploying.md#from-016-to-017)).
- **`LeveeTakesAttribute` is new:** written by the generator on every app assembly, never by hand (LEVEE020; [deploying](docs/deploying.md#from-016-to-017)).

## Levee
- **`IApiKeys` and `IRegisteredClients` without Levee.ApiAccess refuse each call with the reference that composes them,**
  as every module's port does, instead of a container's "Unable to resolve service".

## Levee.Analyzers
- **LEVEE235 covers what a module of Levee's own provides:** an invited join, a port taken where no module composed
  provides it, and a module's options (`o.Webhooks(...)`, `o.Events(...)`, `o.Invitations(...)`, `o.Staff()`) configured
  without its package, beside the compiler's CS1061.
- **LEVEE216:** a handler of a `Holders = Holders.Any` operation handing a credential it read from a row to a `[Port]`, to
  `ProviderCredential` or to `ICredentialHandover` fails the build; Levee refused that send as it ran.
- **LEVEE023 no longer says a key is put on a request it doesn't send** where the send didn't bind (CS0411).
