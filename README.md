# Levee

**Built for agents. Governed by architecture.**

Levee is a .NET framework for reliable agent-driven development within a constrained application architecture. It makes
the architecture decisions and holds them: wrong code fails the build with the fix in the error, and what the build
can't see, Postgres refuses. What's legitimately the app's to decide is one hook each, and the rest is your product.

> **Pre-release.** Out for feedback from the apps migrating onto it. Everything may change.

<!-- front -->
| A framework… | Levee… |
|---|---|
| provides capabilities | restricts which implementations compile |
| suggests an architecture, a convention | makes its architecture a build contract |
| has docs that guide a developer | has diagnostics that prescribe the fix |

## What it holds

Each guarantee, how it's held (a rule that refuses the wrong shape, a check that stops the Host as it starts, or Postgres
refusing the wrong write), and the tests that prove it:

- **One pipeline that authorizes, scopes, audits and commits.** Every call, from HTTP, MCP, a typed client or a job, is a
  declared operation through one dispatcher. An operation declares its scope and, when it writes, what a repeat does;
  a handler never saves or commits. The build refuses a failure code a handler's class returns that none of the
  operations it handles declares; the dispatcher holds each answer to its own operation's contract, logging a code it
  doesn't declare and answering it as returned, or as `internal` where `RefuseUndeclaredErrors` is on, as tests set it.
  Held by [LEVEE004](docs/rules.md#levee004-only-the-dispatcher-saves-and-commits), [LEVEE104](docs/rules.md#levee104-operations-are-declared-whole),
  [LEVEE105](docs/rules.md#levee105-operations-with-effects-declare-their-idempotency), [LEVEE106](docs/rules.md#levee106-every-operation-declares-its-scope),
  [LEVEE110](docs/rules.md#levee110-handlers-fail-only-with-the-errors-their-operation-declares);
  [PipelineTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.IntegrationTests/PipelineTests.cs),
  [FailureTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.Tests/FailureTests.cs).
  ([What holds it](docs/operations.md#what-holds-it))
- **A tenant's rows isolated by the database, tested as the app's own role.** The app connects as a role that owns
  nothing and doesn't bypass row-level security; a table its mapping declares isolated is held by Postgres to the
  operation's scope, and the Host doesn't start while that table is held to any other policy. A read that writes, or a
  write outside its scope, fails in Postgres whatever code asked.
  Held by [LEVEE018](docs/rules.md#levee018-data-is-reached-only-through-the-operations-unit-of-work),
  [LEVEE040](docs/rules.md#levee040-the-database-is-reached-through-leveedatasource), [the start's Postgres checks](docs/reference/startup-checks.md#postgres);
  [PipelineTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.IntegrationTests/PipelineTests.cs),
  [PartitionIsolationTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.IntegrationTests/PartitionIsolationTests.cs),
  [DeclaredIsolationTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.IntegrationTests/DeclaredIsolationTests.cs), each as the runtime role, never the
  owner. ([What holds it](docs/postgres.md#what-holds-it))
- **An audit written in the write's own transaction.** Every write's record commits or rolls back with it, through
  Levee's writer alone, stamped by the database, append-only even to its owner, `[Secret]` and `[Personal]` values
  redacted; a read is observed, never audited.
  Held by Postgres's grants and [the unit of work](docs/postgres.md#per-operation);
  [PipelineTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.IntegrationTests/PipelineTests.cs), [DispatcherTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.Tests/DispatcherTests.cs),
  [RedactionTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.Tests/RedactionTests.cs).
- **A job enqueued in its caller's transaction and run through the pipeline.** A handler enqueues an operation with
  `IJobs`: its row is inserted in the operation's transaction, so it commits or rolls back with the data, and it runs
  later through the same dispatcher, authorized as whoever enqueued it, in the scope they carried.
  Held by [LEVEE105](docs/rules.md#levee105-operations-with-effects-declare-their-idempotency),
  [LEVEE115](docs/rules.md#levee115-what-a-job-keeps-is-in-the-contract-language),
  [LEVEE123](docs/rules.md#levee123-a-jobs-discard-is-an-internal-write-of-its-jobs-scope), [the start's jobs checks](docs/reference/startup-checks.md#jobs);
  [PipelineTests.Jobs](https://github.com/rkingon/Levee/blob/main/tests/Levee.IntegrationTests/PipelineTests.Jobs.cs).
  ([What holds it](docs/jobs.md#what-holds-it))
- **A vendor send safe to repeat.** An adapter reaches a vendor over HTTP only through a typed client whose every action
  says what a repeat does there: idempotent by nature, keyed by the vendor's idempotency key from a send id made where
  the send is decided, or, where the vendor holds it to no key (and for an effect off HTTP: an email, a printer), held
  by a marker of Levee's committed before it acts. A marker still pending is never sent again blind: the rerun acts
  again only where the action's read, one the vendor documents as complete, says the earlier attempt never landed;
  with no read, or one that can't tell, the effect stays unresolved until the job's discard or an operator reconciles it.
  Held by [LEVEE023](docs/rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client),
  [LEVEE130](docs/rules.md#levee130-a-send-id-is-made-where-the-send-is-decided),
  [LEVEE105](docs/rules.md#levee105-operations-with-effects-declare-their-idempotency), [the send's run-time checks](docs/reference/run-time-checks.md#vendor-calls);
  [ProviderTests.KeyPlaces](https://github.com/rkingon/Levee/blob/main/tests/Levee.Tests/ProviderTests.KeyPlaces.cs),
  [OnceTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.IntegrationTests/OnceTests.cs).
  ([What holds it](docs/providers.md#what-holds-it))
- **Sign-in, guests and a tenant's own single sign-on.** ASP.NET Core Identity and OpenIddict composed into the Host the
  same way every time, their tables a role of their own; a token's claims made the app's principal by generated code;
  a guest held to its own partition; a tenant's own provider read, and its secret opened, in its partition alone.
  Held by [LEVEE043](docs/rules.md#levee043-sign-in-is-the-hosts),
  [LEVEE044](docs/rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes),
  [LEVEE178](docs/rules.md#levee178-guests-sign-in-as-a-record-the-app-marks), [the start's security checks](docs/reference/startup-checks.md#security);
  [IdentityHostTests.Guests](https://github.com/rkingon/Levee/blob/main/tests/Levee.IntegrationTests/IdentityHostTests.Guests.cs),
  [IdentityHostTests.TenantSchemes](https://github.com/rkingon/Levee/blob/main/tests/Levee.IntegrationTests/IdentityHostTests.TenantSchemes.cs).
  ([What holds it](docs/sign-in.md#what-holds-it))
- **A module of the app's own, composed by one reference.** A part built apart (billing, onboarding, a tenant's single
  sign-on) is projects in the app's roles, held to the same rules: its model declared in its Adapters and mapped by the
  app's context, its Host part mapped where it's referenced and its module composed where the Host composes.
  Held by [LEVEE185](docs/rules.md#levee185-a-modules-model-is-its-adapters-to-declare),
  [LEVEE186](docs/rules.md#levee186-a-modules-model-is-mapped-by-the-apps-context),
  [LEVEE196](docs/rules.md#levee196-a-host-maps-each-host-part-it-references),
  [LEVEE197](docs/rules.md#levee197-a-grant-or-start-check-its-registration-can-name),
  [LEVEE198](docs/rules.md#levee198-a-host-parts-module-is-composed);
  [ModuleModelTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.Analyzers.Tests/ModuleModelTests.cs),
  [HostPartTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.Analyzers.Tests/HostPartTests.cs).
  ([What holds it](docs/modules.md#what-holds-it))
- **A Host's health and its measures.** Readiness asks again at every probe and answers 503, so a rollout waits, while
  what this replica serves isn't working: a role it connects as that doesn't reach the database, a queue it works that
  its producers can't, sign-in's store out of reach. Upkeep every replica shares stalling (the queue's leader,
  sign-in's sweep) is Degraded, for an operator to alert on. Every operation is a span and a metric tagged only with
  what the dispatcher decided, never a value the request carried.
  Held by [HostHealthTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.IntegrationTests/HostHealthTests.cs),
  [TelemetryTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.Tests/TelemetryTests.cs), [MeasureTests](https://github.com/rkingon/Levee/blob/main/tests/Levee.Tests/MeasureTests.cs).
  ([A Host's health](docs/deploying.md#a-hosts-health), [what holds telemetry](docs/telemetry.md#what-holds-it))

## Your way in

- **An agent** reads `dotnet levee brief` inside the app before designing anything: an index of every need, a line each,
  under the command that prints a need's entry. `dotnet levee brief --need <name>` prints that need's every shape, the app's and its
  modules' among them, and `dotnet levee docs <page>#<heading>` any section, as markdown, from the version the app pins.
  Outside an app, [llms.txt](https://rkingon.github.io/Levee/llms.txt) indexes every page.
- **A person** reads what Levee holds, above, each with what proves it, and decides the rest, one hook each: who may do
  what (`IAccessPolicy`, `IAdmission`), who the caller is, which adapter serves a port, the public API, and the domain.
  [Why Levee](docs/why.md) has the whole stance, and [the rules](docs/rules.md) each one's why, the shape it refuses and
  the one to write.
<!-- end-front -->

## Install

```sh
dnx levee.cli --prerelease new Acme.Billing   # a project per role, one operation end to end, restored and built
cd Acme.Billing
dotnet levee brief                            # an agent's index of every need, read before designing anything
dotnet levee docs                             # every page and section, as markdown, from the version the app pins
```

Or, if `dnx` isn't on your PATH: `dotnet tool exec levee.cli --prerelease new Acme.Billing`. `dnx` is
`dotnet tool exec` for short (.NET 10 SDK). Pinned to a release:
`dotnet tool exec levee.cli@<version> new Acme.Billing`. Either way the app's tool manifest pins the version that ran.
[The quickstart](docs/quickstart.md) has the flags.

## An operation

<!-- snippet: operation-contract -->
```csharp
[Operation("notes.create", "member", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts,
    Errors = ["notes.too_long"])]
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("tenants.list", "platform-admin", Summary = "Every tenant.", Platform = true)]
public sealed record ListTenants : IOperation<IReadOnlyList<TenantView>>;
```
<!-- end-snippet -->

<!-- snippet: operation-handler -->
```csharp
internal sealed class CreateNoteHandler(INotes notes) : IOperationHandler<CreateNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(CreateNote operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Text.Length > Note.MaxLength)
        {
            return Error.Validation("notes.too_long", $"A note holds at most {Note.MaxLength} characters.");
        }
        var note = Note.Create(operation.Id, operation.Tenant, operation.Text, context.Now);
        await notes.AddAsync(note, ct);
        return new NoteView(note.Id, note.Text, note.CreatedAt);
    }
}
```
<!-- end-snippet -->

The handler never saves: one that calls `SaveChanges` fails the build with LEVEE004 and the shape to write instead.

## Packages

<!-- generated: packages -->
| Package | |
|---|---|
| `Levee` | The core: a catalog of declared operations, one pipeline, the contract wire, and the generator and analyzers that hold them. |
| `Levee.EntityFrameworkCore` | Levee's unit of work on EF Core and Postgres: one transaction per operation, read-only when declared, scoped by row-level security, audited; a [Cached] read's result kept until a write in its partition commits. |
| `Levee.Admin` | Staff's admin over what runs, a module of Levee's own: every tenant's jobs listed, inspected, retried and cancelled, and the audit read a tenant, a parent or the platform at a time, the platform's staff's alone. |
| `Levee.ApiAccess` | API access, a module of Levee's own: the API keys and OAuth clients a scope issues, held to their access words and their scope, and the leads the app's credentials are written with; referenced from the project that declares the app's context. |
| `Levee.Events` | Product events drained from the audit to a warehouse or a workflow, as a module of Levee's own: each drain an Oxbow periodic job with its own cursor, buffer and filter, its tables and its role's grants installed with the module. |
| `Levee.Identity` | Sign-in, a module of Levee's own: the platform's staff and where a supplied scheme's secret is sealed, referenced from the project that declares the app's context; its Host side, Levee.Identity.Host, is the Host's. |
| `Levee.Inbound` | A vendor's deliveries, as a module of Levee's own: its webhooks verified and kept before they're answered, its polls and held sockets, the inbox, each delivery processed as its connection and replayed; its tables and jobs installed with the module, referenced from the project that declares the app's context. |
| `Levee.Invitations` | Invitations by address, a module of Levee's own: a partition's or a parent's, accepted by the invitee's own write (Joins = Join.Invited), delivered through the app's operation. |
| `Levee.Organizations` | The platform's directory, a module of Levee's own: its staff list and found organizations and administer their members, through any client they connect. |
| `Levee.Plans` | What the platform decides for each tenant: its plan, the flags it turns on, the quota limits it allows and its settings, read in the operation's transaction and written by the platform alone. |
| `Levee.Sandbox` | A deployed sandbox: in the environment named Sandbox, providers answered by the same stand-ins and scenarios as under dotnet levee dev, every delivery captured in the sandbox's database, and nothing sent to a real vendor. |
| `Levee.Webhooks` | Outbound webhooks, a module of Levee's own: a tenant's endpoints subscribed to the catalog's events, each delivery recorded in the write's own transaction and sent after it commits, signed as Standard Webhooks. |
| `Levee.ApiAccess.Host` | API access's Host side: the scheme that reads an API key presented as a bearer token, activated by a Host's generated AddLeveeHost (o.ApiKeys()), beside the Levee.ApiAccess module the app composes. |
| `Levee.Identity.Host` | Sign-in's Host side, beside the Levee.Identity module the app composes: ASP.NET Core Identity's users and OpenIddict's server composed into the Host the same way every time, their tables a context and a role of their own, activated by a Host's generated AddLeveeHost (o.Identity(...)) and mapped by its MapLeveeHost; the Tool sets its store up with LeveeIdentitySetup. |
| `Levee.Inbound.Host` | A vendor's deliveries' Host side: the webhook route each source's deliveries are posted to, mapped by a Host's generated MapLeveeHost, each source's route in its AddLeveeHost (o.Webhook&lt;TSource>(pattern)), beside the Levee.Inbound module the app composes. |
| `Levee.Admin.Contracts` | The contracts of Levee's own administration, the platform's staff's: organizations, their members and invitations, and the credentials the platform names; every tenant's jobs, deliveries, audit and drains. |
| `Levee.AspNetCore` | Levee's catalog over HTTP: every operation at POST /ops/{name}, no logic of its own; and an app's public API, its routes answered by the dispatcher and documented as OpenAPI from the same contract. |
| `Levee.Assistant` | A signed-in person's operations as Microsoft.Extensions.AI tools, for the app's own chat assistant: each call through the ordinary pipeline as that person, held to the place the app binds. |
| `Levee.Client` | A typed client for a Levee platform's /ops: send an operation, get its Result, over HTTP, typed by a Contracts project's catalog, or a web's over every one it references. |
| `Levee.Http` | Outbound provider calls for a Levee platform's adapters: a typed client per vendor through IHttpClientFactory, each action safe to repeat by nature or by the vendor's idempotency key, so retries are Levee's, the vendor's failures as Levee's, an event per attempt, and a vendor's OAuth 2.0 client-credentials token had, kept and had again. |
| `Levee.Mcp` | Levee's catalog over MCP: a tool per operation, through the dispatcher, no logic of its own. |
| `Levee.Oxbow` | Oxbow enlisted in Levee's unit of work: every job inserted in the operation's transaction, and operations themselves as jobs. |
| `Levee.Pages` | A page Levee answers with, written as the app's own component in its own layout: LeveePage&lt;TState> given what to say, and &lt;PostForm> posting to Levee's handler; shared by Levee.Web's pages, Levee.Identity.Host's and a Host's consent, without a web's build. |
| `Levee.S3` | A product-event drain into S3, or a store that speaks its API: each batch one JSON Lines object keyed by the batch, so a retry overwrites it. |
| `Levee.Testing` | Postgres for an app's pipeline tests as production has it: Levee's schema run by the owner, the app connected as a role that owns nothing and doesn't bypass row-level security, a scope's billed vendor sends read as that role; an in-memory recorder of billed vendor sends, a fake of a vendor's wire under its provider's own pipeline, for a test of an adapter; and a web's signed-in session, for a test of what its pages send. |
| `Levee.Web` | A web's plumbing: Razor components rendered on the server, htmx with idiomorph, Vite run by dotnet watch and built by dotnet publish, a theme the server emits, live pages over a subscription, and scripts as light-DOM elements, held by rules in the build and in Vite. |
| `Levee.Cli` | dotnet levee: print an agent's brief, scaffold a Levee app, generate operations and vendors' adapters, list and publish the catalog and hold the build to it, print the database's schema and grants. |
<!-- end-generated -->

## Read more

The docs are at <https://rkingon.github.io/Levee/>, and each release's at `https://rkingon.github.io/Levee/v/<version>/`.
An agent reads them from the tool, as markdown, at the version the app pins: `dotnet levee brief`'s index first, then
`dotnet levee brief --need <name>` for a need's shapes and `dotnet levee docs <page>#<heading>` for the section it names.

- [Quickstart](docs/quickstart.md) and [the shape of an app](docs/shape.md)
- [The rules](docs/rules.md), each with why, the shape it refuses and the one to write
- [Decisions](docs/decisions/): what apps asked for, what Levee did, and why, including what it declined
- [The changelog](https://github.com/rkingon/Levee/blob/main/CHANGELOG.md), its earlier releases in [docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog)
- [Working on Levee](https://github.com/rkingon/Levee/blob/main/AGENTS.md), [writing its docs](https://github.com/rkingon/Levee/blob/main/docs/contributing.md), [releasing](https://github.com/rkingon/Levee/blob/main/RELEASING.md)

```sh
dotnet build Levee.slnx
dotnet test Levee.slnx      # the integration tests need Docker
dotnet pack Levee.slnx -c Release -o artifacts
```
