# A module

## Levee decides

A part of the app built apart (billing, onboarding, a tenant's single sign-on) is a module: projects of the roles the
app's own are, held to the same rules, composed by one reference, so what Levee doesn't first-party an app builds
without waiting for it and without a hook every guarantee would have to trust. What only a Host may serve (its pages,
the callbacks a provider comes back to) is its Host part, which the Host alone references and maps.

## You write

The module's projects, each in its role, named for the module:

```text
src/<YourApp>.Onboarding.Contracts/      Contracts    its operations and their views
src/<YourApp>.Onboarding.Domain/         Domain       its aggregates
src/<YourApp>.Onboarding.Application/    Application  its handlers, ports, grants
src/<YourApp>.Onboarding.Adapters/       Adapter      its repositories, its model, its start checks
src/<YourApp>.Onboarding.Host/           HostPart     its pages, callbacks, endpoints, middleware
```

One reference composes it: its operations, handlers, adapters, grants, start checks and model, through the
registration generated in each of its projects, as the app's own are. From the Adapter project declaring the app's
context where the module has tables, which its context maps with the `MapModules()` it already calls
([LEVEE186](rules.md#levee186-a-modules-model-is-mapped-by-the-apps-context)); else from the composition root (the
Composition, or the Host where the app has none):

```xml
<ProjectReference Include="../<YourApp>.Onboarding.Adapters/<YourApp>.Onboarding.Adapters.csproj" />
```

Its Host part sees Kernel and Contracts alone, on ASP.NET Core, and maps what it serves with the caller the Host makes
every request's, sending through the `Dispatcher`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <LeveeRole>HostPart</LeveeRole>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <PackageReference Include="Levee.AspNetCore" />
    <ProjectReference Include="../<YourApp>.Onboarding.Contracts/<YourApp>.Onboarding.Contracts.csproj" />
  </ItemGroup>
</Project>
```

<!-- snippet: host-part-mapping -->
```csharp
// The module's own routes, each request's caller as the Host makes every request's: a credential it refuses is a 401.
public static IEndpointRouteBuilder MapOnboarding(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller)
{
    var onboarding = endpoints.MapLeveeApi("/onboarding", caller);
    // Where a tenant's first sign-in lands: its checklist started.
    onboarding.MapPost("/{tenant}/checklists/{id:guid}", (string tenant, Guid id) => new StartChecklist(id, tenant, "Invite the team"));
    onboarding.MapGet("/{tenant}/checklists/{id:guid}", (string tenant, Guid id) => new ChecklistOf(id, tenant));
    return endpoints;
}
```
<!-- end-snippet -->

The Host references it, and maps it beside its other surfaces, with the delegate it gives `MapLeveeOperations`:

<!-- snippet: host-part-map -->
```csharp
app.MapOnboarding(http => LeveeSignIn.Principal(http.User)); // a module's Host part, its callers made as every request's
```
<!-- end-snippet -->

What other code uses carries its shape for agents, as the app's own does: `[Brief]` on the type, which
`dotnet levee brief` in the app lists beside Levee's:

<!-- snippet: brief-of-the-app -->
```csharp
// What an agent working in the app reads in `dotnet levee brief`, beside Levee's shapes: the app's own shape for a need.
[Brief("Billing a tenant for what's due",
    Shape = "Send IssueDueBills(tenant) as a member, on a schedule or a button: it queues one job per due bill, each issuing it once; never issue a bill from a handler of your own.",
    Index = "`IssueDueBills` sent as a member",
    Doc = "docs/aggregates.md#A rule across rows, without a row lock")]
[Operation("bills.issue_due", "member", Summary = "Queues a job to issue each bill that's due.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueDueBills(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

**Held:** each project is judged in its role
([LEVEE001](rules.md#levee001-every-levee-project-declares-its-role),
[LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)); its model is mapped by the app's context
([LEVEE186](rules.md#levee186-a-modules-model-is-mapped-by-the-apps-context)); a Host part the Host references is mapped
([LEVEE196](rules.md#levee196-a-host-maps-each-host-part-it-references)), its module composed
([LEVEE198](rules.md#levee198-a-host-parts-module-is-composed)), and it makes no caller of its own
([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)). **You decide:** the module's
name and projects, its Host part's routes, and the needs its `[Brief]` names.

## Its parts

Each of what a module brings is the app's own shape, documented where the app's is:

- **Its tables:** in the app's one context, its model declared in its Adapters, its isolation installed by the app's
  migration ([A module's tables](postgres.md#a-modules-tables)). An app still as the scaffold wrote it has no migration,
  no `dotnet ef` and no design-time factory: it sets up all three first, its first migration calling `AddLeveeSchema()`
  ([Migrations](postgres.md#migrations)).
- **Who may run its operations:** an `IAccessGrants` in its Application, for the access words its operations alone
  declare, which the app's policy accepts with one arm ([A module's grants](security.md#a-modules-grants)).
- **Refusing a Host composed without what it needs:** an `IStartCheck` in its Application or Adapters
  ([A start check of the app's own](deploying.md#a-start-check-of-the-apps-own)).
- **A check that needs the database, in the operation's transaction:** an `IAdmission`, registered by the app's
  composition root as the app's own are, since where it's asked among them is the app's to order
  ([LEVEE117](rules.md#levee117-a-check-decides-it-doesnt-act)).
- **A web sending its operations:** a web referencing its Contracts beside the app's sends both, through the catalog
  generated in the web ([A module's operations](web.md#a-modules-operations)).
- **Its shape for agents:** `[Brief]` on what other code uses, which `dotnet levee brief` lists beside Levee's in the
  app ([The brief](quickstart.md#the-brief)).

## Its Host part

A Host part is a library a Host maps: pages, the callbacks a provider or a browser comes back to, endpoints and
middleware, whatever a Host may serve. Seeing only Kernel and Contracts, it reaches the module only through the
`Dispatcher`; a Composition, a Tool or a web referencing it fails the build, so neither carries what only a Host may.
Its mapping is a `Map…` extension on `IEndpointRouteBuilder`, named as ASP.NET's and Levee's are, taking the caller as
the Host supplies it: who a request is stays the Host's one mapping, judged by what it can return (LEVEE178,
LEVEE180), whichever surface it's handed to; its routes, mapped with `MapLeveeApi(prefix, caller)`, answer a credential
the Host refuses 401 before anything is sent. It may not reference `Levee.Http`: a vendor the module calls is its
Adapters', behind a port, which holds a raw `HttpClient` no more than a Host's code is.

## What holds it

- **Its projects are judged as the app's**, each in its role ([LEVEE001](rules.md#levee001-every-levee-project-declares-its-role),
  [LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)): a Host part references Kernel and Contracts alone,
  and only a Host references it.
- **Its model is mapped by the app's context** ([LEVEE185](rules.md#levee185-a-modules-model-is-its-adapters-to-declare),
  [LEVEE186](rules.md#levee186-a-modules-model-is-mapped-by-the-apps-context)).
- **Its Host part is mapped** where it's referenced ([LEVEE196](rules.md#levee196-a-host-maps-each-host-part-it-references)),
  its module composed where the Host composes ([LEVEE198](rules.md#levee198-a-host-parts-module-is-composed)),
  and it makes no caller of its own, nor binds one from a request ([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)).
- **Its grants and checks are ones its registration can name** ([LEVEE197](rules.md#levee197-a-grant-or-start-check-its-registration-can-name)).
- **Its grants answer its own words alone**, refused at start otherwise
  ([startup checks](reference/startup-checks.md#security)).
- **A web reaching it sends every catalog it references** ([LEVEE188](rules.md#levee188-a-webs-client-sends-every-contracts-catalog-it-references)).

## Your choice

None, on purpose: a module is the app's own projects, composed as the app's are, so there's no hook for it to trust.
What it decides is the app's to decide too: its policy still answers every call, after the module's grant. A module in
a package of its own repository (a third party's) isn't one yet: it waits for a contract stable across Levee's versions
([A module of the app's own](decisions/a-module-of-the-apps-own.md)).

## Not here

None yet.
