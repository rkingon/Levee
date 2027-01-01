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
  migration ([A module's tables](postgres.md#a-modules-tables)). The scaffold ships `dotnet ef`, the design-time factory
  and a first migration calling `AddLeveeSchema()`; an app scaffolded before 0.17.1 sets up all three first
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

## A module of Levee's own

Levee's own features come as modules too: a package of Levee's (its schema, its services, its options) composed into the
app by the same one reference, so an app gets a feature's tables and services only where it composes it: API access
([API keys](sign-in.md#api-keys)), product events' drains ([Drains](events.md#drains)), sign-in
([Sign-in](sign-in.md#you-write)), a vendor's deliveries ([A vendor's deliveries](inbound.md#you-write)), invitations by
address ([An invitation by address](security.md#an-invitation-by-address)), plans, flags and settings per tenant
([Plans](plans.md)), and outbound webhooks ([Outbound webhooks](webhooks.md)). Each, and the Host side of each that has
one, with what a Host calls of it, as their packages declare them:

<!-- generated: modules -->
| Module | Its schema | Its Host side | Activated with | Mapped with |
|---|---|---|---|---|
| `Levee.Admin` | none | · | · | · |
| `Levee.ApiAccess` | 5 | `Levee.ApiAccess.Host` | `AddLeveeApiKeys` on `AuthenticationBuilder` | · |
| `Levee.Events` | 3 | · | · | · |
| `Levee.Identity` | 4 | `Levee.Identity.Host` | `AddLeveeIdentity` on `IServiceCollection` | `MapLeveeIdentity` on `IEndpointRouteBuilder` |
| `Levee.Inbound` | 4 | `Levee.Inbound.Host` | · | `MapLeveeWebhook<TSource>` on `IEndpointRouteBuilder` |
| `Levee.Invitations` | 6 | · | · | · |
| `Levee.Organizations` | none | · | · | · |
| `Levee.Plans` | 1 | · | · | · |
| `Levee.Sandbox` | 1 | · | · | · |
| `Levee.Webhooks` | 3 | · | · | · |
<!-- end-generated -->

A module of Levee's own ships in lockstep with Levee, at the version every Levee package shares. Its package is referenced
where an app's own module with tables is, from the Adapter project that declares the app's context, so every root that
composes the app (each Host, the Tool, a pipeline test) composes it too
([LEVEE210](rules.md#levee210-a-module-of-levees-own-is-referenced-where-the-apps-context-is)):

```xml
<PackageReference Include="Levee.<YourModule>" />
```

Each root's generated `LeveeComposition.Modules` lists the modules it composes, and `AddLeveeOperations` registers each
once, after the app's options: what a module is configured with in code is its own extension on those options, inside the
call that composes the app (`o => o.<YourModule>(...)`), delegates included; options for a module the app doesn't compose
refuse the start. What a module provides, used where no module composed provides it (a handler taking `IWebhooks`, an
`o.Webhooks(...)` without its package), fails the build with the package to reference
([LEVEE235](rules.md#levee235-what-a-module-of-levees-own-provides-is-composed-with-it)); a call that reaches a port no
module provides anyway is refused with the same Fix.

What it keeps in the app's database (its tables, under Levee's own isolation or reached through its functions alone, its
functions, its triggers) is installed by the owner after the app's migrations (Levee's own upgrade among them) and before
the credential leads and the roles' grants, every deploy:
`LeveeSchema.Modules(LeveeComposition.Modules)`, which installs each composed module the first time and brings it up to its
package's release after, and installs nothing of a module the app doesn't compose. The grants then give each role the
functions its modules declare for it, and each drain's role the tables they declare for it with what it may do on each,
which is then all it may hold of them through any grant; they do again whenever they're run. Which roles are drains' is
read from the app's own registration, the one its Hosts compose with, which the Tool calls on a collection of its own
(`LeveeOwnerPlan.Of(services)` after `services.Add<YourApp>(configuration, environment)`, the Composition's):
each drain names its login (`d.Login = "drain"`), and `LeveeSchema.Drains(roles)` grants those and takes back from a role
granted as a drain's before what that granted, once no drain names it (a database an earlier release granted is read for
its drains the first time). A login merely in the settings grants nothing. The scaffold's Tool runs it after the migrations;
one that grants too runs it in the grants' transaction:

<!-- snippet: tool-grants -->
```csharp
// The modules of Levee's own the app composes, installed the first time and brought up to their package's release after,
// then Levee's grants, which reset the app's role to its allow-list with each module's functions, Oxbow's, which follow
// them, and the drains' role's, which refuse the roles those name: in one transaction, so all hold or none. Each is the
// Levee release's own definition, refreshed by upgrading the package, never a copy of what the tool once printed.
await using (var grant = await connection.BeginTransactionAsync(ct))
{
    await using var grants = new NpgsqlCommand($"""
        {LeveeSchema.Modules(LeveeComposition.Modules)}
        {LeveeSchema.Grants(app)}
        {LeveeJobsSchema.Grants(app, jobs)}
        {LeveeSchema.Drains(drains)}
        """, connection, grant);
    await grants.ExecuteNonQueryAsync(ct);
    await grant.CommitAsync(ct);
}
```
<!-- end-snippet -->

`Levee.Testing` installs them the same way, `Modules = LeveeComposition.Modules` on `LeveePostgresOptions`.

A Host composing a module starts only where the database holds it: installed, at its package's version or later, its
functions granted to the app's role, and whatever the module checks of its own part. Two owners installing at once take
turns, a module that fails to install leaves every one as it was, and a module's schema is never taken back to an older
release's: run with an older package, the install is refused before it changes anything. A feature that moves from Levee's
core into a module keeps its tables' names, and its install takes over what core's upgrade made before, with every row.

What a module brings to every process that composes it comes with its registration, as any package's does: its services,
an `IAdmission` asked beside the app's before each handler, an `IOperationOutcome` told how each operation ended, a hosted
service, and its work on the queue (its workers, queued and periodic jobs) registered at Oxbow's builder with Levee's own
wherever the app adds Levee's jobs, a periodic job scheduled only where the process works a queue. Oxbow works them as
the jobs login, and a worker's database work runs as the app's role, in a unit of Levee's own.

What only a Host serves (its endpoints, its authentication scheme, its middleware, a store of its own) is the module's
Host side: a package of its own, which a Host references beside the module, as an app's module's Host part is, a worker
sharing the Composition serving none of it. A module with nothing only a Host serves has none (the table above):

```xml
<PackageReference Include="Levee.<YourModule>.Host" />
```

A Host is generated what activates and maps each Host side it references, and nothing else is: `AddLeveeHost` where it
registers its services, each side's choices in it (`o.Identity(...)`, `o.ApiKeys()`, `o.Webhook<TSource>(pattern)` a route per
source it serves), and `MapLeveeHost` where it maps, no operations needed, so a Host that signs people in alone serves
sign-in without `/ops`. A worker sharing the Composition references no Host side and gets none; a Tool referencing one for its
owner verbs serves nothing. A Host that calls neither, or that calls a side's own `Add…` or `Map…` beside them, fails the
build with where its choices go ([LEVEE196](rules.md#levee196-a-host-maps-each-host-part-it-references)), its module composed
where the Host composes ([LEVEE198](rules.md#levee198-a-host-parts-module-is-composed)). An app's own Host part keeps its
`Map…`, which takes the Host's caller. The Tool may reference a Host side too, for the module's
owner verbs alone (sign-in's `LeveeIdentitySetup`); nothing else may
([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)). `dotnet levee dev` reads the modules each Host composes
from its build, and refuses an app whose Tool doesn't install those with tables, naming each and its version.

Sign-in is one with a Host side: `Levee.Identity`, the platform's staff and where a supplied scheme's secret is sealed,
referenced where the app's context is, and `Levee.Identity.Host`, Identity's users, OpenIddict's server and the sign-in
pages, which the Host that signs people in references, its choices in `AddLeveeHost(host => host.Identity(...))` and its pages and
endpoints mapped by `MapLeveeHost` ([Sign-in](sign-in.md#you-write)). Its store keeps a schema and a role of its own, set up by the Tool with the Host side's
`LeveeIdentitySetup`.

## A module's operations

A module of Levee's own may contribute operations to the app's catalog (the admin operations Levee ships for the platform's
staff among them, [The platform's administration](admin.md)): in the catalog of every root that composes the module, by the same one reference, and of none that
doesn't, whatever else it references. Each is named `levee.<module>.<verb>` and granted by a word `levee.<set>.read` or
`levee.<set>.write`, which no operation of the app's may take
([LEVEE261](rules.md#levee261-levees-own-operations-are-named-for-levee)).

Its contracts are in a contracts package of the module's (`Levee.<Module>.Contracts`, built under the Contracts role, as an
app's Contracts project is; the administration's, every module's, in `Levee.Admin.Contracts`), which a client or a web references alone, never the module's package: its catalog
(`LeveeCatalog`) goes into the web's (`LeveeWebCatalog`) as any Contracts project's does, and its client sends them over the
wire. Its handlers are the module's package's own: a handler of the app's for one fails the build
([LEVEE102](rules.md#levee102-every-operation-has-one-handler)), and the Host doesn't start where the handler the container
resolves for one isn't the module's.

**The platform's staff's alone.** A module's operation is refused `access.staff_only` to any caller that isn't staff, before
the app's access policy is asked, however it grants: staff are the record the Host's sign-in mapping makes for them
(`[SignedIn(Caller.Staff)]`, or a staff delegate consented through a third-party client), never a principal that says it's an
operator (`SubjectKind.Operator`), nor the system, its jobs or the platform's client. Staff are granted it as a module's
grants grant (`request.ModuleGranted`), so the app's policy still decides, refusing it in an arm above its
`_ when request.ModuleGranted => null`. The app opens one to other callers where it composes, and its policy then decides
them as it decides its own operations: `o.BeyondStaff<TOperation>()` inside `AddLeveeOperations`.

`GET /ops` and an MCP server's `tools/list` show a module's operation to staff alone (and to whom the app opened it),
whatever its policy answers of listing. An MCP server sending over the wire (`LeveeMcpOptions.Send`) projects none: it can't
judge who lists it, so they're the Host's own server's.

**A person approves what can't be taken back.** An operation declared `Destructive = true` runs only once a person approved
that very call, through the approval the app composes (Levee.Identity's for staff): its operation, its whole input and its
caller, spent in the call's own transaction, whoever sends it and from wherever. Without one it's refused
`approval.required`, the refusal carrying the receipt the person finds the call by
([LEVEE260](rules.md#levee260-a-destructive-operation-is-a-write-a-person-approves)).

They aren't the app's to test: Levee's suites hold them, and composing the module adds nothing to what the app's pipeline
tests owe ([LEVEE127](rules.md#levee127-what-the-catalog-declares-a-test-asserts)). `dotnet levee catalog`, `diff` and
`check` read them from the Host's build as its own, marked as the module's and, where they are, approved.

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
- **The Host side of a module of Levee's own is a Host's**, referenced by a Host, or by the Tool for its owner verbs alone
  ([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)), activated and mapped by a Host where it declares
  each ([LEVEE196](rules.md#levee196-a-host-maps-each-host-part-it-references)), its module composed
  ([LEVEE198](rules.md#levee198-a-host-parts-module-is-composed)).
- **A module's operations are Levee's**: in the catalog where the module is composed, handled by its package alone, named for
  Levee ([LEVEE261](rules.md#levee261-levees-own-operations-are-named-for-levee)), the platform's staff's unless the app opens
  one, a destructive one run once a person approves each call
  ([LEVEE260](rules.md#levee260-a-destructive-operation-is-a-write-a-person-approves)).
- **A module of Levee's own with tables is referenced where the app's context is**
  ([LEVEE210](rules.md#levee210-a-module-of-levees-own-is-referenced-where-the-apps-context-is)), never made or composed by
  hand ([LEVEE020](rules.md#levee020-the-catalog-is-the-generators)); a Host composing one doesn't start where the database
  doesn't hold it at its package's version, its functions granted ([startup checks](reference/startup-checks.md#postgres)).

## Your choice

None, on purpose: a module is the app's own projects, composed as the app's are, so there's no hook for it to trust.
What it decides is the app's to decide too: its policy still answers every call, after the module's grant. A module of
Levee's own is Levee's, composed as it ships ([A module from a package](decisions/a-module-from-a-package.md)), found
by the ports it provides ([its decision](decisions/a-module-is-found-by-what-it-provides.md)), what it reaches of Levee's
internals listed beside it ([its decision](decisions/a-modules-reach-into-levee-is-listed.md)); one in a
package of a third party's isn't one yet: it waits for a contract stable across Levee's versions
([A module of the app's own](decisions/a-module-of-the-apps-own.md)).

## Not here

None yet.
