# Operations & the pipeline

## Levee decides

Every call is a declared operation, sent through one pipeline that authorizes, scopes, opens the unit of work, runs the
handler, audits and commits, so authorization, isolation and the audit each live in one place. HTTP, MCP and jobs are
ways into that pipeline, never around it.

## You write

A contract in Contracts: its name, who may call it (`Access`, the app's vocabulary), its scope, what it does and how a
repeat is answered, and the codes it fails with.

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

Its handler in Application, which changes state and returns; it never saves or commits.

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

The Host composes what the generator wrote:

<!-- snippet: host -->
```csharp
builder.Services.AddLeveeOperations(builder.Configuration); // generated: the catalog, the dispatcher, every handler and adapter, ports bound
builder.Services.AddLeveePostgres<AppDbContext>();          // the unit of work
builder.Services.AddLeveeOxbow(                            // Oxbow in the operation's transaction, enqueued as the runtime role;
        _ => NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("Jobs")!), // its queue worked as the jobs role, never the app's
        o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 })
    .AddLeveeJobs()                                         // IJobs on top. A process that works no queue runs none of its jobs
    .AddDrains(builder.Configuration);                      // product events, to the app's drains
builder.Services.AddSingleton<IAccessPolicy, AccessPolicy>(); // required: the app's authorization

var app = builder.Build();
app.MapLeveeOperations(Authentication.Principal);           // the caller, from the request: the app's authentication
```
<!-- end-snippet -->

`generate` asks up front for everything the build would otherwise refuse (scope, idempotency of a write) and what the
scaffolded app's tests check (a summary),
never overwrites, and writes a handler that answers `not_implemented` until it's written. `generate adapter` reads a port's
signatures from its build and writes a vendor's adapter over `Levee.Http`, set up and selected, with a test over a fake of
the vendor's wire that's red until the mapping is written; it previews the diff until `--write` ([docs/providers.md](providers.md#scaffolding-an-adapter)). `db` prints; migrations
stay the app's.

## An operation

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
  A mark only the value's own type carries is seen when the member is written through an interface or is virtual: mark
  the member where the contract declares it. Denial logs name the operation and the reason, not the caller.
  `[Secret]` is property-only: on a positional record it's `[property: Secret]`, and a bare one doesn't compile.
  Each record names the aggregates its write saved (a root keyed by one uuid or integer), so `IAggregateHistory` answers who changed one, and when
  (`history.OfAsync(order.Id, ct)`), without a table of the app's own ([Postgres & RLS](postgres.md)).
- A job is an operation: `jobs.EnqueueAsync(new CreateNote(...))` is authorized as the caller, commits or rolls back
  with the caller's transaction, and runs through the dispatcher as a `JobPrincipal` for the caller (the audit names
  them; the access policy decides again). Jobs run at least once, so an operation declaring `Idempotency.None` can't be
  enqueued, nor one with a `[Secret]` anywhere in its input (job inputs are stored) unless jobs seal them
  ([Jobs & processes](jobs.md)).
- A process (`IProcess<TInput>`) resumes through its steps: `context.StepAsync(name, run, ct)` records each one's
  success, so a later run gets it back instead of doing it again, and every write it sends is held to its attempt.
- Oxbow is enlisted in the unit of work (`AddLeveeOxbow(jobs)`): `IJobs` enqueues as the app's role in the operation's
  transaction, and Oxbow works the queue as the jobs role, on its own data source ([the jobs role](jobs.md#the-jobs-role)).
  `.AddLeveeJobs()` adds operations as jobs on top; Oxbow's client is no app code's (LEVEE018).
- `Internal = true`: the platform's own operations (sign-in, bootstrap), through the same pipeline, never projected. The
  dispatcher's `FromClient` methods, which every projection uses, refuse them; in-process calls and jobs reach them.
- A subscription (`ISubscription<TItem>`, `ISubscriptionHandler`) is declared like an operation, scoped, authorized and
  admitted as it opens and, by the HTTP projection, rechecked while it streams, holds no transaction, and is projected as server-sent events
  ([Subscriptions](subscriptions.md)).
- Jobs with `[Secret]` inputs are sealed at rest with Oxbow's args encryption: `AddLeveeJobs(sealSecrets: true)` and
  `AddArgsEncryption()`. Without it they're refused.
- `OperationContext.Now` is the handler's one time, at Postgres's microseconds. The audit's own time is the database's
  `now()`, so a caller can't backdate it.
- Every aggregate root has a version, Postgres's `xmin`, mapped by `configurationBuilder.AddLeveeConventions()` in the
  context's `ConfigureConventions`: two operations changing one aggregate at once can't both commit (409 `store.stale`).
  A part that needs a table is a child row of its own table in one collection of its root
  (`HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired()`, a unique index on it), loaded with the
  root and held to its scope, and any change to one writes its root's row first, so a change anywhere in the aggregate
  is a change of the root ([Postgres & RLS](postgres.md)); a value with no constraint of its own is a complex type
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

## What holds it

- **The build:** an operation is a public record with `[Operation]` (LEVEE104), declares its idempotency when it writes
  (LEVEE105) and exactly one scope (LEVEE106), has exactly one handler (LEVEE101–103), and fails only with the codes it
  declares (LEVEE110). Only the dispatcher saves and commits (LEVEE004), nothing locates services (LEVEE005), and only
  where the app composes is a principal made (LEVEE021). The [rules](rules.md) have each one's why and shape.
- **Startup:** a port whose setting names no adapter of its stops the Host as it starts, naming each one that's wrong;
  the [startup checks](reference/startup-checks.md) list what Levee refuses as it starts.
- **The database:** an operation that declares no write runs in a `read only` transaction, a write outside its scope
  fails row-level security, and its audit record commits with it ([Postgres & RLS](postgres.md#per-operation)).

## Your choice

`IAccessPolicy` decides who may run what, once, before the unit of work opens; an `IAdmission` is a check that needs the
transaction (a membership row, a lease). Both live where the app composes, and declare what they refuse with
(`[Refuses]`). Everything else about the pipeline is Levee's.

## Not here

- [A hand-built HTTP envelope for the app's own clients](decisions/own-clients-use-map-levee-operations.md): `MapLeveeOperations`.
- [Reading tables before there's a caller](decisions/reads-before-a-caller-are-internal-operations.md): internal operations.
- [A paid vendor call's record that outlives a rollback](decisions/vendor-call-record-as-internal-operation.md): an
  internal operation of its own.
- [Helpers and constants public from Composition](decisions/composition-exposes-only-registration.md): only registration.
