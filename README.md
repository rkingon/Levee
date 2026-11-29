# Levee

The .NET framework that keeps your AI in check: wrong code fails the build with the fix in the error, and what the build
can't see, Postgres refuses.

A platform on Levee is a catalog of declared operations, and every call, from every client and every job, goes through one
pipeline: authorize, scope, open the unit of work, run the handler, audit, commit. See [docs/principles.md](docs/principles.md) for why.
The docs are at <https://rkingon.github.io/Levee/>, and each release's at
`https://rkingon.github.io/Levee/v/<version>/`; an agent reads all of them in one fetch, as markdown, from
[llms-full.txt](https://rkingon.github.io/Levee/llms-full.txt).

> **0.0.1-alpha.4.2.** Out for feedback from the apps migrating onto it. Everything may change.

## Packages

| Package | |
|---|---|
| `Levee` | Operations, `Result`/`Error`, `Principal`, the `Dispatcher`, the unit-of-work and job ports, the wire (`LeveeJson`): strict on what's sent, tolerant of an answer's new member. Ships the generator and analyzers. |
| `Levee.EntityFrameworkCore` | The unit of work on EF Core and Postgres: one transaction per operation, `read only` when declared, scoped by RLS, audited. |
| `Levee.Oxbow` | `IJobs` on Oxbow: an operation enqueued in its caller's transaction, run later through the pipeline. |
| `Levee.AspNetCore` | `GET /ops`, `POST /ops/{name}` and, for a subscription, `GET /ops/{name}/events?input={json}` (server-sent events): the catalog over HTTP, no logic of its own. |
| `Levee.Client` | A typed client for `/ops`: send an operation, get its `Result`, typed by a Contracts project's `LeveeCatalog`; a write retried under one idempotency key. For Client and Host projects; the core roles can't reference it. |
| `Levee.Http` | A vendor's API from an adapter: a typed client per provider through `IHttpClientFactory`, every action declared by what it does at the vendor, each kind safe to send again, so retried, its failures as Levee's, its logs the exchange's shape and never a body, an event per attempt ([docs/providers.md](docs/providers.md)). For Adapter and Infrastructure projects; the core roles, Client and Projection can't reference it. |
| `Levee.Mcp` | The catalog over MCP: a tool per operation a client may call, through the dispatcher, no logic of its own. |
| `Levee.Testing` | Postgres for pipeline tests as production has it (Testcontainers): Levee's schema run by the owner, the app's role held to row-level security. Test and TestSupport projects only. |
| `Levee.Cli` | `dotnet levee`: print an agent's brief, scaffold an app, generate operations and vendors' adapters, list and publish the catalog and hold the build to it, print the database's SQL. Pinned per app. |

`MapLeveeOperations` (`/ops`) is the platform's own surface, for its own clients and agents, which reach it through
`Levee.Client`:

```csharp
services.AddLeveeClient(Acme.Billing.Contracts.LeveeCatalog.Catalog, http => http.BaseAddress = new("https://billing.internal"))
    .AddHttpMessageHandler<BillingAuth>();          // the app's authentication
var invoice = await client.SendAsync(new CreateInvoice(...), ct);   // Result<InvoiceView>, the platform's own Error on failure
```

A public API, with routes, versions and a contract outside customers rely on, is the app's to design, in a `Projection`
project.

## The CLI

An app starts in one line, on the .NET 10 SDK:

```sh
dnx levee.cli --prerelease new Acme.Billing
cd Acme.Billing
```

`dnx` is the SDK's shorthand for `dotnet tool exec`: it runs the tool without installing it. The line above takes the
newest release (`--prerelease` while Levee has no stable one); pinned, it's `dotnet tool exec Levee.Cli@<version> new
Acme.Billing` (`dnx levee.cli@<version> new Acme.Billing`). Either way, `new` pins the version that ran, in the app's tool
manifest and its packages alike, then restores and builds it, so in the app `dotnet levee` is the tool that wrote it. Just
after a release, the newest can still resolve the version before it, from NuGet's local cache of the package's versions;
`dotnet nuget locals http-cache --clear` clears it.

`new` writes a project per role, one operation end to end and its pipeline test. What it's made of beyond that is a flag:
`--surface http|mcp|both` (the catalog at `/ops`, as MCP tools at `/mcp`, or both; `http` by default), `--no-jobs`
(no Oxbow), `--composition` (a Composition project the Host takes its registration from), `--tool` (a Tool project
that migrates as the database's owner), `--output DIR`, `--package-source SOURCE` (a feed beside nuget.org, written to
the app's `nuget.config`) and `--no-build`. On a terminal, with no name (or `--ask`), it asks each, naming its flag, and
prints the command that says it all; it never asks without a terminal, or with `--yes`. A directory in use is refused
before anything is written; a restore or build that fails leaves the app in place and says what to rerun.

```sh
dotnet levee brief                                # what an agent reads before designing: each need, its shape and doc, every rule's fix
dotnet levee new Acme.Billing --surface both      # another app, by the tool already pinned; written, restored and built
dotnet levee generate operation notes.create CreateNote --access member --summary "Writes a note." \
    --scoped-by Tenant --writes --idempotency conflicts --result NoteView --errors notes.too_long
dotnet levee generate adapter AcmePrices --port IHomePrices --transport http --acts reads   # the diff; --write writes it
dotnet levee catalog                              # builds the Host and lists what it serves (--json)
dotnet levee catalog --write                      # publishes it: catalog.json beside the Host, committed with the code
dotnet levee diff                                 # the build's catalog against catalog.json: fails on what it doesn't record
dotnet levee check                                # every LEVEE rule the app breaks or suppresses, by rule and project (--json)
dotnet levee explain LEVEE004                     # a rule's why, the shape it refuses, the shape to write
dotnet levee db schema --jobs                     # the owner's DDL: Levee's functions and audit, Oxbow's tables
dotnet levee db isolate notes tenant_id --type uuid
dotnet levee db share plans                       # a table every scope reads, only platform operations write
dotnet levee db child team_members team_id teams id tenant_id   # a child table held to its root's scope
dotnet levee db grants app_role --jobs            # what the runtime role needs
```

`dotnet levee check` runs every rule over an app, project by project (compiled once without analyzers, then each
analyzed alone), so one project's errors never hide another's, except that a project failing the generator's rules
(LEVEE101-112) stops those that reference it from compiling until it's fixed: how a consumer sees what adopting Levee
asks of it. A suppressed rule is listed with its reason and still fails the check: a migration may build with one, but
it's green only once none is left. A suppression builds at all only while the app declares it's migrating
(`<LeveeAllowSuppressions>true</LeveeAllowSuppressions>`). Partway through a migration, projects that don't compile yet are named and the
rest still checked. A project whose analyzed build fails on anything but a LEVEE rule (a CA rule its `.editorconfig` makes an
error) is named with its errors and its analysis is incomplete: the check isn't green until it builds. `--json` lists each
such project beside the findings, as an entry with `"incomplete": true` and no rule.

`catalog.json`, beside the Host, is the published catalog: what clients and queued jobs were built against, written one
way (ordered, indented) so a change to it reads as a diff in review. `dotnet levee diff` fails on every change the build
makes that it doesn't record, as a public API change fails until it's recorded, and names each that strands a client, a
queued job, or an answer the platform kept, with its fix: a new required input, a removed member or error code, a renamed
operation, an answer that may now be null. Recording a breaking change, in the same change, is the deliberate act; no flag passes one.
`check` holds every project that publishes a catalog to it (in `--json`, each change is an entry of rule `catalog`), and
`new` writes the scaffold's, a placeholder the app's first catalog replaces without stranding anyone. [docs/catalog.md](docs/catalog.md) has what strands whom, and why.

`brief` is read from the tool's own packages, not written beside them: each shape from the internal `[Brief]` on the type
an app writes against, each rule's fix from its descriptor. So the pinned tool prints the brief of the version the app is
on, and the scaffold's `AGENTS.md` points at it rather than copying it. A need it doesn't list has no shape in Levee yet.

`generate` asks up front for everything the build would otherwise refuse (scope, idempotency of a write) and what the
scaffolded app's tests check (a summary),
never overwrites, and writes a handler that answers `not_implemented` until it's written. `generate adapter` reads a port's
signatures from its build and writes a vendor's adapter over `Levee.Http`, set up and selected, with a test over a fake of
the vendor's wire that's red until the mapping is written; it previews the diff until `--write` ([docs/providers.md](docs/providers.md#scaffolding-an-adapter)). `db` prints; migrations
stay the app's.

## Roles

Every project that references Levee declares one, or the build fails (LEVEE001):

```xml
<LeveeRole>Application</LeveeRole>
```

| Role | May reference | Holds |
|---|---|---|
| `Kernel` | Kernel | The shared kernel: typed ids and value types every layer may share. |
| `Contracts` | Kernel, Contracts | Operations and their views. What clients see. |
| `Domain` | Kernel, Domain | Aggregates and invariants. |
| `Application` | Kernel, Contracts, Domain, Application | Handlers and the ports they need. |
| `Adapter` | Kernel, Contracts, Domain, Application, Infrastructure | Ports' implementations: the DbContext, repositories, vendors, static data. Never each other. |
| `Infrastructure` | Kernel, Infrastructure | Plumbing several adapters share: a vendor transport, `DelegatingHandler`s. May do I/O; sees nothing of the application's; declares no ports or operations. |
| `Composition` | everything but Host, Tool and Test | The composition root hosts share: settings bound into records, hosted services, the generated catalog. Optional: without one, the Host is the root. |
| `Host` | everything but Host, Tool and Test | A process: it composes (or takes the Composition project's) and drives. It names nothing of Application's or Domain's. A Host that sees no Application (it calls one through an SDK) composes nothing. |
| `Client` | Kernel, Contracts, Client | Thin consumers over the wire, through `Levee.Client`. |
| `Projection` | Kernel, Contracts, Projection | The app's own public API: routes it designs (resources, versions), mapped onto operations and sent through the `Dispatcher`, failing through `LeveeProblems`. It can't see Application, Domain or adapters, so it holds no logic of theirs. A Host or Composition maps it, supplying the caller as a delegate (`MapSharedNote(http => ...)`, as `MapLeveeOperations` takes one): a Projection makes no principal (LEVEE021), even for a link's token, which the delegate turns into a principal scoped to what it opens. |
| `Tool` | what a Host sees but Client and Projection | A process run as the database's owner: migrations, the role bootstrap. Owns its transaction (LEVEE004 doesn't apply); otherwise held like a Host, but binds only the ports it references, as a test does, and needs the setting only of a port it resolves. One that sends the app's operations references the Composition and calls its registration (`AddX`) alone, never its mapping (`MapX`): a Composition that maps a Projection is still the Tool's to reference, so long as the Tool names nothing of the Projection's (LEVEE002, which holds what the Tool's own code names: a Composition method that maps on its behalf isn't seen). Nothing references it (LEVEE017). |
| `Test` | everything | Also a composition root. |
| `TestSupport` | everything but Test | What several test projects share: fixtures, fakes, a harness. Held to no code rule, like a test, and referenced by tests alone, so nothing that ships carries it. |

Every project in the app declares a role: one without Levee that a Levee project references fails the build.

Kernel, Contracts, Domain and Application reference nothing else but the BCL, `Microsoft.Extensions.*.Abstractions` and
`Levee` (LEVEE008). Configuration isn't theirs: the Composition project binds settings into plain records, and Application
takes the record. What Application's handlers share (a store holding several repositories, a calculation over ports) is
an internal class of its own that they take in their constructors: the generated registration finds and registers it,
scoped, so nothing registers Application's classes by hand. A record or a public class they take is settings, left to
Composition to bind and register. A package that is pure (no I/O, no framework) can be allowed by name or prefix:

```xml
<LeveeAllowedReferences>NodaTime;Vogen*</LeveeAllowedReferences>
```

## Ports and adapters

Hexagonal, by construction. What the application needs from outside it (data, a vendor, a store) is a port, declared in
Application; handlers depend on ports, and nothing in Contracts, Domain or Application does I/O of its own (LEVEE012).
Adapters implement ports in Adapter projects and register themselves: the Host's generated composition binds every
port, or the build fails (LEVEE107–108). What an adapter needs beyond its ports (a provider's typed client, its options,
a vendor's SDK) is an internal static method of its project marked `[AdapterSetup]`, which that registration calls
wherever the app composes, a Host that composes itself included (LEVEE118).

```csharp
// Application: what's needed, not where it comes from
[Port(SelectedBy = "Providers:HomePrices")]
public interface IHomePrices { Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct); }

// Adapters: where it comes from
[Adapter("s3")] internal sealed class S3HomePrices(...) : IHomePrices { ... }
[Adapter("embedded")] internal sealed class EmbeddedHomePrices : IHomePrices { ... }
```

`Providers:HomePrices` names the adapter: set, never inferred. A Host checks every port's setting as it starts (with
`AddLeveePostgres`'s checks), and any process but a Tool before its first operation, naming each one that's wrong; a Tool
checks only a port it resolves, as it resolves it, so one that reuses the app's composition needn't set what it never uses. An optional port names its null object as the fallback, `[Port(SelectedBy = "App:Mail", Default = "none")]`,
so a deployment that doesn't use it needn't say so; the null object is the domain's own answer to "not here". A port without `SelectedBy` has exactly one adapter; a repository (`IRepository<T>`) is a port without the
attribute, and only an aggregate root has one. `[Port(Many = true)]` is a set every adapter serves (integrations,
channels), taken as `IEnumerable<TPort>`; name its adapters (`[Adapter("ecs")]`) and it's routed too: `IAdapters<TPort>`
gives one by name, made only when asked for (a launcher per workbench). An adapter serving several ports is one instance. An adapter is scoped to the operation unless it says
`[Adapter(Lifetime = AdapterLifetime.Singleton)]` (a client a vendor's SDK wants kept). A connection of its own, even
one the container hands it (to a constructor, a minimal API handler's or an action's parameter, an injected property, `GetService`),
is outside every operation (LEVEE018): a listener that truly needs one suppresses at that
line, with why. The Host composes and
drives: it names nothing of Application's or Domain's, and reaches them only through the dispatcher (LEVEE013).

An adapter calls a vendor over HTTP through a typed provider client (`Levee.Http`): the vendor's records and
actions, each declared by what it does at the vendor (it reads, acts idempotently, or acts by the vendor's idempotency key), mapped into the app's own types by the adapter, so none of the vendor's
leaves it ([docs/providers.md](docs/providers.md)).

## An operation

```csharp
// Contracts
[Operation("notes.create", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("tenants.list", "platform-admin", Platform = true)]
public sealed record ListTenants : IOperation<IReadOnlyList<TenantView>>;

// Application
internal sealed class CreateNoteHandler(INotes notes) : IOperationHandler<CreateNote, NoteView>
{
    public Task<Result<NoteView>> HandleAsync(CreateNote op, OperationContext context, CancellationToken ct) { ... }
}

// Host
services.AddLeveeOperations(configuration);     // generated: the catalog, the dispatcher, every handler and adapter, ports bound
services.AddLeveePostgres<AppDbContext>();      // the unit of work
services.AddLeveeOxbow(o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 }) // Oxbow in the operation's transaction;
    .AddLeveeJobs();                                // IJobs on top. A process that works no queue runs none of its jobs
services.AddSingleton<IAccessPolicy, MyAccess>(); // required: the app's authorization
app.MapLeveeOperations(http => MyAuth.PrincipalAsync(http)); // a lookup if need be; both endpoints need a caller
```

- `Access` is the app's vocabulary; its `IAccessPolicy` decides, once, before the unit of work opens. Checks that need
  the transaction (a membership row, a lease) are an `IAdmission`. Both live in Composition (or the Host when there's
  none), where the catalog is composed, so their `[Refuses]` codes reach every client. A caller with no credentials is an
  `AnonymousPrincipal`, for what anyone may do.
- An operation declares only reads unless it says otherwise, and runs in a `read only` transaction: an undeclared write
  is `effects.undeclared`, refused by Postgres. What it sends from its handler is what it does: an operation sent there
  declares no effect its sender doesn't (a read sends reads; only an `External` one sends an `External` one), and a sender
  that may be run again sends nothing that may not, since its repeat would send it again; a process, which runs at least
  once, sends only what may run again. A check (an access policy, an admission) decides and doesn't act: it holds nothing
  that acts (LEVEE117), what it sends is held as a read's is, and a job is enqueued or a process started only from the
  handler that's running. A task a handler or a check left running after it ended sends nothing. Each is a bug, answered
  `internal` before the sent operation's handler runs.
- Every operation declares one scope (LEVEE106): its input's (`IScopedOperation`), its caller's (`CallerScoped = true`, from
  a principal that is an `IScopedPrincipal`: an API key issued to one tenant), none (`Unscoped = true`: it sees no tenant's
  rows, only `Shared` tables), or every scope (`Platform = true`). The
  dispatcher refuses a missing or blank scope key. A caller-scoped job runs in the scope its enqueuer was authorized in; an input-scoped job, in the scope its input names;
  an unscoped job, in no scope; a platform job, at platform scope. `ScopeKey` sets `levee.scope` for the
  transaction, and `LeveeSchema.Isolation(table, column)` is the RLS policy that holds a table to it (`Shared(table)` for one every scope
  reads); a table the app's context maps without a policy, or a view it maps that reads one, fails before the first operation. Platform scope
  (`levee.platform`) sees every row, so the access policy decides who may run a platform operation
  (`AccessRequest.Operation.Platform`).
- Every write is audited in the operation's own transaction (`levee_audit`, append-only, `[Secret]` and `[Personal]`
  inputs redacted, a mark on an abstract or interface member holding for the property that implements it (an explicit
  implementation returning another property doesn't carry it: mark that one): an append-only record can never forget personal data, so it never holds it).
  A mark only the value's own type carries is seen when the member is written through an interface or is virtual, and not
  when the app's options set a `ReferenceHandler`: mark the member where the contract declares it. Denial logs name the
  operation and the reason, not the caller.
  `[Secret]` is property-only: on a positional record it's `[property: Secret]`, and a bare one doesn't compile.
  Each record names the aggregates its write saved (a root keyed by one uuid or integer), so `IAggregateHistory` answers who changed one, and when
  (`history.OfAsync(order.Id, ct)`), without a table of the app's own ([docs/postgres.md](docs/postgres.md)).
- A job is an operation: `jobs.EnqueueAsync(new CreateNote(...))` is authorized as the caller, commits or rolls back
  with the caller's transaction, and runs through the dispatcher as a `JobPrincipal` for the caller (the audit names
  them; the access policy decides again). Jobs run at least once, so an operation declaring `Idempotency.None` can't be
  enqueued, nor one with a `[Secret]` anywhere in its input (job inputs are stored) unless jobs seal them
  ([docs/jobs.md](docs/jobs.md)).
- A process (`IProcess<TInput>`) resumes through its steps: `context.StepAsync(name, run, ct)` records each one's
  success, so a later run gets it back instead of doing it again, and every write it sends is held to its attempt.
- Oxbow is enlisted in the unit of work (`AddLeveeOxbow()`): the app's own job kinds, through the scoped `IOxbowClient`,
  commit or roll back with the operation too. `.AddLeveeJobs()` adds operations as jobs on top.
- `Internal = true`: the platform's own operations (sign-in, bootstrap), through the same pipeline, never projected. The
  dispatcher's `FromClient` methods, which every projection uses, refuse them; in-process calls and jobs reach them.
- A subscription (`ISubscription<TItem>`, `ISubscriptionHandler`) is declared like an operation, scoped, authorized and
  admitted as it opens and, by the HTTP projection, rechecked while it streams, holds no transaction, and is projected as server-sent events
  ([docs/subscriptions.md](docs/subscriptions.md)).
- Jobs with `[Secret]` inputs are sealed at rest with Oxbow's args encryption: `AddLeveeJobs(sealSecrets: true)` and
  `AddArgsEncryption()`. Without it they're refused.
- `OperationContext.Now` is the handler's one time, at Postgres's microseconds. The audit's own time is the database's
  `now()`, so a caller can't backdate it.
- Every aggregate root has a version, Postgres's `xmin`, mapped by `configurationBuilder.AddLeveeConventions()` in the
  context's `ConfigureConventions`: two operations changing one aggregate at once can't both commit (409 `store.stale`).
  A part that needs a table is a child row of its own table in one collection of its root
  (`HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired()`, a unique index on it), loaded with the
  root and held to its scope, and any change to one writes its root's row first, so a change anywhere in the aggregate
  is a change of the root ([docs/postgres.md](docs/postgres.md)); a value with no constraint of its own is a complex type
  on the root's row. An edit held to what its caller saw is an `IVersionedOperation<TId>`, which names
  the one root it changes (`RootId`, of the type that root alone is keyed by) and the version its caller saw
  (`ExpectedVersion`, a view's `Version`, read from `uint Version { get; private set; }` on the root): the root loaded
  at any other version is refused (409 `store.stale`) before the handler acts on it, and compared again as it's written.
  `IFlush` writes it inside the operation, so the view carries the version just written.
- A write is retryable with an idempotency key (`SendAsync(operation, principal, key, ct)`, the `Idempotency-Key`
  header): sent again, it answers the first result instead of writing twice, and equal requests at once make one write.
  A result carrying a `[Secret]` isn't kept, so its repeat is `idempotency.replayed`.
- Only the dispatcher commits, but an adapter may flush: `IFlush` sends pending writes inside the open transaction, so a
  later query or set-based statement sees them, and refuses outside an operation. `SaveChanges` stays banned (LEVEE004).
- Jobs run for whoever enqueued them: register an `IJobPrincipals` to turn that subject back into the app's own principal.
  A process runs jobs only from the queues it works (`o.Queues["default"]`): one that works none only enqueues, and may
  enqueue kinds other processes work, so its jobs run only where a process works their queue.
- A test over an app with a Composition project adds its own operations on top: `AddLeveeOperations(...)` then the
  generated `AddLeveeTestOperations()`. Only generated code builds the catalog (LEVEE020).
- An app's own attributes marked `[OperationMetadata]` are captured into the catalog (`descriptor.Get<T>()`) and shown by
  `GET /ops` beside each operation's input and result schemas.
- A Contracts project carries its own catalog for clients: `<AssemblyName>.LeveeCatalog.Catalog`, every operation it
  declares but the internal ones, with their metadata and errors. A CLI, an MCP server or an app's access check reads the
  contract from it, offline, without the application.
- `IOperationOutcome` is told how every operation ended, after its unit of work committed or rolled back, with the input
  as the audit keeps it. It runs as no call's: what it keeps, it keeps by dispatching an operation of its own.

## Failures

A handler returns a failure, never throws one: `Result<T>` holds a value or an `Error` (a closed `ErrorKind`, a dotted
`Code` a client branches on, a `Message` for a person). An outcome the domain expects that isn't a failure (a refusal that
must be recorded, a declined application) is part of the result type.

- **Declared.** `[Operation(..., Errors = ["notes.too_long"])]` lists what the handler fails with: the catalog shows it
  beside the input and result, and a literal code the handler doesn't declare fails the build (LEVEE110). Levee's own
  codes (`LeveeErrors`) come on top of every operation's. A code the build can't see (from a domain method, a helper)
  is logged when returned undeclared; tests set `RefuseUndeclaredErrors` to fail on it instead.
- **Refusals.** The access policy and admissions declare what they refuse with (`[Refuses(...)]`, LEVEE111); the
  catalog lists those once, for every operation (`OperationCatalog.Refusals`, `refusals` in `GET /ops`).
- **Bugs.** A handler that throws is `internal`: the dispatcher rolls back, logs the exception once under the trace,
  tells `IOperationOutcome`, and answers with nothing but the trace to quote. A subscription that throws mid-stream ends
  with `OperationFailedException` (over HTTP, a last `error` event).
- **Retries.** `Error.Transient` (`Unavailable` and `internal`) means the same call may succeed later: jobs retry it with
  Oxbow's backoff, or after the error's own `RetryAfter` when it has one, and cancel on anything else. The store's contention (serialization failures, deadlocks) and an
  unreachable database are `Unavailable`. `Error.Unavailable(code, message, retryAfter)` carries a vendor's wait. A vendor's own failures, through `Levee.Http`, are Levee's `provider.*` codes, transient wherever sending again may help, since every action is safe to send again.
- **Fields.** `Error.Validation(code, message, fields)` says what's wrong with each field by its path; malformed input
  names the field it broke on.
- **Over HTTP**, every failure is `application/problem+json` (RFC 9457), a bug in a policy, an admission, an input's own
  validation or the host's own identity lookup included: `title`, `status`, `detail`, `code`, `kind`,
  `transient`, `trace` and, for validation, `errors` by field. `Unavailable` with a wait sets `Retry-After`.

## MCP

[docs/mcp.md](docs/mcp.md) has the options.

```csharp
services.AddMcpServer()
    .WithHttpTransport()                                  // or stdio, in-process for an agent's turn
    .WithLeveeOperations(request => Principals.Of(request.User), include: d => d.Get<AgentTool>() is not null);
```

`WithLeveeOperations(o => ...)` takes the rest: `BoundInputs` and `Bind` for inputs the server supplies rather than the
model (a turn's id: out of the schema, filled on every call), `Render` for a result that's better as other content (an
image), and `Send` with `Catalog` for an MCP server with no dispatcher of its own, sending to the app's `/ops`.

One tool per operation a client may call (not internal, answering once), named by a fixed rule: `notes.create` is
`notes_create`, and two operations that would share a name fail at startup. Each tool carries its input schema and
hints (read-only, idempotent, destructive, open-world) from the contract. A call goes through the dispatcher's client
path as the principal `WithLeveeOperations` resolves; a failure answers as an error with the same problem body
(`ProblemView`) HTTP sends. Like `/ops`, it's the platform's own surface, for its agents.

Projections an app writes itself (typed REST routes, a webhook) answer failures through `LeveeProblems`, exactly as
`MapLeveeOperations` does.

## Postgres

The owner runs `LeveeSchema.Sql` (or `migrationBuilder.AddLeveeSchema()`) and each table's `Isolation` or `Shared`; the app connects
as a role that is not a superuser, owns nothing and doesn't bypass RLS, with what `LeveeSchema.Grants(role)` gives it:
exactly the tables a Levee policy holds, so a table without one is unreachable, whatever names it. That
role adds to the audit only through `levee_audit_write`, which stamps its own time, so it can't change, remove or backdate a
record. The app's context refuses any command outside an operation, and a table or view it maps that row-level security
doesn't hold. [docs/postgres.md](docs/postgres.md) has the setup,
and [the trust model](docs/decisions.md#trust-model) where the guarantees stop.

Tests split three ways. An aggregate is tested in memory; a handler directly, with fakes of its ports; the pipeline
against Postgres, since what it guarantees lives there. `Levee.Testing` starts one as production has it:

```csharp
await using var postgres = await LeveePostgres.StartAsync(new()
{
    Migrate = async (owner, ct) => { await using var db = new AppDbContext(Options(owner)); await db.Database.MigrateAsync(ct); },
    Sql = LeveeSchema.Isolation("notes", "tenant_id", "uuid"),
    Jobs = true,                                    // Oxbow's tables and grants, for an app that registers AddLeveeOxbow
});
// postgres.App: the app's role, for AddLeveePostgres<AppDbContext>(); postgres.Owner: past row-level security.
```

`Migrate` is the owner's, as the app's Tool runs it: EF's migrations, or SQL files over the owner's connection string.
`LeveeSchema = false` and `JobsSchema = false` leave Levee's schema and Oxbow's tables to it, each on its own. `Grants`
follows Levee's (and Oxbow's), and `Database` names the database as the app's own owner SQL does. A second container (a
mail sink) is the fixture's own, beside it. `dotnet levee new`'s `tests/<Name>.Tests/PipelineFixture.cs` starts the Host's
own composition on it (`WebApplicationFactory<Entry>`), one for every pipeline test, and sends the scaffold's operation
through the dispatcher.

## Telemetry

The dispatcher's spans and a metric, through .NET's own `ActivitySource` and `Meter`, with no OpenTelemetry dependency:
the app's exporter subscribes to `LeveeTelemetry.ActivitySourceName` and `LeveeTelemetry.MeterName` (`dotnet levee new`'s
Host does, over OTLP). A request's span names its route, never a value in its path. A span per call says
who refused it (the access policy, or which admission), whether its handler ran, and its transaction's outcome as the
store confirmed it (`unknown` when COMMIT's answer was lost); only a bug is an error. `levee.operation.duration` is in
seconds, by operation and outcome, every dimension bounded by the catalog. A job's span links to the one that enqueued
it. Aspire's dashboard is the local experience: an agent reads the trace a problem quotes with
`aspire otel spans --trace-id <id> --format Json` ([docs/telemetry.md](docs/telemetry.md)).

## Rules

Every message says what's wrong, then `Fix:` and the conventional shape, then `(dotnet levee explain LEVEEnnn)`: the
build output alone is enough to write it right. [docs/rules.md](docs/rules.md) is the long form `explain` prints.

| ID | Rule |
|---|---|
| LEVEE001 | A project that references Levee declares its `LeveeRole`. |
| LEVEE002 | A role references only the roles it may (table above), and `Levee.Http` only where a vendor is reached (Adapter, Infrastructure) or what does is composed. |
| LEVEE003 | No `DateTime.Now`/`UtcNow`/`Today` or `DateTimeOffset.Now`/`UtcNow` outside tests; `Guid.CreateVersion7()` with no time; `TimeProvider.System` only where the app composes (Composition, Host, Tool); no `TimeProvider` or `IClock` held by a handler, whose time is `OperationContext.Now`. |
| LEVEE004 | No `SaveChanges`, transaction control, `Commit`/`Rollback`, or opening or committing Levee's unit of work outside tests: the dispatcher commits. |
| LEVEE005 | No service location (`GetService`, keyed services, `ActivatorUtilities`) outside where the app composes (Composition, Host, Tool) or tests. |
| LEVEE006 | A Levee rule is suppressed only beside the code with a reason: `Justification`, or a `// reason` on the pragma. Never project-wide: an assembly attribute, `NoWarn`, a ruleset, or an `.editorconfig` or global config severity fails the build. Not configurable itself. |
| LEVEE007 | In a Domain project, an aggregate root's state, collections included, is changeable only from inside it. |
| LEVEE008 | Kernel, Contracts, Domain and Application reference only the BCL, abstractions, Levee and `LeveeAllowedReferences`; never hosting. |
| LEVEE009 | Nothing referenced uses Levee without having been built with its analyzers (`ExcludeAssets="analyzers"`). |
| LEVEE010 | Ports (`[Port]`, repositories) are declared in Application. |
| LEVEE011 | A port is implemented only in an Adapter project, and an adapter implements nothing of Application's but ports. |
| LEVEE012 | Kernel, Contracts, Domain and Application do no I/O: no HTTP, sockets, files, databases, processes, console or environment. Naming an exception or an enum isn't I/O. |
| LEVEE013 | A Host names or holds nothing of Application's or Domain's (`var` included): it reaches them through the dispatcher. |
| LEVEE014 | A Composition project's public surface is extension methods that register and map, taking and returning none of Application's, Domain's or an adapter's types. |
| LEVEE015 | Composition wires the application (constructs, binds, registers) and never calls into it, delegates included: what it maps goes through the dispatcher. |
| LEVEE016 | An Application or Domain type implements no Kernel, Contracts or package interface (Levee's and its own ports' aside), and derives from no shared abstract class: it's reached only through operations. |
| LEVEE017 | A Tool is an executable nothing references. |
| LEVEE018 | No connection of its own (`new NpgsqlConnection`, a data source, a context factory) outside a Tool: data is reached through the operation's unit of work. |
| LEVEE019 | Aggregate roots live in Domain. |
| LEVEE020 | Only generated code builds the catalog: no descriptor, catalog or catalog part by hand outside tests. |
| LEVEE021 | A principal is made and held only where the app composes (Composition, Host, Tool): Kernel, Contracts, Domain, Application and adapters act as the caller their context names, and a Projection as the caller its `Map` extension's delegate makes. A process sends through its `ProcessContext`, never the `Dispatcher`. |
| LEVEE022 | No SQL names `levee_signals`: a change signal is raised with `IChangeSignals.RaiseAsync` and watched with `WatchAsync`. |
| LEVEE023 | An Adapter or Infrastructure project makes, asks for, holds or sends through no `HttpClient` of its own: a vendor is called through its typed provider client, which sends only from its declared actions, each repeating safely or by a key it's handed, and its bodies the vendor's records. |
| LEVEE101–103 | Every operation has exactly one handler, and names are unique (checked where the catalog is built). |
| LEVEE104 | An operation is a public top-level class with `[Operation(name, access)]` and `IOperation<T>`; names are lowercase and dotted. |
| LEVEE105 | An operation with effects declares its idempotency; one acting outside the platform is `Idempotent`. |
| LEVEE106 | An operation is scoped or declared platform-wide, never neither or both. |
| LEVEE107 | Every port the Host sees has an adapter. |
| LEVEE108 | A port is bound one way: one unnamed adapter, or named adapters chosen by its `SelectedBy` setting. |
| LEVEE109 | An `[Adapter]` adapts a port. |
| LEVEE110 | A handler fails only with the codes its operation declares (or Levee's own). |
| LEVEE111 | An access policy or admission refuses only with the codes its `[Refuses]` declares; the catalog lists them once. |
| LEVEE112 | Every process input has one `IProcess<TInput>` across the composed app (checked where the catalog is built). |
| LEVEE113 | An access policy reads the key of the scope it authorizes (`AccessRequest.Scope.Key`), not only whether it's the platform's: it decides who may act in which tenant. |
| LEVEE114 | An `IVersionedOperation` declares a write and names the root it edits (`IVersionedOperation<TId>`): that root is held to the version its caller saw. |
| LEVEE115 | A process's input and a step's result, which a job keeps and reads back, are in the contract language. |
| LEVEE116 | A read's result (a subscription's item) holds no `[Secret]`, which is shown once, by the write that makes it: personal data is `[Personal]`. |
| LEVEE118 | An adapter's setup (`[AdapterSetup]`) is an internal static method of its Adapter project taking `(IServiceCollection, IConfiguration)`: its project's generated registration calls it wherever the app composes, and nothing else can. |
| LEVEE117 | An access policy or an admission holds nothing that acts (the dispatcher, `IJobs`, Oxbow's client, a vendor's provider client) nor resolves services as it runs, directly or through the app's classes and ports it holds: a check decides, the handler acts. |

## Decisions

[docs/decisions.md](docs/decisions.md): what consumers asked for, what Levee did, and why, including what it declined.

## Build

```sh
dotnet build Levee.slnx
dotnet test Levee.slnx      # the integration tests need Docker
dotnet pack Levee.slnx -c Release -o artifacts
```
