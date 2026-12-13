---
bump: minor
---

## Levee.Analyzers
- **A module's Host part, `<LeveeRole>HostPart</LeveeRole>`:** its pages, callbacks, endpoints and middleware, on ASP.NET
  Core, seeing Kernel and Contracts alone. A Host alone references it: a Composition, a Tool, a Projection or a web
  referencing it fails the build (LEVEE002), as does one referencing anything but Kernel and Contracts, or Levee.Http.
  It makes no principal, holds none, and binds none from a request as an endpoint's, a controller action's or a Razor
  Page handler's parameter (its own or one it inherits), alone or in a collection (a class deriving from `List<T>` too):
  its mapping takes the caller as a delegate the Host supplies, as `MapLeveeOperations` does (LEVEE021), and that
  delegate, and a sign-in its setup declares, are judged at the Host by what they can return (LEVEE178, LEVEE180).
- **LEVEE196:** a Host that references a Host part calls one of its mappings, a public `Map…` extension on
  `IEndpointRouteBuilder` (or `IApplicationBuilder`); registering its services or calling another of its helpers isn't
  mapping it.
- **LEVEE197:** a grant or start check its project's registration can't name (private to its type, file-local, generic)
  or compose (a struct) is refused, rather than never asked.
- **LEVEE198:** a Host referencing a Host part composes the module it sends: every public operation of each Contracts
  project the part sends is served where the Host composes.
- **A module is composed by one reference:** each project's generated registration now registers an Application's
  `IAccessGrants` and an Application's or Adapter's `IStartCheck`s, as it does its handlers and adapters, once however
  many roots run it. A grant or check there is registered by nothing else.
- **`MapModules()` is generated in every project declaring the app's context**, none before its first module, so the
  context calls it from the start.

## Levee.Cli
- **`dotnet levee new`'s context calls `modelBuilder.MapModules()`:** a first module's reference takes no edit to it.

## Docs
- **[A module](docs/modules.md):** a part of the app built apart, its projects composed by one reference, its Host part
  mapped by the Host, linking each of its parts' pages.
