---
status: built
release: 0.14.0
from: the maintainer
---

# A module of the app's own: its operations, tables, grants, checks and shape, composed as one

Built ([A module](../modules.md)): a part of an app (billing, onboarding, a tenant's settings) built as a module of its
own projects, composed into the app by one reference, keeping every guarantee Levee gives the app's own code, so what
Levee doesn't first-party an app builds without waiting for it.

What already held: a Composition composes operations from several Contracts and Application projects into one catalog,
and `AddLeveePart` adds a part beside it; Levee's rules judge a module's projects as they do the app's, each project
under its role (LEVEE001), and a module's four projects (Contracts, Domain, Application, Adapters) build with no rule
refusing the shape; its ports and adapters bind as any app's; an `IAdmission` of the module's is asked beside the app's,
in registration order until one refuses; access words several Contracts projects share are described once (LEVEE154).

What a trial building a module of its own app (a tenant's single sign-on) ran into, each now built:
- **Its tables:** a module's Adapters declare its model, `[ModuleModel] internal static void Map(ModelBuilder)`, its
  isolation `HasScopeIsolation` on the mapping (LEVEE185); the Adapter project declaring the app's context references
  them, and its context calls the generated `modelBuilder.MapModules()`, written in that project from its first day, so
  `dotnet levee new`'s context already calls it and a first module takes no edit to it. The Host's model, the Tool's,
  `dotnet ef`'s and `HoldAggregates`' are the same model, and the app's migration installs the isolation, which the
  Host's start holds it to; a context that doesn't map a module its project references, or a composition root whose
  context doesn't, fails the build (LEVEE186). Its repositories take `DbContext`, the operation's own context
  ([A module's tables](../postgres.md#a-modules-tables)).
- **A web sending its operations:** a web referencing several Contracts projects gets a catalog generated over all of
  them, `LeveeWebCatalog.Catalog`, its client sending each; one Contracts' catalog given there fails the build
  (LEVEE188) ([A module's operations](../web.md#a-modules-operations)).
- **Its Host-side part:** a project of its own role, `HostPart`: its pages, callbacks, endpoints and middleware, on
  ASP.NET Core, seeing Kernel and Contracts alone, so it reaches the module through the `Dispatcher`. A Host alone
  references it: a Composition, a Tool or a web referencing it fails the build (LEVEE002), so neither carries what only a
  Host may. The Host maps it with one of its `Map…` extensions on `IEndpointRouteBuilder`, or fails the build (LEVEE196),
  and composes the module whose operations it sends, or fails the build (LEVEE198),
  handing it the caller delegate it gives `MapLeveeOperations`: a Host part makes no principal of its own, nor binds one
  from a request (LEVEE021),
  and the delegate is judged by what it can return as the Host's own are (LEVEE178, LEVEE180), as is a sign-in it
  declares in a setup of its own ([Its Host part](../modules.md#its-host-part)).
- **Its access policy's grants:** an `IAccessGrants` in the module's Application, for the access words its operations
  alone declare, asked before the app's policy, which reads its answer as `AccessRequest.ModuleGranted` and still
  decides; at start, a grant for a word handled outside its assembly, two for one word or one for a word no operation
  declares is refused ([A module's grants](../security.md#a-modules-grants)).
- **Its start checks:** `IStartCheck`, answering a `StartProblem` (what's wrong, and the fix) for each problem, run as
  the Host starts beside Levee's, every problem in one refusal said as Levee's are
  ([A start check of the app's own](../deploying.md#a-start-check-of-the-apps-own)).
- **Its shape for agents:** `[Brief]` is public, and `dotnet levee brief` in an app lists the `[Brief]`s of every
  project and package its Hosts build with beside Levee's, under the same needs
  ([The brief](../quickstart.md#the-brief)).
- **The call that composes it:** the reference. Each of its projects' registration is generated, and registers its
  handlers, adapters, grants (an Application's) and start checks (an Application's or Adapter's) as the app's own are,
  once however many roots run it, one it can't name refused (LEVEE197); the app's composition root runs every registration it references. So composing a
  module is one `<ProjectReference>` to its Adapters, the same in every app: from the project declaring the app's
  context where it has tables, else from the composition root; and its Host part's reference and mapping in the Host. A
  call the module shipped would do nothing that reference doesn't, and could only be forgotten. A module's `IAdmission`
  is still registered by the app's root, as the app's are: the order they're asked in is the app's.

Each rule the trial ran into (LEVEE002, 012, 014, 018, 020) refuses what it should on its own; each contract above is one
those rules then accept, not an exception to them. A module's sign-in needs seams of Levee.Identity's own, decided apart:
[schemes an app supplies as it runs](an-apps-external-schemes-supplied-as-it-runs.md), [an address routed to its sign-in
method](an-address-routed-to-its-sign-in-method.md) and [a first sign-in by a login the app
provisions](a-first-sign-in-by-a-login-the-app-provisions.md).

Not yet: a module in a package of its own repository (third parties, Levee's own deeper areas such as a tenant's
settings or single sign-on a tenant brings). It needs what this decision built plus a contract stable across Levee's
versions, so it waits for modules of the app's own to show what that contract is.

**Why:** where Levee didn't reach, a consumer waited for a release (verified addresses, a sign-in hint, a Tool's
persona), or wrote around it. A module built from Levee's own primitives holds Levee's guarantees, so the way not to get
stuck is a module's conventional shape, not a hook into the pipeline that every guarantee would have to trust.
