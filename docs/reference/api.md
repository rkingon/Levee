# API

<!-- generated from each package's PublicAPI.Shipped.txt and PublicAPI.Unshipped.txt, with the summaries of its XML docs by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

Every public type and member of each package, as the package declares it: the signature as its `PublicAPI.*.txt`
tracks it (`!` a reference that's never null, `?` one that may be), and its summary. A record's own members
(equality, `Deconstruct`, `<Clone>$`, `ToString`) are left out. The guides say what to write; this is what's
there to write it with.

## Levee

**`Levee.AccessRequest`**

- `AccessRequest(Levee.Principal! Principal, Levee.OperationDescriptor! Operation, Levee.IOperation! Input, Levee.WorkScope! Scope) -> void`
- `Input { get; init; } -> Levee.IOperation!`
- `Operation { get; init; } -> Levee.OperationDescriptor!`
- `Principal { get; init; } -> Levee.Principal!`
- `Scope { get; init; } -> Levee.WorkScope!`

**`Levee.AdapterAttribute`**: Names an adapter of a port that is `PortAttribute.SelectedBy` a setting, or sets its lifetime. An unnamed, scoped adapter needs no attribute.

- `AdapterAttribute(string? name = null) -> void`
- `Lifetime { get; set; } -> Levee.AdapterLifetime`
- `Name { get; } -> string?`

**`Levee.AdapterLifetime`**

- `Scoped = 0 -> Levee.AdapterLifetime`: One per operation, sharing its unit of work. The default.
- `Singleton = 1 -> Levee.AdapterLifetime`: One per process: a connection held open, a listener, a key.
- `Transient = 2 -> Levee.AdapterLifetime`

**`Levee.AdapterSetupAttribute`**: An adapter's own setup beyond its ports (a provider's typed client, its options, a vendor's SDK): an internal static method of an Adapter project taking the services and the configuration, which the project's generated registration calls wherever the app composes (a Host, a Composition, a Tool, a test), so nothing calls it by hand (LEVEE118).

- `AdapterSetupAttribute() -> void`

**`Levee.Adapters<TPort>`**: Registered by the generated composition for every set with named adapters.

- `Adapters(System.IServiceProvider! services, System.Collections.Generic.IReadOnlyCollection<string!>! names) -> void`
- `Get(string! name) -> TPort!`
- `Names { get; } -> System.Collections.Generic.IReadOnlyCollection<string!>!`

**`Levee.AggregateChange`**: One committed write of an aggregate: when, by whom (the principal's subject), and through which operation.

- `AggregateChange(System.DateTimeOffset At, string! Subject, string! Operation) -> void`
- `At { get; init; } -> System.DateTimeOffset`
- `Operation { get; init; } -> string!`
- `Subject { get; init; } -> string!`

**`Levee.AnonymousPrincipal`**: A caller with no credentials, for what anyone may do (a customer's shared link, a sign-in). The access policy decides what that is, within what's in no one's scope (`Unscoped`); an operation that runs in its caller's own scope, or across every scope, answers it `ErrorKind.Unauthenticated`, since what it lacks is credentials, not permission.

- `AnonymousPrincipal() -> void`
- `override Credential { get; } -> Levee.CredentialKind?`
- `override Kind { get; } -> Levee.SubjectKind`

**`Levee.BilledOutcome`**: How a billed send ended, as far as the app knows.

- `Answered = 1 -> Levee.BilledOutcome`: The vendor answered, with `BilledSend.Status`.
- `Failed = 2 -> Levee.BilledOutcome`: It failed without an answer; `BilledSend.MayHaveReached` says whether it may have been received.
- `Unknown = 0 -> Levee.BilledOutcome`: No outcome was recorded: still in flight, or the process stopped (or its outcome's write failed) after it was recorded. It may have reached the vendor.
- `Unsent = 3 -> Levee.BilledOutcome`: Answered before anything reached the wire (a handler of the app's, from its cache): the vendor never received it.

**`Levee.BilledSend`**: One billed send: its id (sent to the vendor in the action's `SendIdHeader`, where it names one), when it was recorded, which action of which provider, the operation and the principal's subject it was sent for, and how it ended.

- `Action { get; init; } -> string!`: The action's name, as `[ProviderAction]` declares it.
- `At { get; init; } -> System.DateTimeOffset`: When its record committed, just before it was sent.
- `BilledSend(System.Guid Id, System.DateTimeOffset At, string! Provider, string! Action, string! Operation, string! Subject, Levee.BilledOutcome Outcome, int? Status, string? Failure, bool MayHaveReached, System.TimeSpan? Elapsed) -> void`
- `Connection { get; init; } -> string?`: The connection it was authenticated with, as its credential named it (`ProviderCredential`): the app's id for a credential (a tenant's own, the platform's), never the credential; null when it was sent with the provider's own credentials.
- `Elapsed { get; init; } -> System.TimeSpan?`: From its record to its outcome, when its outcome was recorded.
- `Failure { get; init; } -> string?`: Levee's code for how it failed (`provider.unavailable`, `operation.cancelled`, `internal`), when it did.
- `Id { get; init; } -> System.Guid`: The send's id, which its logs carry as the call's id.
- `MayHaveReached { get; init; } -> bool`: Whether the vendor may have received it, and so may bill it: true unless nothing of it was handed to the wire.
- `Operation { get; init; } -> string!`: The operation whose handler sent it.
- `Outcome { get; init; } -> Levee.BilledOutcome`: How it ended, as far as the app knows.
- `Provider { get; init; } -> string!`: The provider's name, as `[Provider]` declares it.
- `Status { get; init; } -> int?`: The vendor's status, when it answered.
- `Subject { get; init; } -> string!`: Who that operation ran for (`Principal.Subject`).

**`Levee.ChangeSignal`**: That something of `ChangeSignal.Kind` changed, in `ChangeSignal.Scope`: a hint to read again, never the data.

- `ChangeSignal(string! Kind, string? Key, string? Scope) -> void`
- `Key { get; init; } -> string?`
- `Kind { get; init; } -> string!`
- `Scope { get; init; } -> string?`

**`Levee.CredentialKind`**: How a caller proved who it is, as Levee records it: a closed set, so what's recorded means the same in every app and every release. Four, as they differ in what an analyst asks of them: no proof at all; a person's interactive session (a cookie the host can revoke); a key issued to a client or a tenant (long-lived, a machine's); a token minted by an identity provider or a link (a bearer's, short-lived, scoped). The platform acting on its own presents none.

- `ApiKey = 2 -> Levee.CredentialKind`
- `None = 0 -> Levee.CredentialKind`
- `Session = 1 -> Levee.CredentialKind`
- `Token = 3 -> Levee.CredentialKind`

**`Levee.Dispatcher`**: Every operation, from every client and job, goes through here: find its contract, authorize the principal, open a unit of work scoped and read-only as the contract says, admit, run its one handler, audit, commit. Each call gets its own DI scope, shared by the unit of work and the handler. A subscription is authorized and scoped the same way as it opens. In-process callers (the host, jobs) reach internal operations; clients reach them only through the `FromClient` methods, which refuse them.

- `Catalog { get; } -> Levee.OperationCatalog!`
- `Dispatcher(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory! scopes, Levee.OperationCatalog! catalog, Levee.IAccessPolicy! access, Levee.LeveeOptions! options, System.TimeProvider! time, Microsoft.Extensions.Logging.ILogger<Levee.Dispatcher!>! log) -> void`
- `SendAsync<TResult>(Levee.IOperation<TResult>! operation, Levee.Principal! principal, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`
- `SendAsync<TResult>(Levee.IOperation<TResult>! operation, Levee.Principal! principal, string? idempotencyKey, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`
- `static readonly Source -> System.Diagnostics.ActivitySource!`
- `SubscribeAsync<TItem>(Levee.ISubscription<TItem>! subscription, Levee.Principal! principal, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<System.Collections.Generic.IAsyncEnumerable<TItem>!>>!`

**`Levee.DrainFilter`**: What one drain takes, applied before anything is buffered or sent to it, so what it doesn't take costs it nothing. Each selector narrows: operations and declared events by their type (`DrainFilter.On`), never a name, the source, the outcome, and a predicate for the app's own conditions. A filter only narrows: every event is redacted before it's built, so no drain sees what the audit doesn't keep.

- `Committed() -> Levee.DrainFilter!`: Only what the audit holds: no observed event is built for this drain, nor buffered.
- `DrainFilter() -> void`
- `Observed() -> Levee.DrainFilter!`: Only what's observed in the process.
- `On<T>() -> Levee.DrainFilter!`
- `Outcomes(params Levee.ProductEventOutcome[]! outcomes) -> Levee.DrainFilter!`: Only calls that ended one of these ways.
- `Where(System.Func<Levee.ProductEvent!, bool>! predicate) -> Levee.DrainFilter!`: The app's own condition (a scope): ask `ProductEvent.Is`, never a name.
- `WithoutSubjects(params Levee.SubjectKind[]! kinds) -> Levee.DrainFilter!`: Not what these kinds of subject did: `SubjectKind.Operator` leaves the platform's own operators (the company's staff, acting in a customer's scope) out of what the product's users did, as their principal declares them, never a flag of the app's own. An event no principal ran (an unauthenticated request's) is kept.

**`Levee.Effects`**

- `External = 4 -> Levee.Effects`: Acts on the world outside the platform's database (a message, a payment, a vendor call), which its rollback doesn't undo, and which everything that runs an operation runs again: so it declares `Idempotency.Idempotent`, always (LEVEE105). Never read-only, even beside `Effects.Read`; and the only operation a vendor's keyed action is sent from.
- `None = 0 -> Levee.Effects`
- `Read = 1 -> Levee.Effects`
- `Write = 2 -> Levee.Effects`

**`Levee.Enqueued`**: The job inserted, or with `Duplicate` the equal one already queued.

- `Duplicate { get; init; } -> bool`
- `Enqueued() -> void`
- `Enqueued(long JobId, bool Duplicate) -> void`
- `JobId { get; init; } -> long`

**`Levee.Error`**: A failure, made only by its factories: `ErrorKind.Internal` is the dispatcher's alone, for a bug, so no code of an app's can answer one, and a kind outside `ErrorKind` (a number cast to it) isn't one at all.

- `Code { get; } -> string!`: Lowercase and dotted, like an operation's name: what a client branches on. An operation declares the codes it fails with (`OperationAttribute.Errors`); Levee's own are `LeveeErrors`.
- `static Conflict(string! code, string! message) -> Levee.Error!`
- `Fields { get; init; } -> System.Collections.Generic.IReadOnlyDictionary<string!, System.Collections.Generic.IReadOnlyList<string!>!>?`: A validation error's detail: what's wrong with each field, by its path in the input (`$.lines[2].amount`).
- `static Forbidden(string! code, string! message) -> Levee.Error!`
- `static InvalidInput(System.Text.Json.JsonException! exception, string? operation = null) -> Levee.Error!`: Input that isn't the operation's wire shape, with the field it broke on.
- `Kind { get; } -> Levee.ErrorKind`: How every projection maps it: a status, whether to retry.
- `Message { get; init; } -> string!`: For a person, never parsed.
- `static NotFound(string! code, string! message) -> Levee.Error!`
- `static Of(Levee.ErrorKind kind, string! code, string! message) -> Levee.Error!`: A failure of `kind`, chosen at run time (mapping a vendor's status, say). Never `ErrorKind.Internal`.
- `RetryAfter { get; init; } -> System.TimeSpan?`: When an `ErrorKind.Unavailable` call may be tried again, if the cause says (a vendor's rate limit).
- `Trace { get; init; } -> string?`: The trace the failure was logged under: what a caller quotes to find it.
- `Transient { get; } -> bool`: The same call, unchanged, may succeed later: a client may retry it, and a job is retried.
- `static Unauthenticated(string! message) -> Levee.Error!`
- `static Unavailable(string! code, string! message) -> Levee.Error!`
- `static Unavailable(string! code, string! message, System.TimeSpan retryAfter) -> Levee.Error!`
- `static Validation(string! code, string! message) -> Levee.Error!`
- `static Validation(string! code, string! message, System.Collections.Generic.IReadOnlyDictionary<string!, System.Collections.Generic.IReadOnlyList<string!>!>! fields) -> Levee.Error!`

**`Levee.ErrorKind`**: The failures every projection maps the same way. A closed set: domain outcomes that aren't failures belong in the result type.

- `Conflict = 2 -> Levee.ErrorKind`
- `Forbidden = 4 -> Levee.ErrorKind`
- `Internal = 6 -> Levee.ErrorKind`: Not a refusal but a bug: the operation threw. Only the dispatcher makes one; the detail stays in its log, under `Error.Trace`.
- `NotFound = 1 -> Levee.ErrorKind`
- `Unauthenticated = 3 -> Levee.ErrorKind`
- `Unavailable = 5 -> Levee.ErrorKind`
- `Validation = 0 -> Levee.ErrorKind`

**`Levee.EventBatch`**: One delivery to a drain. `EventBatch.Id` is stable across retries (the drain, the source, and the batch's first event), so a drain that writes an object per batch keys it by `EventBatch.Id` and a retry after a crash overwrites it rather than adding another. A retried batch may hold more than the one that failed (what committed past it since), never less at its start, so the overwrite is a superset.

- `Drain { get; init; } -> string!`
- `EventBatch(string! Drain, Levee.ProductEventSource Source, System.Collections.Generic.IReadOnlyList<Levee.ProductEvent!>! Events) -> void`
- `Events { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.ProductEvent!>!`
- `Id { get; } -> string!`
- `Source { get; init; } -> Levee.ProductEventSource`

**`Levee.EventsFrom`**: Where a drain starts reading the audit the first time it runs; after that, its cursor says.

- `Beginning = 0 -> Levee.EventsFrom`: Every record the audit holds, the oldest first: a warehouse's backfill.
- `Now = 1 -> Levee.EventsFrom`: Only what commits from its first start: a receiver that acts on what it's sent must never be sent history.

**`Levee.IAccessPolicy`**: The app's authorization, asked once per operation before its unit of work opens. Required: without one, resolving the dispatcher fails, at the first operation. Handlers never check permissions.

- `AuthorizeAsync(Levee.AccessRequest! request, System.Threading.CancellationToken ct) -> System.Threading.Tasks.ValueTask<Levee.Error?>`

**`Levee.IAdapters<TPort>`**: The named adapters of a set (`PortAttribute.Many`), each made only when it's asked for: what a router over them takes (a launcher per workbench, by configuration), instead of locating services.

- `Get(string! name) -> TPort!`: The adapter named `name`; throws naming the others when there's none.
- `Names { get; } -> System.Collections.Generic.IReadOnlyCollection<string!>!`

**`Levee.IAdmission`**: An app's check that needs the operation's own transaction (a membership row, a lease), run after the unit of work opens and before the handler. Registered as scoped; every one is asked, in registration order.

- `AdmitAsync(Levee.IOperation! operation, Levee.OperationContext! context, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Error?>!`

**`Levee.IAggregateHistory`**: Who changed an aggregate, and when, read from the audit: every committed write records the roots its saves wrote. Read in the operation's own transaction and scope, so a tenant reads only its own history.

- `OfAsync<TId>(TId id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.AggregateChange!>!>!`

**`Levee.IAggregateRoot`**: An aggregate's root: the only thing a repository loads or saves, and changed only through its own methods (LEVEE007).

**`Levee.IBilledSends`**: Every send of a billed vendor action (`[ProviderAction(..., Billed = true)]`), as Levee.Http recorded it: each one committed before anything of it left, in a transaction of its own, so neither its operation's rollback nor a crash mid-send loses it. Read in the operation's own transaction and scope, so a tenant reads only its own sends.

- `ListAsync(System.DateTimeOffset from, System.DateTimeOffset to, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.BilledSend!>!>!`: The billed sends recorded from `from` up to `to`, oldest first.

**`Levee.IChangeSignals`**: Change notifications, the store's own: raised inside an operation and delivered when it commits, never if it rolls back; watched by a subscription in the scope it was opened in. A subscription that pushes what changed reads it again through the signal, so a signal carries a kind and a key, never a row. The listening connection is Levee's: an app opens none of its own (LEVEE018).

- `RaiseAsync(string! kind, string? key, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Raises `kind` in the operation's own scope, delivered when it commits. An unscoped operation's is heard only by unscoped watchers; a platform operation has no scope of its own, so it names one with the other overload.
- `RaiseAsync(string! kind, string? key, string! scope, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: As `IChangeSignals.RaiseAsync`, into `scope`: a platform operation's, changing one scope's rows.
- `WatchAsync(string! kind, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IAsyncEnumerable<Levee.ChangeSignal!>!>!`: The signals of `kind` in the subscription's own scope (every scope's, for a platform subscription), as they commit: called from a subscription's handler, scoped by what the dispatcher authorized it for. It returns once Levee is listening, so watch, then read what's there, then follow the signals, and nothing that commits between is missed. A signal whose `ChangeSignal.Key` is null means anything of the kind may have changed (the listening connection dropped and came back, say): read again.

**`Levee.IEventDrain`**: Where product events go: an object store, a vendor's API, a file. Delivered in batches, at least once: a batch that throws is delivered again, so a receiver dedupes on `ProductEvent.EventId`, or keys what it writes by the batch's `EventBatch.Id`. Not in commit order (see docs/events.md): an aggregate's own events are ordered by their versions. Its committed and observed batches are delivered independently, so it may be called for both at once. Levee knows nothing downstream (funnels, identity, consent): a drain only carries the facts.

- `DeliverAsync(Levee.EventBatch! batch, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`

**`Levee.IFlush`**: Sends the operation's pending writes to the store inside its open transaction, so a query or a set-based statement after them sees them. It never commits: the dispatcher commits once, and outside an operation this refuses. What an adapter calls instead of saving. A flush that fails fails the operation, however it's caught: every later flush, and the commit, throws the same failure, so nothing the operation wrote commits.

- `FlushAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`

**`Levee.IJobPrincipals`**: Who a job runs as: given the `JobPrincipal` stored with it (whoever enqueued it), the app's own principal, looked up as it is now. Without one, jobs run as the `JobPrincipal` itself.

- `RestoreAsync(Levee.JobPrincipal! job, System.Threading.CancellationToken ct) -> System.Threading.Tasks.ValueTask<Levee.Principal!>`

**`Levee.IJobs`**: Runs an operation later, as a job. Only from inside an operation: the enqueue is authorized as the current caller, the job is inserted in the current transaction (it commits or rolls back with it), and it runs through the pipeline as a `JobPrincipal` for that caller. Jobs run at least once, so an operation whose repeat isn't safe (`Idempotency.None`) is refused, and so is one carrying a `SecretAttribute` input, at any depth, unless jobs seal their inputs (`AddLeveeJobs(sealSecrets: true)`).

- `EnqueueAsync(Levee.IOperation! operation, Levee.JobOptions? options, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Enqueued>>!`
- `StartAsync<TInput>(TInput input, Levee.JobOptions? options, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Enqueued>!`

**`Levee.IOperation`**

**`Levee.IOperationHandler<TOperation, TResult>`**

- `HandleAsync(TOperation operation, Levee.OperationContext! context, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`

**`Levee.IOperationOutcome`**: Told how every dispatched operation ended, after its unit of work committed or rolled back, in a DI scope of its own: so what it keeps of a refusal isn't rolled back with it. To keep something, it dispatches an operation of its own.

- `RecordAsync(Levee.OperationOutcome! outcome, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`

**`Levee.IOperation<TResult>`**: A capability of the platform. Declared with `OperationAttribute`; handled by exactly one handler.

**`Levee.IProcess<TInput>`**: A process: long-running work an operation starts (an agent's turn that runs for minutes, a backfill between pauses), run as a job, outside any transaction. It reaches the app only by sending operations, as the caller that started it and in the scope it was started in, so each one commits on its own and nothing is held open while it waits. A run that's retried or snoozed starts again from the top, and resumes where it was through its steps (`ProcessContext.StepAsync`): each one done is answered from its record, not done again. Implemented in Application, its I/O through ports; started with `IJobs.StartAsync`.

- `RunAsync(TInput input, Levee.ProcessContext! context, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`

**`Levee.IProviderGrantLease`**: One caller's lease on a grant: what was kept as it was had, and its one write. Disposed, it's let go.

- `Grant { get; } -> byte[]?`: The grant kept as the lease was had, or null when there was none.
- `WriteAsync(byte[]? grant, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Keeps `grant` in place of what was there, or forgets it when null, and lets the lease go. False, and nothing written, when the lease ran out first: another may have had it since and written a newer grant.

**`Levee.IProviderGrantStore`**: Where a vendor's OAuth grants are kept between processes: a connection's refresh token, and the access token last had by it, so every node sends the one token and only one refreshes. What it keeps is opaque to it, and written only under a lease that's one node's at a time, re-read as it's had, and fenced, so a lease that ran out writes nothing. Levee.EntityFrameworkCore's, registered by `AddLeveePostgres`, keeps them in Levee's schema; a store of the app's replaces it, and holds what `ProviderGrantStoreConformance` (Levee.Testing) checks.

- `Durable { get; } -> bool`: Whether what it keeps outlives a process's restart and is the same on every node. A refresh grant needs one that is: a refresh token rotated and then lost is a grant the vendor won't refresh again, and the app's start refuses one that isn't.
- `LeaseAsync(Levee.ProviderGrantKey! key, System.TimeSpan hold, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.IProviderGrantLease!>!`: The lease on `key`'s grant, once it's this caller's alone across every instance of the store: waits while another holds it, and gets it when that one ends or has held it for its whole `hold`. The grant is read again as it's had, so a caller that waited sees what the one before it wrote.
- `ReadAsync(Levee.ProviderGrantKey! key, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<byte[]?>!`: The grant kept under `key`, or null when there's none.

**`Levee.IRepository<TAggregate>`**: A repository exists only for an aggregate root. It's a port: declared in Application, implemented by an adapter.

**`Levee.IScopedOperation`**: An operation that acts inside one scope (a tenant, a household: whatever the app isolates by). Its unit of work sees only that scope's rows. Every operation is scoped or declares `OperationAttribute.Platform` (LEVEE106).

- `ScopeKey { get; } -> string!`: Never null or blank: the dispatcher refuses an operation without its scope.

**`Levee.IScopedPrincipal`**: A principal bound to one scope by its credentials (an API key issued to a tenant): an operation declared `OperationAttribute.CallerScoped` runs in it, so the input needn't, and can't, name another.

- `ScopeKey { get; } -> string!`

**`Levee.ISubscriptionHandler<TSubscription, TItem>`**: Streams a subscription's items, for as long as its caller reads them. It holds no transaction: to read data, dispatch an operation.

- `SubscribeAsync(TSubscription subscription, Levee.SubscriptionContext! context, System.Threading.CancellationToken ct) -> System.Collections.Generic.IAsyncEnumerable<TItem>!`

**`Levee.ISubscription<TItem>`**: A stream of `TItem`: what changed, as it happens. Declared like an operation and authorized and scoped once, as it opens; it only reads, holds no transaction, and is projected as server-sent events.

**`Levee.IVersionedOperation`**: An edit made against the version of an aggregate its caller saw, its precondition: the root it names (`IVersionedOperation.RootId`) loaded at any other version refuses the edit as `LeveeErrors.Stale` before its handler acts on it, and is written only if it's still at that version. Implemented as `IVersionedOperation`, explicitly over positional parameters, as `IScopedOperation` is, on an operation that writes (LEVEE114).

- `ExpectedVersion { get; } -> uint`: The root's version as the caller read it: a view's `Version`.

**`Levee.IVersionedOperation<TId>`**: An `IVersionedOperation` that names the root it edits by that root's own id: the type of its key, which keys that one root alone (a typed id in Kernel, when two roots share a key type). Start refuses an id that keys no root, or more than one.

- `RootId { get; } -> TId`: The id of the one root the edit changes.

**`Levee.Idempotency`**

- `Conflicts = 2 -> Levee.Idempotency`: Repeating it is refused as a conflict (a natural key already taken).
- `Idempotent = 1 -> Levee.Idempotency`: Repeating it leaves the same state.
- `None = 3 -> Levee.Idempotency`
- `Safe = 0 -> Levee.Idempotency`: No effects: retry freely.

**`Levee.JobOptions`**: When and where a job runs. `Unique` skips the insert while an equal job is still to run: the same operation and input, enqueued by the same caller in the same scope, since who it runs as is part of what's stored.

- `JobOptions(System.DateTimeOffset? RunAt = null, string? Queue = null, int? MaxAttempts = null, bool Unique = false) -> void`
- `MaxAttempts { get; init; } -> int?`
- `Queue { get; init; } -> string?`
- `RunAt { get; init; } -> System.DateTimeOffset?`
- `Unique { get; init; } -> bool`

**`Levee.JobPrincipal`**: A job, running for whoever enqueued it: `Principal.Subject` is theirs, so the audit names them, and `JobPrincipal.System` says whether that was the platform itself. The enqueue was authorized as them; the access policy decides again what the job may do now.

- `JobPrincipal(string! Subject, bool System, string? Scope = null) -> void`
- `override Kind { get; } -> Levee.SubjectKind`
- `Scope { get; init; } -> string?`: The scope of the principal that enqueued it, when it carried one: a caller-scoped operation runs there.
- `System { get; init; } -> bool`: Whether that was the platform itself.

**`Levee.JsonLinesEventDrain`**: The reference drain: each batch a file of its own in `directory`, named by its `EventBatch.Id`, one event per line, its members snake_cased (`event_id`). A retried batch overwrites its file, whole, as an object store's drain overwrites its object: for development and tests, or a shipper that collects the directory.

- `DeliverAsync(Levee.EventBatch! batch, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`
- `JsonLinesEventDrain(string! directory) -> void`

**`Levee.LeveeAdaptsAttribute`**: Generated: one per port an adapter in the assembly implements, with the adapter's name if it has one, and its lifetime.

- `LeveeAdaptsAttribute(System.Type! port, string? name, Levee.AdapterLifetime lifetime) -> void`
- `Lifetime { get; } -> Levee.AdapterLifetime`
- `Name { get; } -> string?`
- `Port { get; } -> System.Type!`

**`Levee.LeveeContractAttribute`**: Generated: one per operation the assembly declares, its contract as the wire holds it (each member's name, type, nullability and default, at every depth, and whether a key's retry is answered what was kept), for `dotnet levee catalog` to read from the build without running it. The generator alone knows what the source declares; metadata loses a reference's nullability.

- `Contract { get; } -> string!`: The contract as the catalog's JSON: the input, the result, and every type they reach.
- `LeveeContractAttribute(System.Type! operation, string! contract) -> void`
- `Operation { get; } -> System.Type!`

**`Levee.LeveeErrors`**: The codes Levee fails with itself. Any operation may fail with these, besides those it declares.

- `static All { get; } -> System.Collections.Generic.IReadOnlySet<string!>!`
- `const AnswersOnce = "operation.answers_once" -> string!`: The operation answers once, subscribed to as if it streamed: send it.
- `const AntiforgeryInvalid = "antiforgery.invalid" -> string!`: A web refused a request that isn't a GET without its page's antiforgery token, or with one no longer valid (a sign-in since): reload the page.
- `const CallerChanged = "live.caller_changed" -> string!`: A web ended a live page's stream because the browser's caller isn't the one the page was opened as: signed out, or signed in as someone else since. The page loads again as whoever is signed in now.
- `const CallerUnconfirmed = "caller.unconfirmed" -> string!`: A stream's caller couldn't be confirmed as it was rechecked (an identity lookup that failed or timed out): open it again.
- `const CallerUnscoped = "scope.caller" -> string!`: A caller-scoped operation's caller carries no scope.
- `const Cancelled = "operation.cancelled" -> string!`: The caller cancelled before the operation ended: it was rolled back. What `IOperationOutcome` is told.
- `const Conflict = "conflict" -> string!`: The store refused a duplicate: what a repeated `Idempotency.Conflicts` write gets.
- `const ConstraintViolation = "store.constraint" -> string!`: The store refused the change by one of its rules (a check, a foreign key, a trigger): repeating it can't help.
- `const Contention = "store.contention" -> string!`: Concurrent transactions collided (a serialization failure, a deadlock): try again.
- `const IdempotencyMismatch = "idempotency.mismatch" -> string!`: The idempotency key was sent before with other input: a key names one request.
- `const IdempotencyReplayed = "idempotency.replayed" -> string!`: The request with this idempotency key was done already, and its result isn't kept: it carries a secret, shown once.
- `const Internal = "internal" -> string!`: The operation threw: a bug, logged under the error's trace.
- `const InvalidIdempotencyKey = "idempotency.invalid_key" -> string!`: An idempotency key that isn't one (empty, longer than 255 characters, or holding a control character), or any key an anonymous caller sends: a key is held by a caller who signs in.
- `const InvalidInput = "input.invalid" -> string!`: The input couldn't be read as the operation's (malformed, a member missing or mistyped) or its own validation refused it; the error's fields say where.
- `const InvalidValue = "store.invalid_value" -> string!`: The store refused a value as its column's type: invalid text for the type (a scope key that isn't the policy's uuid), out of range, too long, a malformed date. The rest of SQL's data exceptions are the query's own bug.
- `const NotImplemented = "not_implemented" -> string!`: A generated handler that hasn't been written yet.
- `const ProviderNotConnected = "provider.not_connected" -> string!`: A vendor's OAuth grant for the connection isn't there: none was handed in, it was disconnected, or the vendor refused it (consent withdrawn, a refresh token revoked) and it was forgotten. Repeating it can't help: the connection is made again.
- `const ProviderRateLimited = "provider.rate_limited" -> string!`: A vendor's rate limit refused the call (429): try again after the error's `Error.RetryAfter`, when it said.
- `const ProviderUnavailable = "provider.unavailable" -> string!`: A vendor couldn't be reached, never had the request whole (408), failed (5xx), or didn't answer in time: try again, after the error's `Error.RetryAfter` when the vendor said. Every action of a vendor's is safe to send again, by nature or by its key.
- `const ProviderUnexpectedResponse = "provider.unexpected_response" -> string!`: A vendor answered outside its contract (a status its action doesn't read, a body that isn't its record): repeating it can't help.
- `const ScopeMissing = "scope.missing" -> string!`: An input-scoped operation's scope key is missing or blank.
- `const ScopeUndeclared = "scope.undeclared" -> string!`: The operation declares no scope, or more than one: its contract is wrong (LEVEE106).
- `const ScopeViolation = "scope.violation" -> string!`: A write outside the unit of work's scope.
- `const Stale = "store.stale" -> string!`: An update or delete found no row to change: another write changed it first (a concurrency token), or it isn't the operation's scope's (row-level security hides it). Nothing was written; repeating it as it is can't help.
- `const StoreUnavailable = "store.unavailable" -> string!`: The store couldn't be reached, or timed out: try again.
- `const Streams = "operation.streams" -> string!`: The operation is a subscription, sent as if it answered once: subscribe to it.
- `const Unauthenticated = "unauthenticated" -> string!`: The call has no caller the platform can confirm: no credentials, or ones it doesn't accept.
- `const UndeclaredWrite = "effects.undeclared" -> string!`: A write through a read-only unit of work: the contract or the handler is wrong.
- `const UnknownOperation = "operation.unknown" -> string!`: No operation of that name is in the catalog, or none a client may call.
- `const Unreachable = "platform.unreachable" -> string!`: A client couldn't reach the platform, or what answered wasn't it (a proxy's error page): try again.

**`Levee.LeveeEventAttribute`**: Generated: one per product event the assembly declares (a `ProductEventAttribute` record that isn't an operation), its shape as the audit writes it, for `dotnet levee catalog` to publish and `diff` to hold as it holds an operation's result: the platform writes it, and what reads it downstream was built on the published catalog.

- `Contract { get; } -> string!`: The event as the catalog's JSON: its type, and every type it reaches.
- `Event { get; } -> System.Type!`
- `LeveeEventAttribute(System.Type! event, string! contract) -> void`

**`Levee.LeveeHandlesAttribute`**: Generated: one per handler in the assembly, naming the operation it handles.

- `LeveeHandlesAttribute(System.Type! operation) -> void`
- `Operation { get; } -> System.Type!`

**`Levee.LeveeHeldSecretAttribute`**: Generated: one per type of the assembly whose members a reference assembly drops (those another assembly can't see) hold a `[Secret]`, for the generator compiling against it to count it as the dispatcher, which sees every member, does: whether a contract that reaches the type is `replayable`.

- `LeveeHeldSecretAttribute(System.Type! type, string? wired, string? whole, params int[]! typeParameters) -> void`
- `Type { get; } -> System.Type!`
- `TypeParameters { get; } -> System.Collections.Generic.IReadOnlyList<int>!`
- `Whole { get; } -> string?`
- `Wired { get; } -> string?`

**`Levee.LeveeJson`**: The wire format. Strict on what's sent (unknown members and missing required parameters are refused), and, on what's answered, tolerant of a member a caller doesn't know yet.

- `static Options { get; } -> System.Text.Json.JsonSerializerOptions!`: The contract wire: strict (unknown members refused, nullability and required parameters respected, every member written, numbers as numbers), enums by name, and a value's own JSON its value object's. Nothing configures it: every schema Levee shows is this wire's, so a setting changed would make each of them a promise the wire breaks. What's answered is read with `LeveeJson.Answers`, this wire but for a member its reader doesn't know.

**`Levee.LeveeOptions`**

- `AppVersion { get; set; } -> string?`: The release writing the audit and product events: the entry assembly's informational version by default, so a fact says which build made it, during a rolling deploy too.
- `IdempotencyKeyLifetime { get; set; } -> System.TimeSpan`: How long a write's idempotency key holds, counted from just before its commit (what runs at COMMIT, a deferred constraint, runs inside it): a retry within it gets the first result back; one after it runs as a new request. A process's step's key isn't held to it: it's kept while the process's job's row is in Oxbow's table, in any state.
- `LeveeOptions() -> void`
- `OutcomeTimeout { get; set; } -> System.TimeSpan`: How long the `IOperationOutcome` recorders, together, have to record how an operation ended: built, recording and disposed. The caller waits for them, after the commit too, so past it they're cancelled, logged, and left running, unawaited.
- `RefuseUndeclaredErrors { get; set; } -> bool`: A handler failing with a code its operation doesn't declare is a bug, answered `internal`, rather than only logged. For tests, where every path an assertion takes is checked against the contract; production keeps the code.
- `SubscriptionKeepAlive { get; set; } -> System.TimeSpan`: How often a projection streaming a subscription writes something, so an idle proxy doesn't close it.
- `SubscriptionRecheck { get; set; } -> System.TimeSpan`: How often a projection checks again that a subscription's caller may still read it (a revoked key, a lost membership), ending the stream when not: a subscription is authorized as it opens, and may outlive that.

**`Levee.LeveeRefusesAttribute`**: Generated: one per code an access policy or admission in the assembly declares it refuses with.

- `Code { get; } -> string!`
- `LeveeRefusesAttribute(string! code) -> void`

**`Levee.LeveeRegistrationAttribute`**: Generated: the type whose `Register(IServiceCollection)` adds this assembly's handlers and adapters.

- `LeveeRegistrationAttribute(System.Type! registration) -> void`
- `Registration { get; } -> System.Type!`

**`Levee.LeveeRoleAttribute`**: An assembly's role, emitted by Levee's generator from the project's `LeveeRole`. Read by the role rules (LEVEE002).

- `LeveeRoleAttribute(string! role) -> void`
- `Metadata { get; set; } -> int`: What else the generator that built the assembly publishes on it: 1 from 0.0.1-alpha.4, whose `LeveeHeldSecretAttribute` says which types its reference assembly hides a secret in. Without it (0), none is said, which isn't the same as none held.
- `Role { get; } -> string!`

**`Levee.LeveeServesAttribute`**: Generated on a composition root (the Composition project, or a Host that composes itself): the operations its catalog holds, which a host built on it serves. What `dotnet levee catalog` publishes, where a reference alone would also count a Contracts project the host only calls.

- `LeveeServesAttribute(params System.Type![]! operations) -> void`
- `Operations { get; } -> System.Collections.Generic.IReadOnlyList<System.Type!>!`

**`Levee.LeveeServiceCollectionExtensions`**

- `static AddLevee(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Levee.OperationCatalog! catalog, System.Action<Levee.LeveeOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`: The pipeline over `catalog`. Called by the generated `AddLeveeOperations`, which also registers every handler; the app adds its `IAccessPolicy` and a unit of work (`AddLeveePostgres`).
- `static AddLeveePart(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Collections.Generic.IEnumerable<Levee.OperationDescriptor!>! operations) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`: More operations in the catalog: a test's own, on top of the app's composition. The catalog is the sum of every part; a name in two parts fails when it's first resolved.

**`Levee.LeveeSettingsAttribute`**: Generated: one per settings record in the assembly, with the keys of its secrets, which no committed file may set (LEVEE037).

- `LeveeSettingsAttribute(string! section, params string![]! secrets) -> void`
- `Secrets { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `Section { get; } -> string!`

**`Levee.LeveeTelemetry`**: What an app's exporter subscribes to: Levee's spans and metrics, through .NET's own `ActivitySource` and `Meter`, so no OpenTelemetry package is Levee's to depend on. With OpenTelemetry's SDK: `tracing.AddSource(LeveeTelemetry.ActivitySourceName)` and `metrics.AddMeter(LeveeTelemetry.MeterName)`.

- `const ActivitySourceName = "Levee" -> string!`: The name of `Dispatcher.Source`: a span for every operation sent, subscription opened and stream rechecked.
- `const MeterName = "Levee" -> string!`: The name of Levee's meter: `levee.operation.duration`, in seconds, by operation and outcome.

**`Levee.OperationAttribute`**

- `Access { get; } -> string!`
- `CallerScoped { get; set; } -> bool`: Runs in its caller's scope: the principal's (`IScopedPrincipal`), not one its input names. For a caller whose credentials carry the tenant. One of this, `IScopedOperation`, `OperationAttribute.Platform` or `OperationAttribute.Unscoped` (LEVEE106).
- `Effects { get; set; } -> Levee.Effects`: Only reads, unless declared: an undeclared write fails at the database.
- `Errors { get; set; } -> string![]!`: The codes its handler fails with, lowercase and dotted (`notes.too_long`): its contract, shown to every client. Levee's own (`LeveeErrors`) needn't be. A literal code the handler doesn't declare fails the build (LEVEE110).
- `Idempotency { get; set; } -> Levee.Idempotency`
- `Internal { get; set; } -> bool`: The platform's own: in the catalog and through the pipeline (authorized, scoped, audited) like any other, but never projected to a client (HTTP, MCP): no client can call it. `dotnet levee catalog`, which reads the catalog offline, lists it, marked internal. For what runs before there's a caller (sign-in) or for the platform alone.
- `Name { get; } -> string!`
- `OperationAttribute(string! name, string! access) -> void`
- `Platform { get; set; } -> bool`: Acts across every scope: its unit of work sees every tenant's rows. An operator's, declared, never the default (LEVEE106): what touches no one's rows is `OperationAttribute.Unscoped`.
- `Summary { get; set; } -> string!`
- `Unscoped { get; set; } -> bool`: In no one's scope: its unit of work sees no tenant's rows, only what every scope shares (`LeveeSchema.Shared`). For what anyone may call that reads nothing of a tenant's: a health check, a public lookup.

**`Levee.OperationCatalog`**: Every operation the app offers. The dispatcher, the projections and the jobs all read this one list.

- `All { get; } -> System.Collections.Generic.IReadOnlyList<Levee.OperationDescriptor!>!`
- `Find(System.Type! inputType) -> Levee.OperationDescriptor?`
- `Find(string! name) -> Levee.OperationDescriptor?`
- `OperationCatalog(System.Collections.Generic.IEnumerable<Levee.OperationDescriptor!>! operations, System.Collections.Generic.IEnumerable<string!>? refusals = null) -> void`
- `Refusals { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`: What any operation may be refused with before it runs: the access policy's and admissions' declared codes.

**`Levee.OperationCatalogPart`**: Operations a composition contributes to the catalog: the app's, then a test's own on top.

- `OperationCatalogPart(System.Collections.Generic.IReadOnlyList<Levee.OperationDescriptor!>! operations, System.Collections.Generic.IReadOnlyList<string!>? refusals = null) -> void`
- `Operations { get; } -> System.Collections.Generic.IReadOnlyList<Levee.OperationDescriptor!>!`
- `Refusals { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`

**`Levee.OperationContext`**

- `Descriptor { get; } -> Levee.OperationDescriptor!`
- `NewId() -> System.Guid`: A UUIDv7 at the operation's time, later than every one this operation made before it: ids minted in one operation share its one time, so a 42-bit counter in the version's sequence bits (RFC 9562's method 1, extended into the random bits) keeps them in creation order, and every one carries the operation's own time.
- `Now { get; } -> System.DateTimeOffset`: The operation's one time, at the store's precision (microseconds), so what's written reads back equal.
- `OperationContext(Levee.Principal! principal, Levee.OperationDescriptor! descriptor, Levee.WorkScope! scope, System.DateTimeOffset now) -> void`
- `Principal { get; } -> Levee.Principal!`
- `PrincipalAs<TPrincipal>() -> TPrincipal!`
- `Scope { get; } -> Levee.WorkScope!`
- `Track<TEvent>(TEvent! productEvent) -> void`

**`Levee.OperationDescriptor`**: One operation's contract: what the pipeline enforces and every projection shows. Built by the generator.

- `Access { get; } -> string!`
- `Audited { get; } -> bool`
- `CallerScoped { get; } -> bool`: Runs in its caller's scope, the principal's, not its input's.
- `static Create<TOperation, TResult>(string! name, string! summary, string! access, Levee.Effects effects, Levee.Idempotency idempotency, bool platform, bool internal = false, System.Collections.Generic.IReadOnlyList<System.Attribute!>? metadata = null, System.Collections.Generic.IReadOnlyList<string!>? errors = null, bool callerScoped = false, bool unscoped = false, bool resultNullable = false) -> Levee.OperationDescriptor!`
- `static CreateSubscription<TSubscription, TItem>(string! name, string! summary, string! access, bool platform, bool internal = false, System.Collections.Generic.IReadOnlyList<System.Attribute!>? metadata = null, bool callerScoped = false, bool unscoped = false, bool resultNullable = false) -> Levee.OperationDescriptor!`
- `Declares(string! code) -> bool`
- `Effects { get; } -> Levee.Effects`
- `Errors { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`: The codes its handler fails with, as declared; Levee's own (`LeveeErrors`) come on top.
- `Get<TMetadata>() -> TMetadata?`
- `Idempotency { get; } -> Levee.Idempotency`
- `InputType { get; } -> System.Type!`
- `Internal { get; } -> bool`: The platform's own: never projected to a client.
- `Metadata { get; } -> System.Collections.Generic.IReadOnlyList<System.Attribute!>!`: The app's `OperationMetadataAttribute` attributes on the operation.
- `Name { get; } -> string!`
- `Platform { get; } -> bool`: Acts across every scope, as its contract declares.
- `ReadOnly { get; } -> bool`: Runs in a read-only transaction: a write fails at the database.
- `ResultNullable { get; } -> bool`: Whether its result (a subscription's item) may be null, as its contract declares it: a type alone loses that for a reference.
- `ResultType { get; } -> System.Type!`
- `Streams { get; } -> bool`: A subscription: it answers with a stream (`ISubscription`), not once.
- `Summary { get; } -> string!`
- `Unscoped { get; } -> bool`: Runs in no one's scope: no tenant's rows, only what every scope shares.

**`Levee.OperationFailedException`**: An operation that failed where no result can carry it: a subscription whose handler threw mid-stream.

- `Error { get; } -> Levee.Error!`
- `OperationFailedException(Levee.Error! error, System.Exception! inner) -> void`

**`Levee.OperationMetadataAttribute`**: Marks an app's own attribute as operation metadata: put on an operation, it's captured into the catalog (`OperationDescriptor.Get`), where its rules and every projection read it.

- `OperationMetadataAttribute() -> void`

**`Levee.OperationOutcome`**: How an operation ended: `OperationOutcome.Error` is null when it committed (or a subscription opened). `OperationOutcome.Input` is as the audit keeps it, secrets redacted; `OperationOutcome.Scope` is null when it never got one.

- `Error { get; init; } -> Levee.Error?`
- `Input { get; init; } -> string!`
- `Operation { get; init; } -> Levee.OperationDescriptor!`
- `OperationOutcome(Levee.OperationDescriptor! Operation, string! Input, Levee.WorkScope? Scope, Levee.Principal! Principal, Levee.Error? Error) -> void`
- `Principal { get; init; } -> Levee.Principal!`
- `Result { get; init; } -> string?`: What it answered, redacted as its input is (a [Secret] it issues is `"[secret]"`), when it succeeded; null otherwise.
- `Scope { get; init; } -> Levee.WorkScope?`

**`Levee.PersonalAttribute`**: Personal data (a name, an address, an email): the handler and the result see it, but the audit and `IOperationOutcome` keep `[personal]` in its place, since an append-only record can never forget it. Property-only, like `SecretAttribute`: `[property: Personal]` on a positional record.

- `PersonalAttribute() -> void`

**`Levee.PortAttribute`**: What the application needs from outside it: data, a vendor, a store. Declared in Application, where handlers depend on it and nothing else does I/O; implemented in an Adapter project by an `AdapterAttribute` class, bound by the Host's generated composition. A repository (`IRepository`) is a port without the attribute.

- `Default { get; set; } -> string?`: The adapter that serves this port when `PortAttribute.SelectedBy` isn't set: for an optional port, its null object (`"none"`), so a deployment that doesn't use it needn't say so.
- `Many { get; set; } -> bool`: A set, not a choice: every adapter serves it, and the application takes them all (`IEnumerable<TPort>`): integrations, channels, modules. Whatever routes among them is the application's.
- `PortAttribute() -> void`
- `SelectedBy { get; set; } -> string?`: The setting whose value names the adapter that serves this port (`Providers:HomePrices` = `s3`), so which source answers is configuration, never code. Without it, the port has exactly one adapter.

**`Levee.PortSelection`**: Called by the generated composition for every port bound by a setting. The setting is read as the port is first resolved, so a process that never uses a port (a Tool reusing the app's composition) needn't set it; a Host checks every one as it starts.

- `static Bind<TPort>(Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Microsoft.Extensions.Configuration.IConfiguration? configuration, string! setting, string! port, System.Collections.Generic.IReadOnlyDictionary<string!, Levee.AdapterLifetime>! adapters, string? fallback) -> void`
- `static Chooses(Microsoft.Extensions.Configuration.IConfiguration? configuration, string! setting, string! adapter, string? fallback) -> bool`: Whether `setting` (or `fallback`, when it isn't set) names `adapter`: unlike `PortSelection.Wants`, an unset setting chooses none, so an adapter's settings aren't asked for until the port's own setting, refused first, says which.
- `static Wants(Microsoft.Extensions.Configuration.IConfiguration? configuration, string! setting, string! adapter) -> bool`: Whether `adapter` is the one `setting` chooses, or may be: with no configuration or no setting, every adapter is registered, and the port's first resolution (or the Host's start) reports the missing setting.
- `static Wants(Microsoft.Extensions.Configuration.IConfiguration? configuration, string! setting, string! adapter, string? fallback) -> bool`: As `PortSelection.Wants`, with `fallback` chosen when the setting isn't set.

**`Levee.Principal`**: Who an operation runs as. Established by the host (a key, a session, a job), never by the caller's input. Apps derive their own principals; their `IAccessPolicy` knows them.

- `virtual Credential { get; } -> Levee.CredentialKind?`: How the host established it, as the audit and product events record it; null when the app doesn't say. Never the credential itself. A job's is its enqueuer's, kept with the job, whatever principal it runs as.
- `virtual EqualityContract { get; } -> System.Type!`
- `virtual Kind { get; } -> Levee.SubjectKind`: Who the subject is, as the audit and product events record it: a person by default; an app's operator principal overrides it with `SubjectKind.Operator`, so what they do isn't counted as a customer's.
- `Principal(Levee.Principal! original) -> void`
- `Principal(string! Subject) -> void`
- `virtual PrintMembers(System.Text.StringBuilder! builder) -> bool`
- `Subject { get; init; } -> string!`: Who it is, as the audit keeps it: never blank, and an opaque id (a token's `sub`), never an email or a name.

**`Levee.ProblemView`**: A failure on the wire, as `application/problem+json` (RFC 9457), for every projection and the clients that read them: `Code` is what a client branches on, `Trace` what it quotes to find the failure, `Transient` whether the same call may be retried.

- `Code { get; init; } -> string!`: The error's code.
- `Detail { get; init; } -> string!`: For a person, never parsed.
- `Errors { get; init; } -> System.Collections.Generic.IReadOnlyDictionary<string!, System.Collections.Generic.IReadOnlyList<string!>!>?`: A validation failure's fields, by path in the input.
- `static From(Levee.Error! error, string! trace) -> Levee.ProblemView!`: The problem for `error`, its trace the error's own or else `trace`.
- `Kind { get; init; } -> Levee.ErrorKind`: The error's kind.
- `ProblemView(string! Title, int Status, string! Detail, string! Code, Levee.ErrorKind Kind, bool Transient, string! Trace, System.Collections.Generic.IReadOnlyDictionary<string!, System.Collections.Generic.IReadOnlyList<string!>!>? Errors) -> void`
- `Status { get; init; } -> int`: The HTTP status.
- `static StatusOf(Levee.ErrorKind kind) -> int`: The HTTP status every projection reports a kind of failure as.
- `Title { get; init; } -> string!`: The status's reason phrase.
- `Trace { get; init; } -> string!`: The trace it was logged under.
- `Transient { get; init; } -> bool`: Whether the same call may succeed later.

**`Levee.ProcessContext`**: Who a process runs as and where, and its one way into the app.

- `Attempt { get; } -> int`: Which attempt this is, from 1: a failed run is retried with the next. A snooze isn't an attempt, so a process that snoozes knows where it is from its own state, not from this.
- `Principal { get; } -> Levee.Principal!`: The caller that started it, restored.
- `Scope { get; } -> string?`: The scope it was started in; null for the platform's.
- `SendAsync<TResult>(Levee.IOperation<TResult>! operation, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`
- `Snooze(System.TimeSpan delay) -> void`: Ends this run and runs the process again after `delay`, from the top.
- `StepAsync<T>(string! name, System.Func<System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<T>>!>! run, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<T>>!`

**`Levee.ProductEvent`**: One fact about the platform, as a drain receives it: an operation that committed, one that didn't, a stream opened or closed, or an event the app declared. `ProductEvent.Source` says how sure it is: `committed` facts are read from the audit, written in the write's own transaction, so none is lost or invented, and each drain reads them from a durable cursor; `observed` ones are held in the process's memory, so what overflows is counted (an `events.dropped` event) while the process lives, and a crash loses the pending tail and its count. Redacted before it leaves the process, as the audit is: a `SecretAttribute` value is `"[secret]"`, a `PersonalAttribute` one `"[personal]"`. Delivered at least once: `ProductEvent.EventId` is what a receiver dedupes on.

- `Aggregates { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.ProductEventAggregate!>!`: The aggregates a committed write saved.
- `AppVersion { get; init; } -> string?`: The release that wrote it (`LeveeOptions.AppVersion`).
- `At { get; init; } -> System.DateTimeOffset`: When: the time of a committed write's transaction, or an observed call's start.
- `By(Levee.SubjectKind kind) -> bool`: Whether a principal of `kind` ran it (`SubjectKind.Operator`, the platform's own staff): what a drain's predicate asks, either way, instead of comparing `ProductEvent.SubjectKind`'s text. An event no principal ran is by none.
- `Credential { get; init; } -> string?`: How the principal was established (`CredentialKind`): `none`, `session`, `api_key`, `token`. A job's is its enqueuer's.
- `DurationMs { get; init; } -> double?`: How long an observed call took; null for a committed one, which the audit doesn't time.
- `Entry { get; init; } -> string?`: What dispatched it: `http`, `mcp`, `job`, `process`, `operation` (another's handler), `subscription` (a stream's handler), `check` (an access policy or admission), or `app` (the app's own code).
- `ErrorCode { get; init; } -> string?`: The error's code, when it didn't end `ok`: one the catalog declares.
- `ErrorKind { get; init; } -> string?`: The error's kind, lowercase, when it didn't end `ok`.
- `Event { get; init; } -> string!`: What it's called downstream: the operation's catalog name, or the name its `ProductEventAttribute` gives it; a declared event's name.
- `EventId { get; init; } -> string!`: The dedupe key: a committed operation's audit id, its `n`th declared event's `{id}:{n}`; a new one for an observed fact.
- `Http { get; init; } -> Levee.ProductEventHttp?`: For an operation sent over Levee's own HTTP endpoints: the route template (never its path), method and status it was answered with. A request that never reached the dispatcher is no product event, only telemetry.
- `Input { get; init; } -> System.Text.Json.JsonElement?`: The operation's input, redacted.
- `Is<T>() -> bool`
- `Kind { get; init; } -> string!`: `operation`, `custom` (an event the app declared), `subscription.open`, `subscription.close`, or `events.dropped`.
- `Operation { get; init; } -> string?`: The operation that ran (its catalog name), or that a declared event was tracked in.
- `Outcome { get; init; } -> string?`: `ok`, `refused` (the platform said no), `failed` (a bug, or something unavailable: the store, a vendor) or `cancelled`.
- `ProductEvent() -> void`
- `Properties { get; init; } -> System.Text.Json.JsonElement?`: A declared event's own members, redacted; the count of an `events.dropped`.
- `Result { get; init; } -> System.Text.Json.JsonElement?`: What it answered, redacted: a committed write's, or a read's.
- `Scope { get; init; } -> string?`: The scope it ran in; null at platform scope, in no scope, or before it had one.
- `Source { get; init; } -> string!`: `committed` (read from the audit: complete) or `observed` (buffered in the process: best effort).
- `Subject { get; init; } -> string?`: The principal's subject: a surrogate id, never a person's name or address.
- `SubjectKind { get; init; } -> string?`: `user`, `anonymous`, `system` or `operator`, as the principal declares (`Principal.Kind`).
- `TraceId { get; init; } -> string?`
- `Ui { get; init; } -> Levee.ProductEventUi?`: For an operation a web sent through `Levee.Client`: the page and the element it came from, as the web says. Asserted by the client, so analytics alone: nothing authorizes, scopes or decides by it. Null when no web sent it, or what was sent wasn't well-formed.

**`Levee.ProductEventAggregate`**: An aggregate a committed write saved: its table, its id, and its version as the write found it (null when the write added it) and left it (null when it removed it). Events aren't delivered in the order they committed: one aggregate's are put in order by these, each write's `ProductEventAggregate.VersionFrom` the `ProductEventAggregate.VersionTo` of the one before it.

- `Id { get; init; } -> string!`: The root's key, as stored.
- `ProductEventAggregate(string! Schema, string! Table, string! Id, long? VersionFrom, long? VersionTo) -> void`
- `Schema { get; init; } -> string!`: The schema of the root's table.
- `Table { get; init; } -> string!`: The root's table.
- `VersionFrom { get; init; } -> long?`: Its version as the write found it; null when the write added it.
- `VersionTo { get; init; } -> long?`: Its version as the write left it; null when the write removed it.

**`Levee.ProductEventAttribute`**: On an operation: the name its events go by downstream (`[ProductEvent("Invoice Created")]`), or none at all (`[ProductEvent(Ignore = true)]`, for a poll or a history read). On a record in Contracts: an event of the app's own, tracked from a handler with `OperationContext.Track`, named by its argument or its type. Either way it's in the catalog, so `dotnet levee diff` holds a change to it as it holds an operation's (LEVEE119).

- `Ignore { get; set; } -> bool`: On an operation: it's no product event, observed or committed.
- `Name { get; } -> string?`
- `ProductEventAttribute() -> void`
- `ProductEventAttribute(string! name) -> void`

**`Levee.ProductEventHttp`**: An operation's request: its route template (`/ops/{name}`, never the path a caller sent), method and status.

- `Method { get; init; } -> string!`: The request's method.
- `ProductEventHttp(string! Route, string! Method, int Status) -> void`
- `Route { get; init; } -> string!`: The route template that answered.
- `Status { get; init; } -> int`: The status it was answered with.

**`Levee.ProductEventOutcome`**: How the call a product event records ended.

- `Cancelled = 3 -> Levee.ProductEventOutcome`
- `Failed = 2 -> Levee.ProductEventOutcome`
- `Ok = 0 -> Levee.ProductEventOutcome`
- `Refused = 1 -> Levee.ProductEventOutcome`

**`Levee.ProductEventSource`**: Where a product event was read from.

- `Committed = 0 -> Levee.ProductEventSource`: The audit: written in the write's own transaction, complete and replayable.
- `Observed = 1 -> Levee.ProductEventSource`: The process: buffered, best effort.

**`Levee.ProductEventUi`**: The web, the page and the element an operation was sent from, as the web that sent it says: the same facts in every app, each a value a report groups by, never what the user sent. Asserted by the client, which may say anything, so it's analytics alone: nothing authorizes, scopes or decides by it, and what isn't well-formed is dropped, never the call's failure.

- `ProductEventUi(string! Route, string? TriggerId, string? TriggerName, string? Web) -> void`
- `Route { get; init; } -> string!`: The route template of the web's page (`/orders/{id}`), never its path or query, which carry what the user sent.
- `TriggerId { get; init; } -> string?`: The `id` of the element that sent the request (htmx's `HX-Trigger`), when it has one.
- `TriggerName { get; init; } -> string?`: The `name` of the element that sent the request (htmx's `HX-Trigger-Name`), when it has one.
- `Web { get; init; } -> string?`: The web that sent it, by its application name (`IHostEnvironment.ApplicationName`, its assembly's unless it's set: `Acme.Admin`), so an app's webs are told apart.

**`Levee.ProductEventsRejectedException`**: Thrown by a drain that will never take some of a batch's events (a payload its receiver refuses, whatever it's sent): those are recorded (`levee_event_rejected`), counted (`levee.events.rejected`) and skipped, and the rest is sent again. Anything else a drain throws is transient: the batch is sent again, with backoff, until it's taken, and nothing is ever skipped for it.

- `EventIds { get; } -> System.Collections.Generic.IReadOnlyCollection<string!>!`: The `ProductEvent.EventId`s it will never take.
- `ProductEventsRejectedException(System.Collections.Generic.IReadOnlyCollection<string!>! eventIds, string! reason) -> void`

**`Levee.ProviderGrantKey`**: Which grant a vendor's token is had by: the provider, the connection the app keeps it under, and the scope of the operations that use it. Levee makes each from the request and the operation sending it, never from a string of the app's, so a tenant's token can't be sent on another's call, and two keys are one grant only when all three are equal.

- `Connection { get; } -> string?`: The app's id for the connection (a tenant's own grant), or null for the provider's own.
- `Provider { get; } -> string!`: The provider's name, as `[Provider]` declares it.
- `Scope { get; } -> string!`: The scope key of the operations the grant is used in: `""` for an unscoped operation's, and for the provider's own. A platform operation has none.

**`Levee.RefusesAttribute`**: On an `IAccessPolicy` or `IAdmission`: the codes it refuses with. They apply to every operation, so the catalog lists them once (`OperationCatalog.Refusals`), and a literal code it doesn't declare fails the build (LEVEE111).

- `Codes { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `RefusesAttribute(params string![]! codes) -> void`

**`Levee.Result<T>`**

- `Bind<TOut>(System.Func<T, Levee.Result<TOut>>! next) -> Levee.Result<TOut>`
- `Error { get; } -> Levee.Error?`
- `static Failure(Levee.Error! error) -> Levee.Result<T>`
- `IsSuccess { get; } -> bool`
- `Map<TOut>(System.Func<T, TOut>! map) -> Levee.Result<TOut>`
- `Result() -> void`
- `static Success(T value) -> Levee.Result<T>`
- `Value { get; } -> T`
- `static implicit operator Levee.Result<T>(Levee.Error! error) -> Levee.Result<T>`
- `static implicit operator Levee.Result<T>(T value) -> Levee.Result<T>`

**`Levee.RetiredAttribute`**: A member's wire name its record no longer carries, kept from coming back as another shape (as protobuf reserves a field): what was written with it (a job queued, an answer a key or a step kept, a client not yet upgraded) outlives the release that removed it. `dotnet levee diff` refuses a member removed without it, and LEVEE104 a member written under it again.

- `Name { get; } -> string!`
- `RetiredAttribute(string! name) -> void`

**`Levee.SecretAttribute`**: Shown once. On an input: write-only in every schema, replaced in the audit and in outcomes, and in a job's stored input only sealed. On a result: answered by the write that makes it (an issued key) and never again, so a keyed retry of that write isn't replayed and a read never answers one (LEVEE116). Personal data that's shown every time is `PersonalAttribute`. Property-only, so on a positional record it must be `[property: Secret]`: a bare `[Secret]` there would land on the constructor parameter and protect nothing.

- `SecretAttribute() -> void`

**`Levee.Setting`**: Generated: one parameter of a settings record, as its registration binds it.

- `Setting(string! name, System.Type! type, bool required, bool secret, object? fallback = null) -> void`

**`Levee.SettingsAttribute`**: A record of settings, its parameters its schema: each read from `Section:Parameter`, required unless nullable or defaulted, converted to its type, and a `SecretAttribute` one never printed. The project's generated registration binds it and registers it as itself, so whatever needs it takes the record by constructor; every record is checked as a Host starts, every problem named at once.

- `Adapter { get; set; } -> System.Type?`: The adapter of this project that needs it, where a port's setting chooses among several: the record is bound and checked only where that adapter is the one chosen, so a deployment that doesn't use the vendor needn't set its key.
- `Section { get; } -> string!`
- `SettingsAttribute(string! section) -> void`

**`Levee.SettingsBinding`**: Called by the generated registration of every assembly that declares a `SettingsAttribute` record.

- `static Add(Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Microsoft.Extensions.Configuration.IConfiguration? configuration, params Levee.SettingsRecord![]! records) -> void`: Registers each record as itself, bound from `configuration` as it's first resolved. A Tool's own are checked here, since it has no start of a Host's to wait for.

**`Levee.SettingsRecord`**: Generated: a settings record, its members, and how it's made from their values. Not `chosen`, it's the settings of an adapter its port's setting didn't choose: nothing here needs it, so it's neither bound nor checked.

- `SettingsRecord(System.Type! type, string! section, System.Collections.Generic.IReadOnlyList<Levee.Setting!>! members, System.Func<object?[]!, object!>! make, bool chosen = true) -> void`

**`Levee.SubjectKind`**: Who a principal's subject is, for what's recorded of it: a person, no one, the platform, or the platform's operators.

- `Anonymous = 1 -> Levee.SubjectKind`
- `Operator = 3 -> Levee.SubjectKind`: The platform's own operators, acting on a customer's behalf (support, an admin tool): declared by the app's principal.
- `System = 2 -> Levee.SubjectKind`
- `User = 0 -> Levee.SubjectKind`

**`Levee.SubscriptionContext`**

- `Descriptor { get; } -> Levee.OperationDescriptor!`
- `Principal { get; } -> Levee.Principal!`
- `Scope { get; } -> Levee.WorkScope!`
- `SubscriptionContext(Levee.Principal! principal, Levee.OperationDescriptor! descriptor, Levee.WorkScope! scope) -> void`

**`Levee.SystemPrincipal`**: The platform acting on its own behalf: bootstrapping, periodic work. The access policy still decides what it may do.

- `override Credential { get; } -> Levee.CredentialKind?`
- `override Kind { get; } -> Levee.SubjectKind`
- `SystemPrincipal(string! Subject) -> void`

**`Levee.Unit`**

- `Unit() -> void`
- `static readonly Value -> Levee.Unit`

**`Levee.ValueObjectAttribute`**: A value object written on the wire as a primitive by a converter of its own (a typed id as a string, a zip code, a date of birth): what every schema shows for it, since no schema can read the converter. A contract type written by its own converter declares one (LEVEE104).

- `Format { get; set; } -> string?`: The JSON Schema format the value takes, as `uuid`, `date`, `email`.
- `Pattern { get; set; } -> string?`: The pattern the value matches, as a JSON Schema regular expression: `^[0-9]{5}$`.
- `ValueObjectAttribute(System.Type! wire) -> void`
- `Wire { get; } -> System.Type!`

**`Levee.WorkScope`**: What a unit of work may see and do. A null `WorkScope.Key` is platform scope, or no scope at all when `WorkScope.Unscoped`. A key may have two parts, `partition:subscope` (a tenant and its mode): a table isolated by partition (`EnableScopePartitionIsolation`) is shared by every subscope of one partition, and read here as `WorkScope.Partition` and `WorkScope.Subscope`, never parsed by hand.

- `Key { get; init; } -> string?`: The scope row-level security holds the operation to; null when it's every scope's or none's.
- `Partition { get; } -> string?`: The key's partition: what's before its first `:`, or the whole key when it has none; null with no key.
- `static Partitioned(string! partition, string! subscope) -> string!`: The key of `subscope` within `partition`, as an `IScopedPrincipal` or `IScopedOperation` names it: the one way a key is made of parts, so `WorkScope.Partition` reads back the partition.
- `Platform { get; } -> bool`: Across every scope: an operator's, never what anyone may call.
- `ReadOnly { get; init; } -> bool`: Whether its transaction is read-only, as its contract declares.
- `Subscope { get; } -> string?`: What follows the key's first `:`; null when the key has none.
- `Unscoped { get; init; } -> bool`: In no one's scope: no tenant's rows, only what every scope shares (`OperationAttribute.Unscoped`).
- `WorkScope(string? Key, bool ReadOnly) -> void`

**`~override Levee.Enqueued`**

- `ToString() -> string`

**`~override Levee.Unit`**

- `ToString() -> string`

## Levee.EntityFrameworkCore

**`Levee.EntityFrameworkCore.LeveeAuditRecord`**: One audited operation: who, what, where, with its input as the audit keeps it (secrets redacted). Append-only.

- `AppVersion { get; init; } -> string?`
- `At { get; init; } -> System.DateTimeOffset`
- `Credential { get; init; } -> string?`: How the principal was established (`Principal.Credential`).
- `Entry { get; init; } -> string?`: The entry point that sent it: `http`, `mcp`, `job`, `process`, `operation`, `app`.
- `Events { get; init; } -> string?`: The product events its handler tracked, which commit with it.
- `Id { get; init; } -> System.Guid`
- `Input { get; init; } -> string!`
- `LeveeAuditRecord() -> void`
- `Operation { get; init; } -> string!`
- `Result { get; init; } -> string?`: What the write answered, redacted as its input is; null in a record from before 0.0.1-alpha.5.
- `Scope { get; init; } -> string?`
- `Subject { get; init; } -> string!`
- `SubjectKind { get; init; } -> string?`: `user`, `anonymous`, `system` or `operator`, as the principal declared (`Principal.Kind`).
- `TraceId { get; init; } -> string?`

**`Levee.EntityFrameworkCore.LeveeConventionsExtensions`**

- `static AddLeveeConventions(this Microsoft.EntityFrameworkCore.ModelConfigurationBuilder! configurationBuilder) -> Microsoft.EntityFrameworkCore.ModelConfigurationBuilder!`: Levee's conventions for the app's context, from its `ConfigureConventions`: every aggregate root's version is Postgres's `xmin`, a concurrency token, so two operations changing one aggregate at once can't both commit; and every child row a root holds loads with it. A root that declares `uint Version { get; private set; }` reads its version there; otherwise it's a shadow property. In the context itself, so every model of it (the host's, a Tool's, a migration's) is the same.

**`Levee.EntityFrameworkCore.LeveeMigrationBuilderExtensions`**

- `static AddLeveeSchema(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: In the app's first migration: `LeveeSchema.Create`, whether or not the database has Levee's schema already (`dotnet levee dev` makes it before the app has a migration).
- `static EnableScopeIsolation(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! column, string! columnType = "text", string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: In the migration that creates `table`: see `LeveeSchema.Isolation`.
- `static EnableScopePartitionIsolation(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! column, string! columnType = "text", string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: `LeveeSchema.PartitionIsolation`: `table` shared by every subscope of the partition its `column` names (a tenant's connections, read in its live and test modes alike).
- `static HoldChildToRoot(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! key, string! root, string! rootKey, string! column) -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: In the migration that creates a child table, after its isolation: see `LeveeSchema.ChildOf`.
- `static MakeAppendOnly(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`
- `static ShareAcrossScopes(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: In the migration that creates `table`: see `LeveeSchema.Shared`.
- `static UpgradeLeveeSchema(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: For an installation from an earlier release: `LeveeSchema.Upgrade`.

**`Levee.EntityFrameworkCore.LeveeModelBuilderExtensions`**

- `static AddLeveeAudit(this Microsoft.EntityFrameworkCore.ModelBuilder! modelBuilder, string! schema = "public") -> Microsoft.EntityFrameworkCore.ModelBuilder!`: Maps the audit table. Its DDL is `LeveeSchema.Sql`, not the model's, so migrations leave it alone.

**`Levee.EntityFrameworkCore.LeveeOwner`**: Work as the database's owner, outside any operation: a Tool's migrations and role bootstrap. Everything else reaches the database only inside an operation's unit of work (LEVEE018 holds this to Tools and tests).

- `static AcrossScopesAsync(System.Data.Common.DbTransaction! transaction, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Holds `transaction`, the owner's own, across every scope until it ends, as a platform operation's is. Levee forces row-level security, so its policies bind the tables' owner too: a Tool's bootstrap write (the first operator, seeded before any exists to add one through the platform) is refused without it. A Tool's alone (LEVEE018).
- `static AcrossScopesAsync(System.Data.Common.DbTransaction! transaction, string! schema, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: As `LeveeOwner.AcrossScopesAsync`, where Levee's objects are in `schema`.
- `static Run() -> System.IDisposable!`: Lets the context run commands outside an operation until disposed.

**`Levee.EntityFrameworkCore.LeveePostgresServiceCollectionExtensions`**

- `static AddLeveePostgres<TContext>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`

**`Levee.EntityFrameworkCore.LeveeSchema`**: Levee's schema in Postgres: the scope functions RLS policies call, and the audit table, append-only and scope-isolated. Everything is qualified by the schema it lives in (`public` unless an app keeps its tables elsewhere), so policies and grants hold whatever a role's `search_path` is.

- `static AppendOnly(string! table, string! schema = "public") -> string!`: Refuses every update and delete on `table`, whoever asks.
- `const AuditTable = "levee_audit" -> string!`
- `static ChildOf(string! table, string! key, string! root, string! rootKey, string! column) -> string!`: Holds a child row's scope to its root's: a key from `table`'s (`key`, `column`) to `root`'s (`rootKey`, `column`), deleted with it, so a child under a root is always the root's scope and loads whenever it does. Beside the child table's own `LeveeSchema.Isolation` on `column`, the same policy as its root's; both are checked as the app starts. The root gets the unique key it needs once, however many child tables it holds.
- `static Create(string! schema = "public") -> string!`: Run by the schema's owner, before anything uses Levee: in a migration, `LeveeMigrationBuilderExtensions.AddLeveeSchema`. Safe to run again: what's there is kept, never dropped or rewritten, and what's missing is made, so on an installation of this release it changes nothing, and on one from an earlier release it does what `LeveeSchema.Upgrade` does.
- `static DrainGrants(string! role, string! schema = "public") -> string!`: What a drain's role may reach, run by the owner after `LeveeSchema.Grants`: the audit and the aggregates it names, every scope's (a policy of their own, for this role alone), its place in it (`levee_event_cursor`) and what it rejected for good (`levee_event_rejected`), and nothing else. Like `LeveeSchema.Grants`, it resets the role to that list (whatever it held from before, in any schema, is revoked), and refuses one that would still reach more, so it's run again on a role reused from an earlier setup. A role of its own, never the app's runtime role, which reads one scope at a time, nor the jobs role, which reaches none of the app's tables: a drain reads every scope's audit. It writes nothing of the app's and reads none of its tables.
- `static Grants(string! role, string! schema = "public") -> string!`: What the app's runtime role may reach, run by the owner: exactly the tables row-level security holds, a policy of this installation's on each (`LeveeSchema.Isolation`, `LeveeSchema.Shared`), and nothing else. A table without one is unreachable, not refused later: whatever names it (an unmapped table, raw SQL, another schema) is denied by Postgres. It resets the role to that list (a grant of the role's from before, in any schema, is revoked) and names the role, so a table isolated afterwards, by a later migration, is granted as its policy is made. The audit it reads, and adds to only through `levee_audit_write`, at the transaction's time. Run before any grant of the app's own (Oxbow's, a table with a policy of its own), which it would revoke.
- `static Isolation(string! table, string! column, string! columnType = "text", string! schema = "public") -> string!`: Row-level security on `table`: an operation sees and writes only rows whose `column` is its scope; a platform operation, every row. Forced, so even the table's owner is held to it. `schema` is where Levee's functions are. A policy over more than one column is written by hand over `levee_scope()`.
- `static PartitionIsolation(string! table, string! column, string! columnType = "text", string! schema = "public") -> string!`: Row-level security on `table` by the scope's partition: an operation sees and writes only rows whose `column` is the partition of its scope's key (what's before its first `:`, the whole key when it has none), so every subscope of one partition (a tenant's live and test modes) shares the rows; a platform operation, every row. Forced, as `LeveeSchema.Isolation` is, and checked as the app starts as any policy is.
- `static ProcessJobTable(string! jobs = "public.oxbow_job", string! schema = "public") -> string!`: Names Oxbow's job table `jobs` as one whose processes' keys Levee's sweep releases, once each job's row is gone: run by the owner after Oxbow's tables (`dotnet levee db schema --jobs` does; `LeveeSchema.Upgrade` names Oxbow's own where it's already there). The sweep reads no other table, and refuses one not named here, so a process's keys stay until it is.
- `static Roles(params string![]! roles) -> string!`: The app's login roles (the runtime role, the jobs role, a drain's), made where they aren't, as logins with no password, and held where they are to what Levee's grants and the Host's start accept: no superuser, no bypassing row-level security, no making roles or databases, no replication. PUBLIC's defaults that reach the app's schema are revoked (`create` on `public`, `temporary` on the database). Run by the owner before the grants, each deploy: safe to run again. Each role's password, or the hosting's own way in (an IAM token), is the Tool's to set from its secrets: Levee never holds one.
- `static Shared(string! table, string! schema = "public") -> string!`: Row-level security on a table every scope reads (plans, countries, feature flags), which only a platform operation writes. Every table the app's context maps has a policy, this one or `LeveeSchema.Isolation`: one with none is refused before the first operation, so a forgotten policy fails closed instead of opening the table to every tenant.
- `static Sql { get; } -> string!`: Levee's objects in `public`: `LeveeSchema.Create`.
- `static SweepExpiredKeys(string! schema = "public") -> string!`: Removes the keys whose lifetime has passed, every scope's: run by the owner, on a schedule of the app's own. A key past its lifetime is claimed afresh whether or not this has run; this only keeps the table small. A process's step's key has none: Levee's jobs sweep it once its process's job is gone.
- `static Upgrade(string! schema = "public") -> string!`: What later releases add to an installation from before them: the audit's select and insert policies (0.0.1-alpha.2), idempotency keys (0.0.1-alpha.3), the aggregates each audit record names, its result and how it came in, and the transaction that wrote it, which product events are drained by (0.0.1-alpha.5), the record of each billed vendor send (0.0.1-alpha.5.1), the page and element a web says a write came from (0.0.1-alpha.6), and each connection's OAuth grant for a vendor and the key ring it's encrypted with (0.0.1-alpha.6.1). Part of `LeveeSchema.Create`, and run alone by the owner to bring an earlier installation up to date (`LeveeMigrationBuilderExtensions.UpgradeLeveeSchema`). Safe to run again, so a migration history that has both makes them once.

**`Levee.EntityFrameworkCore.LeveeSeparateContextServiceCollectionExtensions`**

- `static AddLeveeSeparateContext<TContext>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder!>! configure) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`

**`Levee.EntityFrameworkCore.SeparateContextAttribute`**: A DbContext of a separate bounded context: a generic subdomain the app doesn't model (identity: OpenIddict's stores), its tables apart from the app's, used by the library it serves and never by the app's own code (LEVEE018). Levee's unit of work, guard and row-level security check are the app's context's alone; this one is outside every operation. It names the library it serves, and maps that library's entities alone (or the app's subclasses of them): startup refuses it if it maps anything else, or a table the app's context maps, since the app's own data is the app's context's.

- `Library { get; } -> string!`
- `SeparateContextAttribute(string! library) -> void`

## Levee.AspNetCore

**`Levee.AspNetCore.LeveeDevelopmentAuthentication`**

- `static AddLeveeDevelopment(this Microsoft.AspNetCore.Authentication.AuthenticationBuilder! authentication) -> Microsoft.AspNetCore.Authentication.AuthenticationBuilder!`: Development's stand-in for the Host's own authentication: a request whose bearer token a web's Development sign-in made (`AddLeveeDevelopmentSignIn`) is its caller, each value the web's form asked a claim of its name, as the identity provider's token would carry it; the delegate `MapLeveeOperations` takes makes the principal from them. Any other request is left to the app's schemes. The Host refuses to start outside Development with it registered.
- `const Scheme = "LeveeDevelopment" -> string!`: The scheme's name, the default one in Development unless the app names another.

**`Levee.AspNetCore.LeveeEndpointRouteBuilderExtensions`**

- `static MapLeveeOperations(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, System.Func<Microsoft.AspNetCore.Http.HttpContext!, Levee.Principal?>! principal, string! prefix = "/ops") -> Microsoft.AspNetCore.Routing.RouteGroupBuilder!`: `GET {prefix}` lists the catalog; `POST {prefix}/{name}` runs an operation with the body as its input. A write sent again with the same `Idempotency-Key` header answers the result it committed. One that failed rolled back and kept no key, so a retry runs it again: what it did outside the platform (`Effects.External`) is harmless to repeat, as it declares (`Idempotency.Idempotent`, LEVEE105). Both need a caller: `principal` is the host's authentication, who the request runs as, or null for no one. Internal operations are neither listed nor run.
- `static MapLeveeOperations(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, System.Func<Microsoft.AspNetCore.Http.HttpContext!, System.Threading.Tasks.ValueTask<Levee.Principal?>>! principal, string! prefix = "/ops") -> Microsoft.AspNetCore.Routing.RouteGroupBuilder!`: `GET {prefix}` lists the catalog; `POST {prefix}/{name}` runs an operation with the body as its input. A write sent again with the same `Idempotency-Key` header answers the result it committed. One that failed rolled back and kept no key, so a retry runs it again: what it did outside the platform (`Effects.External`) is harmless to repeat, as it declares (`Idempotency.Idempotent`, LEVEE105). Both need a caller: `principal` is the host's authentication, who the request runs as, or null for no one. Internal operations are neither listed nor run.

**`Levee.AspNetCore.LeveeProblems`**: An `Error` as HTTP, the same for every projection: `LeveeEndpointRouteBuilderExtensions.MapLeveeOperations` and an app's own (typed REST routes, a webhook) alike.

- `static Problem(Levee.Error! error, Microsoft.AspNetCore.Http.HttpContext! http) -> Levee.ProblemView!`: The problem body, its trace the error's or else the request's.
- `static Result(Levee.Error! error, Microsoft.AspNetCore.Http.HttpContext! http, System.Text.Json.JsonSerializerOptions? json = null) -> Microsoft.AspNetCore.Http.IResult!`: The response: `application/problem+json`, with `Retry-After` when the error carries a wait.
- `static Status(Levee.ErrorKind kind) -> int`

## Levee.Oxbow

**`Levee.Oxbow.LeveeEventOptions`**: How one drain reads the audit and its share of what's observed.

- `BatchSize { get; set; } -> int`: How many audit records one read takes.
- `ConnectionString { get; set; } -> string?`: The drain role's connection string: a role of its own, granted `LeveeSchema.DrainGrants(role)`, which reads every scope's audit, its cursor and its rejections; it revokes nothing, so the role is a fresh one. Never the app's runtime role, which reads one scope at a time.
- `Filter { get; } -> Levee.DrainFilter!`: What this drain takes: everything, unless narrowed.
- `Interval { get; set; } -> System.TimeSpan`: How often the drain's job runs: at least a second, as Oxbow's periodic schedule allows.
- `LeveeEventOptions() -> void`
- `ObservedCapacity { get; set; } -> int`: How many observed events wait for this drain in each process before the newest are dropped and counted.
- `ObservedFlush { get; set; } -> System.TimeSpan`: How long observed events gather in each process before they're sent, unless a batch fills first: with `LeveeEventOptions.Interval` and `LeveeEventOptions.BatchSize`, the latency what's downstream of the drain sees.
- `Queue { get; set; } -> string?`: The queue the drain's job is enqueued on: one some process works.
- `RunFor { get; set; } -> System.TimeSpan`: How long one run of the job delivers before it ends and leaves the rest to the next, inside Oxbow's job timeout.
- `Schema { get; set; } -> string!`: The schema Levee's objects are in.

**`Levee.Oxbow.LeveeEventsOxbowBuilderExtensions`**

- `static AddLeveeEvents(this Microsoft.Extensions.DependencyInjection.IOxbowBuilder! oxbow, string! drain, Levee.EventsFrom from, System.Func<System.IServiceProvider!, Levee.IEventDrain!>! create, System.Action<Levee.Oxbow.LeveeEventOptions!>! configure) -> Microsoft.Extensions.DependencyInjection.IOxbowBuilder!`: A product-event drain, `drain` by name: its committed side an Oxbow periodic job that reads the audit past the drain's own cursor, one run at a time across every process, retried with Oxbow's backoff; its observed side a buffer of its own in each process. Drains are independent: each has its own cursor, buffer, filter and losses, so one that's slow or failing holds back no other. On Oxbow, since a loop of its own would run on every node at once.

**`Levee.Oxbow.LeveeJobsSchema`**: Oxbow's side of Levee's schema, as `LeveeSchema` gives Levee's own: Oxbow's tables, what holds the app's role to enqueuing on them, and the two roles' grants, for the owner's migrations or a Tool to run. The one definition `dotnet levee db` prints, so an app's Tool runs this rather than a copy of what the tool once printed, which a Levee upgrade wouldn't refresh.

- `static Create(string! schema = "public") -> string!`: Oxbow's tables, Levee's guard on them, and the job table named for processes' keys: run by the owner after `LeveeSchema.Create(schema)`, in the same migration, as `dotnet levee db schema --jobs` prints both. Safe to run again, as `LeveeSchema.Create` is: each of Oxbow's migrations runs only where the version Oxbow records is below it, so tables already installed are kept, and older ones are migrated to this release's version.
- `static Grants(string! app, string! jobs, string! schema = "public") -> string!`: What `app`, the runtime role, may do on the queue (enqueue, and see only what its own transaction enqueued) and what `jobs`, the role that works it, may: run right after `LeveeSchema.Grants(app, schema)`, which resets the app's role and would revoke these, in the same transaction.
- `static Upgrade(string! schema = "public") -> string!`: Levee's guard on Oxbow's tables, and the job table named for processes' keys, brought up to this release: safe to run again, after `LeveeSchema.Upgrade(schema)` and before the grants. Oxbow's own tables move by Oxbow's migrations (`OxbowSchema.GetMigrations`), run before this.

**`Levee.Oxbow.LeveeOxbowServiceCollectionExtensions`**

- `static AddLeveeJobs(this Microsoft.Extensions.DependencyInjection.IOxbowBuilder! oxbow, bool sealSecrets = false) -> Microsoft.Extensions.DependencyInjection.IOxbowBuilder!`: `IJobs`: an operation enqueued as a job, authorized as its caller, run later through the pipeline for them. With `sealSecrets`, an operation with `SecretAttribute` inputs may be enqueued too, its whole input encrypted at rest by Oxbow's args encryption (`AddArgsEncryption`, Oxbow.DataProtection), which the app registers with a key ring every node shares. Without it, such an operation is refused.
- `static AddLeveeOxbow(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Func<System.IServiceProvider!, Npgsql.NpgsqlDataSource!>? jobs, System.Action<Oxbow.OxbowOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IOxbowBuilder!`: Oxbow, enlisted in Levee's unit of work: every insert through Levee's `IJobs` joins the current operation's transaction, as the app's role, so a job commits or rolls back with the data it belongs to, and an insert outside an operation is refused. The app's role only enqueues, and sees only what its own transaction enqueued; Oxbow works the queue as the jobs role, on `jobs`. `LeveeOxbowServiceCollectionExtensions.AddLeveeJobs` adds operations as jobs.

## Levee.Http

**`Levee.Http.Acts`**: What a vendor's action does there, so why sending it again does nothing twice. Only `Acts.Reads` is sent outside the handler of an operation declaring `Effects.External`: the others change the vendor's state, which is what that declaration says of an operation.

- `ByKey = 2 -> Levee.Http.Acts`: Changes the vendor's state, held by the vendor to the idempotency key it carries (`ProviderRequest.WithIdempotencyKey`), taken from what the operation was asked, so every send of it, from every run, carries the same key and the vendor acts once. The key names one send the app means: a send id the operation that decided to send made and kept, since two sends about one thing are two acts. Sent only from an operation declaring `Effects.External`.
- `Idempotently = 1 -> Levee.Http.Acts`: Changes the vendor's state to the same state however often it's sent (an upsert by the caller's id, a delete by id). Sent only from an operation declaring `Effects.External`.
- `Reads = 0 -> Levee.Http.Acts`: Changes nothing at the vendor (a lookup, a quote, a translation): sent again, it reads again.

**`Levee.Http.LeveeProviderServiceCollectionExtensions`**

- `static AddLeveeOAuth<TSettings>(this Microsoft.Extensions.DependencyInjection.IHttpClientBuilder! builder, System.Func<TSettings!, Levee.Http.OAuthClient!>! client, System.Action<Levee.Http.ProviderOAuthOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`
- `static AddLeveeProvider<TClient, TSettings>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Func<TSettings!, System.Uri!>! address, System.Action<Levee.Http.ProviderOptions!>? options = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`
- `static AddLeveeProvider<TClient>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Action<System.Net.Http.HttpClient!>! configure, System.Action<Levee.Http.ProviderOptions!>? options = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`

**`Levee.Http.OAuthClient`**: The app's client at a vendor's token endpoint, made from the app's settings record (`settings => new OAuthClient(settings.TokenUrl, settings.ClientId, settings.ClientSecret)`), its secret marked `[property: Secret]` there: where the token endpoint is (https), and who the client is. It never prints its secret.

- `Id { get; } -> string!`: The app's client id at the vendor.
- `OAuthClient(System.Uri! tokenEndpoint, string! id, string! secret) -> void`
- `TokenEndpoint { get; } -> System.Uri!`: The vendor's token endpoint, absolute and https: `https://auth.acme.example/oauth/token`.

**`Levee.Http.OAuthClientAuthentication`**: How a client authenticates at a token endpoint (RFC 6749 §2.3.1).

- `Basic = 0 -> Levee.Http.OAuthClientAuthentication`: HTTP Basic, the client id and secret as its user and password (`client_secret_basic`).
- `Body = 1 -> Levee.Http.OAuthClientAuthentication`: The client id and secret as fields of the form (`client_secret_post`).

**`Levee.Http.OAuthGrant`**: The grant a provider's OAuth tokens are had by.

- `ClientCredentials = 0 -> Levee.Http.OAuthGrant`: The client's own credentials (RFC 6749 §4.4): the provider's own token, had again whenever it's needed, by any node.
- `RefreshToken = 1 -> Levee.Http.OAuthGrant`: Each connection's refresh token (§6), handed in once its owner consented (`ProviderGrants`) and kept where every node reads it, so one node refreshes it and the rest send what it got.

**`Levee.Http.ProviderActionAttribute`**: On a method of a typed provider client: one of the vendor's actions, and what it does at the vendor. Every action is sent again, by Levee's retries, a job's, a process's next run, or a run after a crash, since each of them runs at least once, so what an action does is something a repeat does nothing twice to: there's no kind to hold to one send. The method that sends is the action it sends as: no call restates it.

- `Acts { get; } -> Levee.Http.Acts`
- `Billed { get; set; } -> bool`: The vendor charges for every send it receives (a lookup billed per call), whatever the action does. Each send is recorded before it leaves, in a transaction of its own, and its outcome after (`IBilledSends`); Levee's retries send it again only after an attempt that failed before the wire (a provider's handler), since each one handed to the wire may have been a charge.
- `KeyHeader { get; set; } -> string?`: The header an `Acts.ByKey` action sends its key in, when the vendor doesn't take the IETF's `Idempotency-Key`. Not for any other action, which sends none.
- `Name { get; } -> string!`
- `ProviderActionAttribute(string! name, Levee.Http.Acts acts) -> void`
- `SendIdHeader { get; set; } -> string?`: The header a `ProviderActionAttribute.Billed` action sends its send id in (`X-Request-Id`, say), when the vendor takes one and names it on its invoice or its logs: the id its record is kept under, so the two are matched. Not for an action that isn't billed.

**`Levee.Http.ProviderAttribute`**: On a typed provider client: the vendor it speaks for, by the name its calls are logged and traced under, and how the vendor names members on the wire. The class is the vendor's API as the vendor writes it (its records and actions): it takes `ProviderClient` of itself, is registered with `LeveeProviderServiceCollectionExtensions.AddLeveeProvider`, and the adapter that takes it maps its records into the app's own types, so none of the vendor's leaves the adapter.

- `Name { get; } -> string!`
- `Naming { get; set; } -> System.Text.Json.Serialization.JsonKnownNamingPolicy`: The vendor's naming of members (snake_case, say) where a record's `[JsonPropertyName]` doesn't say; camelCase when unset.
- `ProviderAttribute(string! name) -> void`

**`Levee.Http.ProviderClient<TClient>`**: What a typed provider client sends through: its vendor's base address and authentication, configured once where it's registered, its timeouts and retries, its failures as Levee's, an event and a log per attempt. Each send is made from one of `TClient`'s actions, the method marked `ProviderActionAttribute` it's called in, which says what it does at the vendor. Made only by its registration, so no other HttpClient reaches the vendor.

- `SendAsync<TResponse>(Levee.Http.ProviderRequest! request, System.Func<Levee.Http.ProviderReply!, Levee.Result<TResponse>>! read, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<TResponse>>!`
- `SendAsync<TResponse>(Levee.Http.ProviderRequest! request, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<TResponse>>!`

**`Levee.Http.ProviderCredential`**: A credential chosen per call (a tenant's own key, the platform's), with the connection the app keeps it under: sent where the vendor reads it, on every attempt, and nowhere else. It prints as its connection alone, so no log, exception or record that writes it holds the credential; a billed send's record names the connection.

- `static Bearer(string! connection, string! token) -> Levee.Http.ProviderCredential!`: A bearer token, sent as `Authorization: Bearer`.
- `static Header(string! connection, string! name, string! value) -> Levee.Http.ProviderCredential!`: A key in a header of the vendor's (`X-Api-Key`, say).
- `static OAuth(string! connection) -> Levee.Http.ProviderCredential!`: The connection's OAuth grant, where its provider authenticates by each connection's (`AddLeveeOAuth`, `OAuthGrant.RefreshToken`): Levee has, keeps and refreshes its token, and sends it as `Authorization: Bearer`. The grant is the one `ProviderGrants` connected under this id, in the sending operation's scope.
- `static Query(string! connection, string! name, string! value) -> Levee.Http.ProviderCredential!`: A key in the query, where the vendor takes it there alone.

**`Levee.Http.ProviderGrants<TClient>`**: The connections of `TClient`'s provider, where it authenticates by each connection's OAuth grant (`OAuthGrant.RefreshToken`): what the app hands Levee once a connection's owner consented, and takes back when they disconnect. Consent itself (the redirect to the vendor, its `state`, a PKCE verifier) is the Host's: its callback's operation hands the code in here, through the app's port. Each grant is kept under the operation's scope and committed on its own, whatever the operation comes to, since the vendor spent the code either way.

- `ConnectAsync(string! connection, string! code, System.Uri! redirectUri, string? codeVerifier, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Exchanges the authorization code the vendor answered a connection's consent with (RFC 6749 §4.1.3) at the provider's token endpoint, and keeps the grant it answers as `connection`'s, in this operation's scope.
- `ConnectWithRefreshTokenAsync(string! connection, string! refreshToken, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Keeps a refresh token the app holds already (moved from a table of its own) as `connection`'s grant, in this operation's scope: its first send refreshes it.
- `DisconnectAsync(string! connection, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Forgets `connection`'s grant: its sends answer `LeveeErrors.ProviderNotConnected` until it's connected again.

**`Levee.Http.ProviderOAuthOptions`**: How a provider's calls are authenticated by OAuth 2.0 (RFC 6749), as the app's code decides it: the grant its tokens are had by, the scope, how the client authenticates and the skew. Where the token endpoint is and who the client is are the deployment's, an `OAuthClient` made from the app's settings record. Levee exchanges, keeps and refreshes each token; the app's code names only the connection a request is sent with.

- `ClientAuthentication { get; set; } -> Levee.Http.OAuthClientAuthentication`: How the client authenticates at the token endpoint: HTTP Basic, which RFC 6749 has every server take, unless the vendor says otherwise.
- `ExpirySkew { get; set; } -> System.TimeSpan`: How long before a token expires it's had again, so none is sent as it runs out: a minute, or half the token's lifetime when that's shorter.
- `Grant { get; set; } -> Levee.Http.OAuthGrant`: The grant the provider's tokens are had by: the client's own, or each connection's refresh token.
- `ProviderOAuthOptions() -> void`
- `Scope { get; set; } -> string?`: The scope a client's own token is asked for, space-separated, where the vendor takes one; none when unset.

**`Levee.Http.ProviderOptions`**: A provider's timeouts and retries: how a deployment tunes its calls. What the vendor's contract says is its typed client's.

- `AttemptTimeout { get; set; } -> System.TimeSpan`: One attempt's time, to its answer's last byte.
- `ProviderOptions() -> void`
- `Retries { get; set; } -> int`: How many times an action is sent again within its call after a transient failure that names no wait: every action, since each is harmless to repeat by what it does (`Acts`), a keyed one with its one key; a billed one (`ProviderActionAttribute.Billed`) only after an attempt that failed before the wire.
- `RetryDelay { get; set; } -> System.TimeSpan`: The wait before the first retry, doubled for each one after it, with jitter.
- `TotalTimeout { get; set; } -> System.TimeSpan`: A call's whole time, every attempt and the waits between them included, to its answer's last byte.

**`Levee.Http.ProviderReply`**: A vendor's answer, handed to its action to read: whatever Levee doesn't answer itself (a rate limit, a refusal for now, a 5xx). Its body is read only into one of the vendor's records, never as text, so the record is what the vendor is held to.

- `Header(string! name) -> string?`: The first value of a header the vendor sent (a `Location`, its request's id), or null.
- `Read<T>() -> Levee.Result<T>`
- `Status { get; } -> System.Net.HttpStatusCode`
- `Unexpected(string? why = null) -> Levee.Error!`: The answer isn't one the action reads (a status it doesn't expect, a record its values break): `LeveeErrors.ProviderUnexpectedResponse`, which repeating can't help.

**`Levee.Http.ProviderRequest`**: What an action sends: a method, a path under its provider's base address, a query, headers, a body that's one of the vendor's records, written by the provider's wire as JSON or as a form, for a keyed action the vendor's idempotency key, and the connection it's authenticated with, where the app has more than one.

- `static Delete(string! path) -> Levee.Http.ProviderRequest!`
- `static Get(string! path) -> Levee.Http.ProviderRequest!`
- `static Patch<TBody>(string! path, TBody body) -> Levee.Http.ProviderRequest!`
- `static Post(string! path) -> Levee.Http.ProviderRequest!`
- `static Post<TBody>(string! path, TBody body) -> Levee.Http.ProviderRequest!`
- `static PostForm<TForm>(string! path, TForm form) -> Levee.Http.ProviderRequest!`
- `static Put<TBody>(string! path, TBody body) -> Levee.Http.ProviderRequest!`
- `WithCredential(Levee.Http.ProviderCredential! credential) -> Levee.Http.ProviderRequest!`: The same request authenticated by `credential`, chosen for this call (a tenant's own, the platform's): sent where the vendor reads it, held there to the last handler before the wire, never logged, and its connection named on a billed send's record, so the vendor's invoice for each credential is reconciled against the sends made with it. A request with none is authenticated the provider's own way, configured where it's registered.
- `WithHeader(string! name, string! value) -> Levee.Http.ProviderRequest!`: The same request with a header of the vendor's (a version, a request's id), never logged.
- `WithIdempotencyKey(string! key) -> Levee.Http.ProviderRequest!`: The same request carrying `key`, the vendor's idempotency key, in the header its `Acts.ByKey` action names: what makes every send of it one act at the vendor. Taken from what the operation was asked (an order's id, the operation's own key), never made where it's sent: a key made afresh is a new act each run. The request it's called on is unchanged: send what it returns.
- `WithQuery(string! name, string! value) -> Levee.Http.ProviderRequest!`: The same request with `name`=`value` on its query, escaped.

## Levee.Client

**`Levee.Client.LeveeClient`**: A platform's operations over HTTP, typed by a Contracts project's catalog (`LeveeCatalog.Catalog`), on the contract wire the platform itself reads and writes, so what it refuses is refused here the same way. Authentication is the app's, a handler on the `HttpClient` (`AddLeveeClient(...).AddHttpMessageHandler<T>()`). Anything that isn't the platform's own answer (a connection refused, a body cut off, a sign-in page, what the contract doesn't read, a problem that disagrees with its status) is `ErrorKind.Unavailable``LeveeErrors.Unreachable`; the caller's cancellation is thrown, never answered.

- `LeveeClient(System.Net.Http.HttpClient! http, Levee.OperationCatalog! catalog, Levee.Client.LeveeClientOptions? options = null) -> void`
- `SendAsync<TResult>(Levee.IOperation<TResult>! operation, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`
- `SubscribeAsync<TItem>(Levee.ISubscription<TItem>! subscription, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Client.LeveeSubscription<TItem>!>>!`

**`Levee.Client.LeveeClientOptions`**

- `IdempotencyKeys { get; set; } -> bool`: Whether each write carries an idempotency key. Off for a client that sends as no one (what anyone may do), whose caller the platform can't tell apart from anyone else's, so it holds no key: its writes are sent once, never retried.
- `LeveeClientOptions() -> void`
- `Prefix { get; set; } -> string!`: Where the platform maps its operations: `MapLeveeOperations`'s prefix.
- `Retries { get; set; } -> int`: How many times a transient failure (`Error.Transient`) is tried again before it's answered. A write is retried under the idempotency key it was first sent with, so a retry after a lost response gets the first result. What one did outside the platform (`Effects.External`) is harmless to repeat, as it declares (`Idempotency.Idempotent`, LEVEE105).
- `RetryDelay { get; set; } -> System.TimeSpan`: The wait before the first retry, doubled each time, unless the failure says when to come back.
- `RetryWindow { get; set; } -> System.TimeSpan`: How long after its first send a call is still sent again. A write's key is the platform's for its `LeveeOptions.IdempotencyKeyLifetime` (24 hours, from just before its commit), so a window well inside that is what makes a retry find the first result rather than write again.

**`Levee.Client.LeveeClientServiceCollectionExtensions`**

- `static AddLeveeClient(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Levee.OperationCatalog! catalog, System.Action<System.Net.Http.HttpClient!>! configure, System.Action<Levee.Client.LeveeClientOptions!>? options = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`: A `LeveeClient` for the platform whose contract is `catalog` (a Contracts project's `LeveeCatalog.Catalog`), through `IHttpClientFactory`: set its base address in `configure`, and add the app's authentication to what this returns, as a handler.

**`Levee.Client.LeveeSubscription<TItem>`**: An open subscription's items, read once, as they come. It holds the stream open until it's disposed (or read to its end); disposing it, read or not, closes it.

- `DisposeAsync() -> System.Threading.Tasks.ValueTask`
- `GetAsyncEnumerator(System.Threading.CancellationToken cancellationToken = default(System.Threading.CancellationToken)) -> System.Collections.Generic.IAsyncEnumerator<TItem>!`

## Levee.Mcp

**`Levee.Mcp.LeveeMcpBuilderExtensions`**

- `static WithLeveeOperations(this Microsoft.Extensions.DependencyInjection.IMcpServerBuilder! builder, System.Action<Levee.Mcp.LeveeMcpOptions!>! configure) -> Microsoft.Extensions.DependencyInjection.IMcpServerBuilder!`: As the other overload, with bound inputs, rendered results or a remote catalog (`LeveeMcpOptions`).
- `static WithLeveeOperations(this Microsoft.Extensions.DependencyInjection.IMcpServerBuilder! builder, System.Func<ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams!>!, System.Threading.Tasks.ValueTask<Levee.Principal?>>! principal, System.Func<Levee.OperationDescriptor!, bool>? include = null) -> Microsoft.Extensions.DependencyInjection.IMcpServerBuilder!`: A tool for every operation a client may call (not internal, answering once), through the dispatcher's client path: authorized, scoped and audited like any call. A tool's name is its operation's with each dot an underscore (`notes.create` is `notes_create`); two operations that would share one fail at startup.

**`Levee.Mcp.LeveeMcpOptions`**: How the catalog is projected as MCP tools.

- `Bind { get; set; } -> System.Func<ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams!>!, Levee.OperationDescriptor!, System.Threading.Tasks.ValueTask<System.Collections.Generic.IReadOnlyDictionary<string!, System.Text.Json.JsonElement>!>>?`: The values of `LeveeMcpOptions.BoundInputs` for a call: asynchronous, so it can look them up itself rather than rely on `LeveeMcpOptions.Principal` having run first.
- `BoundInputs { get; set; } -> System.Collections.Generic.IReadOnlyCollection<string!>!`: Inputs the server supplies rather than the model (a turn's id), by their name on the wire: taken out of every tool's schema, and filled from `LeveeMcpOptions.Bind` on each call, over anything the model sent.
- `Catalog { get; set; } -> Levee.OperationCatalog?`: The catalog to project, when the process has none of its own (a remote server: a Contracts project's `LeveeCatalog`).
- `Include { get; set; } -> System.Func<Levee.OperationDescriptor!, bool>?`: Narrows the tools further, by an operation's metadata, say.
- `LeveeMcpOptions() -> void`
- `Principal { get; set; } -> System.Func<ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams!>!, System.Threading.Tasks.ValueTask<Levee.Principal?>>?`: Who a call runs as, in-process (the request's user, a turn's agent), or null for no one. Required unless `LeveeMcpOptions.Send` is set.
- `Render { get; set; } -> System.Func<Levee.OperationDescriptor!, System.Text.Json.JsonElement, System.Collections.Generic.IList<ModelContextProtocol.Protocol.ContentBlock!>?>?`: A result as content other than its JSON (an image the model should see), or null for the JSON.
- `Send { get; set; } -> System.Func<ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams!>!, string!, System.Text.Json.JsonElement, System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<System.Text.Json.JsonElement>>!>?`: How a call is sent when this process has no dispatcher: to the app over the wire (its `/ops`), for an MCP server that runs beside the client. The default sends in-process through the `Dispatcher`'s client path.

## Levee.Testing

**`Levee.Testing.AccessRequests`**: What the dispatcher asks an app's `IAccessPolicy`, for the policy's own tests: the policy is the app's, so no rule of Levee's can know its tenancy, and its tests are what fail when a grant stops comparing the caller's tenant with the scope.

- `static For(string! access, Levee.Principal! principal, Levee.WorkScope! scope) -> Levee.AccessRequest!`: A request for an operation declaring `access`, sent by `principal` in `scope`: a tenant's (`new WorkScope("acme", ReadOnly: true)`), every tenant's (`new WorkScope(null, ReadOnly: true)`) or no one's (`new WorkScope(null, ReadOnly: true) { Unscoped = true }`). A read-only scope is a read's, any other a write's.

**`Levee.Testing.AdapterOperation`**: An operation's handler, as a test of an adapter alone runs one: what an adapter's keyed or state-changing vendor actions are sent from in production (an `Effects.External` operation's handler), so its test sends them over a `VendorWire` as production does, its key held as there and on each `VendorSend`. Levee.Testing is a test's alone (LEVEE002), so nothing that ships runs code this way.

- `static Enter(Levee.Effects effects = Levee.Effects.Write | Levee.Effects.External) -> System.IDisposable!`: Runs what follows, until disposed, as the handler of an operation declaring `effects`, sent by the system in no tenant's scope: a billed send is recorded under it by `AddLeveeBilledSendRecorder`'s recorder.
- `const Name = "adapter.test" -> string!`: The operation the adapter's test runs as, by its name in a billed send's record.

**`Levee.Testing.BilledSendRecorder`**: The billed vendor sends a test made, recorded in memory where the app records them in its database: what a test of an adapter alone, outside any operation, asserts instead of a database. A send from an operation's handler is recorded under that operation and its caller; one from outside any, under `(none)`.

- `Sends { get; } -> System.Collections.Generic.IReadOnlyList<Levee.BilledSend!>!`: Every send recorded, oldest first, each with its outcome once it ended.

**`Levee.Testing.BilledSendRecorderServiceCollectionExtensions`**

- `static AddLeveeBilledSendRecorder(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.BilledSendRecorder!`: Records the billed vendor sends of what `services` composes in memory, in place of the database's record, and returns the recorder to assert: for a test of an adapter alone, whose billed sends are otherwise refused outside any operation's handler.

**`Levee.Testing.LeveePostgres`**: Postgres for pipeline tests as production has it. The dispatcher's guarantees (row-level security, the guard on the context, the audit) live in the database, so a test of the pipeline runs against one, not a fake.

- `App { get; } -> string!`: The app's connection string, as the role it runs as.
- `DisposeAsync() -> System.Threading.Tasks.ValueTask`
- `Drain { get; } -> string?`: The drains' connection string, as `LeveePostgresOptions.DrainRole`; null without one.
- `ExecuteAsync(string! sql, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task!`: Runs `sql` as the owner.
- `Jobs { get; } -> string?`: With `LeveePostgresOptions.Jobs`, the jobs role's connection string, for `AddLeveeOxbow`'s data source (`ConnectionStrings:Jobs`); otherwise null.
- `Owner { get; } -> string!`: The owner's connection string: schema, seeds, and reading past row-level security.
- `static StartAsync(Levee.Testing.LeveePostgresOptions? options = null, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<Levee.Testing.LeveePostgres!>!`

**`Levee.Testing.LeveePostgresOptions`**: What `LeveePostgres.StartAsync` sets up, beyond Levee's own schema and grants.

- `Database { get; init; } -> string!`: The database, by the name the app's own owner SQL uses for it (`grant connect on database app`).
- `DrainRole { get; init; } -> string?`: For an app that drains product events (`AddLeveeEvents`): a role of its own for the drains, granted `LeveeSchema.DrainGrants`, whose connection string is `LeveePostgres.Drain`.
- `Grants { get; init; } -> string?`: SQL the owner runs after Levee's grants: another package's (Oxbow's), or the app's own narrowing.
- `Image { get; init; } -> string!`: The image, as production runs it.
- `Jobs { get; init; } -> bool`: For an app that registers `AddLeveeOxbow`: Oxbow's tables unless `LeveePostgresOptions.JobsSchema` is off, and the grants `dotnet levee db grants <role> --jobs-role <jobs_role>` prints: the app's role enqueues, and `LeveePostgresOptions.JobsRole`, a login of its own (`LeveePostgres.Jobs`), works the queue.
- `JobsRole { get; init; } -> string!`: With `LeveePostgresOptions.Jobs`, the role Oxbow's worker connects as: no superuser, owning nothing, reaching none of the app's tables.
- `JobsSchema { get; init; } -> bool`: With `LeveePostgresOptions.Jobs`, whether Oxbow's tables are run before `LeveePostgresOptions.Migrate`, as `dotnet levee db schema --jobs` prints them. Off when the app's own migrations or Tool install them, whichever installs Levee's.
- `LeveePostgresOptions() -> void`
- `LeveeSchema { get; init; } -> bool`: Whether Levee's schema is run before `LeveePostgresOptions.Migrate`, as `dotnet levee db schema` prints it. Off when the app's own migrations add it (`migrationBuilder.AddLeveeSchema()`), as they do in production; on, they still may, since it's made again harmlessly.
- `Migrate { get; init; } -> System.Func<string!, System.Threading.CancellationToken, System.Threading.Tasks.Task!>?`: The app's schema, run as the owner after Levee's: its migrations (`Database.MigrateAsync`), given the owner's connection string.
- `Role { get; init; } -> string!`: The role the app connects as: no superuser, no bypassing row-level security, owning nothing.
- `Schema { get; init; } -> string!`: The schema Levee's objects are in, as production has them (`LeveeSchema.Create(schema)`): its grants follow.
- `Sql { get; init; } -> string?`: SQL the owner runs after `LeveePostgresOptions.Migrate`: each table's isolation policy, seed rows.

**`Levee.Testing.ProviderGrantStoreConformance`**: What every `IProviderGrantStore` holds, checked against a store as Levee.Http uses it: run it in the tests of a store of the app's. It throws, naming the guarantee, at the first one the store breaks.

- `static CheckAsync(Levee.IProviderGrantStore! store, Levee.IProviderGrantStore! another, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Checks `store` and `another`, a second instance over the same storage, constructed as another node constructs its own: two keys never see each other's grant; a lease re-reads what the one before it wrote, on either; a write forgets as well as keeps; however many refresh a stale grant at once, on both, one exchange is made and every one of them answers its grant; and a lease that ran out writes nothing over the newer grant of the lease had after it on the other. Each run uses keys of its own, so it's run against a store that's in use.
- `static CheckAsync(Levee.IProviderGrantStore! store, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Checks `store` as one node uses it; `ProviderGrantStoreConformance.CheckAsync` checks it as two do, which is what a store shared between nodes is for.

**`Levee.Testing.ProviderGrantsInMemory`**: Vendors' OAuth grants kept in memory, for a test of an adapter alone: leased, re-read and fenced as a durable store is, and not durable, so a Host that refreshes connections' grants doesn't start on it. The key ring they're encrypted with is kept beside them, so two compositions handed one store read each other's grants, as two nodes do.

- `Durable { get; } -> bool`
- `LeaseAsync(Levee.ProviderGrantKey! key, System.TimeSpan hold, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.IProviderGrantLease!>!`
- `ReadAsync(Levee.ProviderGrantKey! key, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<byte[]?>!`

**`Levee.Testing.ProviderGrantsInMemoryServiceCollectionExtensions`**

- `static AddLeveeProviderGrantsInMemory(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.ProviderGrantsInMemory!`: Keeps vendors' OAuth grants of what `services` composes in memory, in place of the database's, and returns the store: for a test of an adapter alone, which hands its grant in through `ProviderGrants<TClient>` as the app does.

**`Levee.Testing.VendorSend`**: One send the wire was handed, as it reached it. What arrived as its action sent it is read (its path, its query, its headers, its body); a value a handler of the provider's added, changed or appended to (its authentication, a credential chosen for the call) is only compared, so no assertion's message, and nothing this prints, holds a credential.

- `Action { get; } -> string!`: The action sent, as its `[ProviderAction("name")]` names it.
- `Attempt { get; } -> int`: The call's attempt it was, from 1: a retry is the same call's next.
- `Body { get; } -> string!`: The body as it was sent, or empty for none.
- `Carries(Levee.Http.ProviderCredential! credential) -> bool`: Whether it was sent with `credential`, where the vendor reads it.
- `Carries(string! header, string! value) -> bool`: Whether it was sent with `header` of exactly `value`: an authentication's header compared, never printed.
- `Connection { get; } -> string?`: The connection of the credential chosen for the call (`WithCredential`), or null for the provider's own.
- `Header(string! name) -> string?`: A header as it arrived, when it's what its action set (`WithHeader`, its key, its send id, Levee's own `Accept` and `Content-Type`); null when it arrived without it. One a handler of the provider's added, changed or appended to is its authentication's, compared with `VendorSend.Carries` and never read.
- `Key { get; } -> string?`: The idempotency key it carried, in its action's key header, or null for an action that isn't keyed.
- `Method { get; } -> System.Net.Http.HttpMethod!`
- `Operation { get; } -> string!`: The operation whose handler sent it (`AdapterOperation.Name` inside `AdapterOperation.Enter`), or `(none)`.
- `Path { get; } -> string!`: The path under the provider's base address, as it arrived (escaped): `prices/941`.
- `Query(string! name) -> string?`: A query value as it arrived, unescaped, when it's what its action put there (`WithQuery`); null when it arrived without it. One a handler added or changed, or a credential's, is compared, never read.
- `Read<T>() -> T!`

**`Levee.Testing.VendorWire`**: One provider's wire, faked: its primary handler, beneath everything production runs above it (the typed client, Levee's timeouts and retries, the provider's own handlers, the record's reading, the adapter's mapping). Each send it's handed takes the next answer the test queued, in order, and is kept to assert. A send with no answer left is thrown, never answered: an answer that repeated unasked would stand in for a send nobody meant (a retry the test didn't count, a billed action sent twice), and the test would pass on an answer queued for another. One that's to repeat says so, `VendorWire.EveryTime`.

- `Answers(System.Net.HttpStatusCode status, System.TimeSpan? retryAfter = null, System.Collections.Generic.IReadOnlyDictionary<string!, string!>? headers = null) -> Levee.Testing.VendorWire!`: The next send is answered `status` with no body (a 5xx, a 429, a 204), `retryAfter` as its `Retry-After` in seconds, and any other headers the vendor answers with.
- `Answers<TRecord>(System.Net.HttpStatusCode status, TRecord! record) -> Levee.Testing.VendorWire!`
- `AnswersJson(System.Net.HttpStatusCode status, string! json, System.TimeSpan? retryAfter = null, System.Collections.Generic.IReadOnlyDictionary<string!, string!>? headers = null) -> Levee.Testing.VendorWire!`: The next send is answered `status` with `json` as it's written: the vendor's answer as its documentation shows it, for an adapter whose records the test can't name, or one its records wouldn't read.
- `EveryTime() -> Levee.Testing.VendorWire!`: The answer queued last answers every send after it too, however many attempts the provider's retries make: a vendor down for the whole call (`Answers(HttpStatusCode.ServiceUnavailable).EveryTime()`) without the test counting them. It's the last answer the wire gives, so nothing is queued after it.
- `Sent { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Testing.VendorSend!>!`: Every send it was handed, oldest first: each attempt of each call, as it reached the wire.
- `TimesOut() -> Levee.Testing.VendorWire!`: The next send is never answered: it waits until the attempt's timeout (`Calls:AttemptTimeout`, set short in the test's configuration) or its caller gives up.
- `Unreachable() -> Levee.Testing.VendorWire!`: The next send never reaches the vendor's answer: the connection fails, as a transport's does.

**`Levee.Testing.VendorWireServiceCollectionExtensions`**

- `static AddLeveeVendorWire(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, string! provider) -> Levee.Testing.VendorWire!`: Fakes `provider`'s wire, by its typed client's `[Provider("name")]`, and returns it to queue answers on and assert what it was sent: its primary handler alone, so every other client (another vendor's, a token endpoint's) keeps its own, and everything above it is what production runs.
