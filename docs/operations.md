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

Where the app composes (the Composition project every Host shares, as `dotnet levee new --composition` makes it), one
registration takes what the generator wrote:

<!-- snippet: composition -->
```csharp
services.AddLeveeOperations(configuration, o => o // generated: the catalog, the dispatcher, every handler and adapter, ports bound
    .Membership(m => m.Role("owner", "owner", "member").Role("member", "member") // who belongs to a tenant, and what each role grants
        .Assignable("member")) // what a role a tenant defines may grant
    .Invitations(i => i
        .Deliver(invite => new SendInvitationEmail(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires, invite.InvitedBy, // an invitation's email,
            SendId: $"invitation:{invite.Id}:{invite.Expires.ToUnixTimeMilliseconds()}")) // one send per invitation and expiry (Levee.Invitations)
        .DeliverToParents(invite => new SendOrganizationInvitationEmail(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires, // an organization's,
            invite.InvitedBy, SendId: $"organization-invitation:{invite.Id}:{invite.Expires.ToUnixTimeMilliseconds()}"))) // the staff's invite too
    .Webhooks(w => w.Deliver(due => new DeliverEvent(due.Delivery, due.Scope))) // each tenant's events sent to its endpoints (Levee.Webhooks)
    .Staff() // the platform's staff, granted by address or domain (IStaff)
    .CredentialLeads(Leads) // the prefixes of the credentials it hands out, the same its owner's migration writes
    .Events(e => e.Drains(services, configuration, environment))); // product events, to the app's drains
services.AddLeveePostgres<AppDbContext>();                  // the unit of work
services.AddLeveeOxbow(                                    // Oxbow in the operation's transaction, enqueued as the runtime role;
        _ => LeveeDataSource.Create(configuration, environment, "jobs"), // its queue worked as the jobs role, never the app's
        o =>
        {
            o.Queues["default"] = new QueueOptions { MaxWorkers = 10 };
            o.Queues["acme-chat-sockets"] = new QueueOptions { MaxWorkers = 20 }; // a worker for each chat socket a node may hold
        })
    .AddLeveeJobs()                                         // IJobs on top. A process that works no queue runs none of its jobs
    .AddArgsEncryption(_ => { });                           // seals what a vendor's delivery keeps, over the key ring every node shares
services.AddTextsInbox()                                    // an organization's texts, read from its line
    .AddAcmeEventsInbox()                                   // Acme's events for a tenant's account, read from its connection
    .AddCmsInbox()                                          // the platform's CMS account, as the system
    .AddSchedulerInbox();                                   // the platform's own scheduler account, as the system
services.AddSingleton<IAccessPolicy, AccessPolicy>();       // required: the app's authorization
```
<!-- end-snippet -->

and the Host calls it, then maps the operations, the caller made from the token:

<!-- snippet: host -->
```csharp
builder.Services.AddExamples(builder.Configuration, builder.Environment); // Composition's: the operations, the unit of work, the jobs, the policy

var app = builder.Build();
app.UseAuthentication();                                    // who the request is, before the pipeline asks
app.UseAuthorization();                                     // after it, so Identity's own pages read their cookie first
app.MapLeveeHost();                                         // what it serves of Levee's modules: Identity's pages, the token endpoints, the webhooks
app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)); // the caller, made from the token by generated code
```
<!-- end-snippet -->

`dotnet levee generate operation` writes the contract, its handler and a test of it
([its options](reference/cli.md#generate-operation)):

```sh
dotnet levee generate operation notes.create CreateNote --access member --summary "Writes a note." \
    --scoped-by Tenant --writes --idempotency conflicts --result NoteView --errors notes.too_long
```

It asks up front for everything the build would otherwise refuse (scope, idempotency of a write) and what the scaffolded
app's tests check (a summary), never overwrites, and writes a handler that answers `not_implemented` until it's written.
`generate adapter` reads a port's signatures from its build and writes a vendor's adapter over `Levee.Http`, set up and
selected, with a test over a fake of the vendor's wire that's red until the mapping is written; it previews the diff
until `--write` ([docs/providers.md](providers.md#scaffolding-an-adapter)). `db` prints; migrations stay the app's.

**Held:** an operation is a public record with `[Operation]`
([LEVEE104](rules.md#levee104-operations-are-declared-whole)) with one handler and a name of its own
([LEVEE101](rules.md#levee101-every-operation-has-a-handler),
[LEVEE102](rules.md#levee102-every-operation-has-one-handler), [LEVEE103](rules.md#levee103-operation-names-are-unique)), fails with no literal or constant code it doesn't
declare ([LEVEE110](rules.md#levee110-handlers-fail-only-with-the-errors-their-operation-declares); one from elsewhere
is logged as it's returned) and never saves or commits
([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits)); only generated code builds the catalog
([LEVEE020](rules.md#levee020-the-catalog-is-the-generators)). **You decide:** its name, its `Access` word and what the
access policy grants for it, its summary, its result and the codes it fails with.

## An operation

- `Access` is the app's vocabulary; its `IAccessPolicy` decides, once, before the unit of work opens, in Composition (or
  the Host when there's none). Checks that need the transaction (a membership row, a lease) are an `IAdmission`: one that
  reads through a port lives in Application beside the port, internal, and Composition registers it
  (`services.AddScoped<IAdmission, ...>()`, Application's `InternalsVisibleTo` naming Composition), since Composition
  calls no port (LEVEE015); one that reads nothing of the app's lives in Composition. Either way their `[Refuses]` codes
  reach every client, and one that refuses a caller whatever the input answers `ListsAsync` too, so a listing doesn't
  show them what they can't call ([Security](security.md#through-the-apps-admissions)). A caller with no credentials is an
  `AnonymousPrincipal`, for what anyone may do.
- An operation declares only reads unless it says otherwise, and runs in a `read only` transaction: an undeclared write
  is `effects.undeclared`, refused by Postgres. What it sends from its handler is what it does: an operation sent there
  declares no effect its sender doesn't (a read sends reads; only an `External` one sends an `External` one), and a sender
  that may be run again sends nothing that may not, since its repeat would send it again; a process, which runs at least
  once, sends only what may run again. A check (an access policy, an admission) decides and doesn't act: it holds nothing
  that acts (LEVEE117), what it sends is held as a read's is, and a job is enqueued or a process started only from the
  handler that's running. A task a handler or a check left running after it ended sends nothing. Each is a bug, answered
  `internal` before the sent operation's handler runs.
- Every operation declares one scope, whose rows it sees ([its scope](#its-scope)).
- Every committed write is audited in the operation's own transaction (`levee_audit`, append-only), its `[Secret]` and
  `[Personal]` values redacted ([Security](security.md#redaction)); each record names the aggregates its write saved, so
  `IAggregateHistory` answers who changed one ([Postgres & RLS](postgres.md)).
- Work that follows a write is a job: a handler enqueues an operation with `IJobs`, in its own transaction, and it runs
  later through this pipeline, at least once; work that runs for minutes is a process whose every step is an operation
  ([Jobs & processes](jobs.md)).
- `Internal = true`: the platform's own operations (sign-in, bootstrap). The generated HTTP and MCP projections and the
  contract's client catalog leave them out; in-process calls and jobs reach them. An app's own route sends whichever
  typed operations it chooses, as the caller it supplies, and the access policy decides there as anywhere
  ([Clients](clients.md#a-typed-client)).
- A subscription (`ISubscription<TItem>`) is declared like an operation, authorized and admitted as it opens, and holds
  no transaction ([Subscriptions](subscriptions.md)).
- `OperationContext.Now` is the handler's one time, at Postgres's microseconds. The audit's own time is the database's
  `now()`, so a caller can't backdate it.
- Every aggregate root has a version, Postgres's `xmin`, so two operations changing one aggregate at once can't both
  commit (409 `store.stale`). A change to a child row locks its root first and writes the root's row once per save that
  changes it, so a change anywhere in the aggregate is a change of the root; an edit held to what its caller saw is an
  `IVersionedOperation<TId>` ([Aggregates](aggregates.md)).
- A write says what its repeat does, and one sent again under its key answers its first result
  ([a write sent again](#a-write-sent-again)).
- Only the dispatcher commits, but a handler or an adapter may flush (`IFlush`), so a later query sees its writes or its
  answer carries what the save wrote ([A flush](aggregates.md#a-flush)). `SaveChanges` stays banned (LEVEE004).
- A test over an app with a Composition project adds its own operations on top: `AddLeveeOperations(...)` then the
  generated `AddLeveeTestOperations()`. Only generated code builds the catalog (LEVEE020).

## Its scope

Every operation declares one scope ([LEVEE106](rules.md#levee106-every-operation-declares-its-scope)): its input's
(`IScopedOperation`, its `ScopeKey` the tenant it names), its caller's (`CallerScoped = true`, from a principal that is an
`IScopedPrincipal`: an API key issued to one tenant), none (`Unscoped = true`: it sees no tenant's rows, only shared
tables), or every scope (`Platform = true`):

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

Each table of one scope's rows is held to it in the migration that creates it, by row-level security
([Postgres](postgres.md#you-write)):

<!-- snippet: postgres-migration -->
```csharp
protected override void Up(MigrationBuilder migrationBuilder)
{
    migrationBuilder.AddLeveeSchema(); // Levee's functions and its audit, made where they're missing
    migrationBuilder.CreateTable("notes", table => new
    {
        Id = table.Column<Guid>(type: "uuid"),
        Tenant = table.Column<string>(type: "text"),
        Text = table.Column<string>(type: "text"),
        CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone"),
    }, constraints: table => table.PrimaryKey("PK_notes", x => x.Id));
    migrationBuilder.EnableScopeIsolation("notes", "Tenant"); // a tenant's operations see and write only its rows
}
```
<!-- end-snippet -->

- `ScopeKey` sets `levee.scope` for the transaction, and `EnableScopeIsolation(table, column)` is the policy that holds a
  table to it (`ShareAcrossScopes(table)` for one every scope reads); a table the app's context maps without a policy, or
  a view it maps that reads one, fails the Host's start. The dispatcher refuses a missing or blank scope key.
- A caller-scoped job runs in the scope its enqueuer was authorized in; an input-scoped job, in the scope its input
  names; an unscoped job, in no scope; a platform job, at platform scope.
- Platform scope (`levee.platform`) sees every row, so the access policy decides who may run a platform operation
  (`AccessRequest.Operation.Platform`).
- A key of two parts, a tenant and its mode, is made by `WorkScope.Partitioned(partition, subscope)` and read back as
  `context.Scope.Partition` and `Subscope`, never parsed by hand; a table every subscope of a partition shares is
  `EnableScopePartitionIsolation`. A partition under a parent (a project under its organization) reads that parent's rows
  through `EnableScopeParentIsolation`, the parents named by `EnableScopeParents` in the app's own table, never in the key
  ([Postgres](postgres.md#setup-as-the-owner)).
- Inside a scope, a holder (an app's agent, a source) holds rows its siblings never reach: its caller's
  (`IHeldPrincipal`), never part of the key, read as `context.Scope.Holder`. An operation reaching every holder's rows
  declares `Holders = Holders.Any`, shown in the catalog ([a holder inside a scope](postgres.md#a-holder-inside-a-scope)).

**Held:** exactly one scope per operation ([LEVEE106](rules.md#levee106-every-operation-declares-its-scope)); the
dispatcher refuses a blank key, the Host doesn't start while a table the context maps has no policy, and Postgres's
row-level security holds every statement to the transaction's scope, the table owner's included
([Postgres & RLS](postgres.md#outside-an-operation)). **You decide:** what a scope is (a tenant, a team, an account), which
tables are one scope's and which every scope shares, and who may run a platform operation.

## A write sent again

A write says what its repeat does
([LEVEE105](rules.md#levee105-operations-with-effects-declare-their-idempotency)): an edit held to the version its caller
saw is `Idempotent`, its repeat stale; a create whose caller picks the id is `Conflicts`, its repeat refused as a second
insert of that id (`CreateNote`, [above](#you-write)); another write whose repeat is harmless is `Idempotent`; and one
that acts outside the platform (`Effects.External`) is `Idempotent`, always. A caller that sends a write again itself,
after its answer was lost, sends it under an idempotency key: sent again with it, the write answers its first result
instead of writing twice, and equal requests at once make one write.

<!-- snippet: client-send-again -->
```csharp
// The note's id is the caller's, and so is the key made of it: sent again after its answer was lost, it's answered what
// the first send committed, where without the key the repeat would be refused as a second note of that id.
public Task<Result<NoteView>> WriteAsync(Guid id, string tenant, string text, CancellationToken ct) =>
    notes.SendAsync(new CreateNote(id, tenant, text), $"notes.create:{id}", ct);
```
<!-- end-snippet -->

- **The key** goes as the `Idempotency-Key` header, `LeveeClient.SendAsync(operation, key, ct)`, or in process
  `Dispatcher.SendAsync(operation, principal, key, ct)`. It's held to the caller who signs in, in the same scope, with the
  same input, for `IdempotencyKeyLifetime` (24 hours); an anonymous caller's is `idempotency.invalid_key`, other input
  under a key that committed is `idempotency.mismatch`, and a write refused kept nothing, so its key sent again is a new
  write ([Clients](clients.md#a-typed-client)).
- **A result carrying a `[Secret]`** isn't kept, so its repeat answers `idempotency.replayed`.
- **`LeveeClient`** gives each write a key of its own by default, kept across its retries, so its own retries write once.

**Held:** a write declares its idempotency, and an `External` one is `Idempotent`
([LEVEE105](rules.md#levee105-operations-with-effects-declare-their-idempotency)); a `Conflicts` create whose id is made
each call is refused as it runs ([run-time checks](reference/run-time-checks.md#conflicts-repeatable)); a key is claimed in
the write's own transaction, and its answer replayed only where and for whom it was sent
([Postgres & RLS](postgres.md#per-operation)). **You decide:** what a repeat of each write does, and the key a caller
sends: made of what durably names the write (the id it picks), never a new one per send.

## The app's own facts about an operation

An attribute of the app's marked `[OperationMetadata]`, put on an operation, is captured into the catalog with it: read
back as `descriptor.Get<T>()` wherever a descriptor is (the access policy's `AccessRequest.Operation`, `ListsAsync`'s
operation, an outcome's), and shown by `GET /ops` beside the operation's input and result schemas, under `metadata`: each
attribute an object of its properties, keyed by its name without `Attribute` (`Feature`), or by its full name where
another on the operation shares that name (its assembly-qualified name where two assemblies' types share that); one put on more than once (`AllowMultiple`) is `Feature#1`, `Feature#2`, in
the order it's declared; a key still taken (by a name another .NET language allows) gains `~2`, `~3`.

<!-- snippet: operation-metadata -->
```csharp
// The app's own fact about an operation, declared where the operation is: the catalog keeps it, so the access policy, an
// outcome and GET /ops each read it from there, never from a list of operation names kept beside it.
[OperationMetadata]
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class FeatureAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}
```
<!-- end-snippet -->

<!-- snippet: operation-metadata-use -->
```csharp
[Operation("notes.schedule_reminder", "member", Summary = "Reminds the tenant's followers of a note tomorrow morning.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
[Feature("reminders")]
public sealed record ScheduleReminder(Guid NoteId, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

**Held:** the generator writes it into the catalog from the contract, and only generated code builds the catalog
([LEVEE020](rules.md#levee020-the-catalog-is-the-generators)), so what's read is what the operation declares.
**You decide:** the attribute, what it says, and what reads it: Levee shows it in `GET /ops` and decides nothing by it.

## A quota

How often something is done (invitations per day, lookups per hour) is declared on the operation, never counted by its
handler: a count then an insert lets two calls past the last slot at once, and a count in an admission reserves for a call
that may never run (LEVEE117).

<!-- snippet: invitation-contract -->
```csharp
// An owner invites by address, never by an opaque subject they can't know; inviting one again refreshes it. A tenant sends
// at most 50 a day, counted with the invitation's own write.
[Operation("members.invite", "owner", Summary = "Invites an email address or phone number to the tenant, with its roles.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
[Quota("invitations", By = QuotaBy.Scope, Limit = 50, WindowSeconds = 86400)]
public sealed record InviteMember(string Tenant, [property: Personal] string Address, IReadOnlyList<MemberRole> Roles) : IOperation<TenantInvitation>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The invitee's side, before they're in the tenant: theirs to list and decline in no one's scope, and to accept in the tenant's,
// as the write that makes them a member (scope.uninvited when no invitation to one of their verified addresses is pending;
// invitation.another_address when the one its link named is pending to an address this account doesn't hold).
[Operation("invitations.mine", "person", Summary = "The invitations pending for the caller's verified addresses.", Unscoped = true)]
public sealed record MyInvitations : IOperation<IReadOnlyList<MyInvitation>>;

[Operation("invitations.accept", "person", Summary = "Accepts the invitation to a tenant, joining it with its roles.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record AcceptInvitation(string Tenant, Guid? Invitation = null) : IOperation<MyTenant>, IScopedOperation, IAcceptsInvitation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("invitations.decline", "person", Summary = "Declines an invitation.", Unscoped = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record DeclineInvitation(Guid Invitation) : IOperation<bool>;
```
<!-- end-snippet -->

- **What it counts by:** `QuotaBy.Subject`, each caller's own count wherever it calls, `QuotaBy.Scope`, each tenant's
  whoever calls, `QuotaBy.Member`, each value of a member of the input whoever sends it (below), `QuotaBy.Parent`, each
  organization's across its projects, or `QuotaBy.Platform`, one count for every call (below). Operations naming one
  quota share its count, and declare it alike, or the Host doesn't start.
- **A window** is fixed, `WindowSeconds` long (up to 31 days), on the epoch's multiples of it by the database's clock: a
  caller may spend a window's limit at its end and the next's at the next's start.
- **A write** is counted in its own transaction, after its admissions and after its idempotency key's answers, so a repeat
  its key answers isn't counted and a write that rolls back gives its call back. The price: one count's writes wait on each
  other to their commits, as two writes of one row do.
- **A read** may not write its transaction, so it's counted apart, before its kept answer (a `[Cached]` answer is a call
  too) or its handler, and stays counted. A count that can't be taken refuses it, unless it declares
  `WhenUncounted = Uncounted.Allow`, which logs it and lets it through.
- **Past the limit** the call is `quota.exceeded`, `Unavailable`, with `RetryAfter` the time until its window ends (the
  `Retry-After` header): `LeveeClient` waits for it only within its retry window, and a job snoozes until it. Over HTTP
  it's 429, not the 503 of its kind: it's the caller's own rate, and a client, a gateway or a balancer reads a 503 as the
  platform down. Its problem still says `unavailable` and transient, so a client branches on its code as on any other.
- **A limit per plan:** where the app composes `Levee.Plans`, a `[PlanLimit]` on a plan holds each partition on it to
  its own limit for a quota counted by scope, in place of the declared one; the count is still this one, taken here
  ([A quota's limit per plan](plans.md#a-quotas-limit-per-plan)).
- A count of a call made from inside another call of the same quota (a handler sending one) waits on its sender's count,
  which isn't committed yet: past five seconds it's `store.contention`, never a wait forever.

**Held:** a quota that can't be counted as declared, or one declared two ways, stops the Host ([startup
checks](reference/startup-checks.md#operations)); a count is one statement in Postgres that two calls can't both pass at
its last slot, a write's taken in its own transaction, so a rollback gives it back. **You decide:** the limit, the
window, what it counts by, and whether a read whose count can't be taken runs (`WhenUncounted`).

### Counted across an organization or the platform

What an organization buys (messages a day for its whole account) is counted across its projects: `By = QuotaBy.Parent`
counts every call in any project under one organization, in any of its subscopes, and at the organization's own level, as
one count. `By = QuotaBy.Platform` counts every call as one, whoever makes it.

- **The parent is the database's:** the one the call's transaction is pinned to as its unit of work opens
  ([a parent above the partition](postgres.md#setup-as-the-owner)), never one the input or the caller names; a read is
  counted under the parent its own transaction reads as, even if its project moves before the count.
- **Under no parent,** a call is refused `scope.parent` and nothing is counted, a read too whatever its `WhenUncounted`
  says; an operation that runs in no partition (`Platform`, `Unscoped`) can't count by its parent, or the Host doesn't start.
- **A shared count is shared knowledge:** each tenant learns, from its refusal, that the others spent it, and one can spend
  it for all. Count across the platform only a limit that's the platform's own (a vendor account it holds).
  [Why](decisions/a-quota-counted-across-a-parent-or-the-platform.md).

### Counted by a member of the input

Sign-ups per address are counted by the address, whoever sends it: `By = QuotaBy.Member` names the input's member with
`Member = nameof(...)`.

<!-- snippet: quota-by-member -->
```csharp
// Anyone may join, three times a day per address, whoever sends it: counted by the address its value object normalized, and
// kept under a keyed digest of it, never the address.
[Operation("waitlist.join", "anyone", Summary = "Joins the waitlist with an email address.", Unscoped = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
[Quota("waitlist.joins", By = QuotaBy.Member, Member = nameof(Address), Limit = 3, WindowSeconds = 86400)]
public sealed record JoinWaitlist([property: Personal] EmailAddress Address) : IOperation<Unit>;
```
<!-- end-snippet -->

- **One value however it's sent:** the member is read once the input is, and counted as Levee writes it: a string's text,
  a Guid lower case, an integer's digits. `"\u0061da@example.com"` and `"ada@example.com"` are one address; `"Ada@…"` is
  another unless its value object's parse lower-cases it, as `EmailAddress`'s does. What's the same value is the app's to
  say, in its value object; Levee folds no case. The member is a `string`, `Guid`, `int` or `long`, or a value object written
  as one, never nullable, or the Host doesn't start; one with a default that isn't sent counts as its default.
- **Where it's counted:** in the scope the operation runs in, each scope's apart, so one tenant learns nothing of what
  another sends; across the platform for one that runs in none (`Unscoped`, `Platform`, each apart). Operations sharing
  the quota count a member of one type, in the same kind of place.
- **Never the value:** the Host sends the database the SHA-256 of the value, and the database keeps the count under its
  HMAC by a secret made with Levee's schema and read by no role but the owner, keyed with the quota's name and the scope:
  every Host counts one value alike, through any deploy, and the row names no one. The refusals and Levee's logs name the
  member, never its value. Mark the member `[Personal]` when it's a person's, so the audit and outcomes redact it as they
  would anywhere. A bind-parameter log (`log_statement = all`) shows the unkeyed SHA-256, which a guess can be checked
  against: don't keep one where the member is personal, as for any statement the app runs with it.
- **One limit across a deploy** holds while every replica serving its window counts it the same way: what it counts by,
  its member, and the value object's normalization. A change to any of them counts apart from the old replicas until they
  drain, and a renamed quota starts afresh; where an unbroken limit matters, change it once the old replicas are gone
  and the window it changed in has ended.

## How an operation ended

An `IOperationOutcome` is told how every operation ended, a refusal included, after its unit of work committed or rolled
back, in a DI scope of its own. `OperationOutcome` carries the operation, its scope, the principal, the `Error` (null when
it committed), its input as the audit keeps it and, for a success, its `Result`: what the caller got, with every
`[Secret]` and `[Personal]` value redacted as the audit's copy is ([Security](security.md#redaction)). The caller waits for
the recorders, together, up to `LeveeOptions.OutcomeTimeout` (5 seconds); past it they're cancelled and logged. It runs as
no call's: what it keeps, it keeps by dispatching an operation of its own
([a record that outlives its operation's rollback](#a-record-that-outlives-its-operations-rollback)). Registered where the
app composes (`services.AddRefusalLog()`), each recorder is told every operation:

<!-- snippet: operation-outcome -->
```csharp
// Every refusal of a caller, by its feature: told after the unit of work rolled back, so nothing the refused call wrote can
// take it back with it. It names the caller's subject and the code, never the input.
internal sealed partial class RefusalLog(ILogger<RefusalLog> log) : IOperationOutcome
{
    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct)
    {
        if (outcome.Error is { Kind: ErrorKind.Forbidden } refused)
        {
            Refused(log, outcome.Operation.Name, outcome.Operation.Get<FeatureAttribute>()?.Name, outcome.Principal.Subject, refused.Code);
        }
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Operation} ({Feature}) refused {Subject}: {Code}")]
    private static partial void Refused(ILogger logger, string operation, string? feature, string subject, string code);
}

public static class OutcomeComposition
{
    public static IServiceCollection AddRefusalLog(this IServiceCollection services) => services.AddScoped<IOperationOutcome, RefusalLog>();
}
```
<!-- end-snippet -->

The docs' Examples show it unregistered, so their tests run as an app with no recorder: with one, every call's result is
also written as its contract and read back, redacted, for the recorder to be handed.

**Held:** it's told after the unit of work commits or rolls back, so nothing it does is rolled back with the operation;
the input and `Result` it's handed are redacted as the audit's ([Security](security.md#redaction)); one that throws is
logged, and one past `OutcomeTimeout` cancelled and logged, the caller's answer unchanged. **You decide:** what it keeps
and where (a row, through an operation of its own; a log; a metric), and `OutcomeTimeout`.

## A record that outlives its operation's rollback

A record that has to stay whatever its operation comes to (an attempt kept when what it tried fails, a refusal counted)
is an operation of its own, committed in a unit of work of its own. It's the platform's bookkeeping about the caller's act,
as the audit is, so it runs as the system, and who caused it is its data (the caller's subject, a field of its input):
run as the caller, the access policy would grant every caller the right to write it, and the audit would show them
writing what they never asked to. The handler takes an interface of Application's, and a Composition class implements it
by sending the record through the `Dispatcher` as a `SystemPrincipal` it makes there and hands to nothing (LEVEE021). A
billed vendor send's record is Levee's own ([Vendor calls](providers.md#a-send-the-vendor-bills-for)).

The record, internal so no client sends it, with whoever tried the restore in its input:

<!-- snippet: outliving-record-operation -->
```csharp
// The record that has to outlive the restore's rollback: the platform's own bookkeeping, sent by no client, run as the
// system, with who tried the restore carried as data.
[Operation("notes.restore_attempted", "system", Summary = "Records that a restore was tried, whether or not it committed.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record RecordRestoreAttempt(Guid Id, string Tenant, string Export, int Lines, string TriedBy) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

What the handler takes, in Application:

<!-- snippet: outliving-record-port -->
```csharp
// What the handler takes: sending the record is the composing code's, so it commits in a unit of work of its own.
public interface IRestoreLog
{
    Task<Result<Unit>> AttemptedAsync(RecordRestoreAttempt attempt, CancellationToken ct);
}
```
<!-- end-snippet -->

The handler records first, and its own refusal after rolls back its writes and none of the record's:

<!-- snippet: outliving-record-handler -->
```csharp
internal sealed class RestoreNotesHandler(IRestoreLog log, INotes notes) : IOperationHandler<RestoreNotes, int>
{
    public async Task<Result<int>> HandleAsync(RestoreNotes operation, OperationContext context, CancellationToken ct)
    {
        // First, and committed on its own: whatever the restore comes to, the attempt stays.
        var logged = await log.AttemptedAsync(new RecordRestoreAttempt(context.NewId(), operation.Tenant, operation.Export, operation.Lines.Count,
            context.Principal.Subject), ct);
        if (!logged.IsSuccess)
        {
            return logged.Error;
        }
        foreach (var line in operation.Lines)
        {
            if (line.Length > Note.MaxLength)
            {
                // Rolls back every note this restore added, and none of the attempt.
                return Error.Validation("notes.too_long", $"A note holds at most {Note.MaxLength} characters.");
            }
            await notes.AddAsync(Note.Create(context.NewId(), operation.Tenant, line, context.Now), ct);
        }
        return operation.Lines.Count;
    }
}

internal sealed class RecordRestoreAttemptHandler(IRestoreAttempts attempts) : IOperationHandler<RecordRestoreAttempt, Unit>
{
    public Task<Result<Unit>> HandleAsync(RecordRestoreAttempt operation, OperationContext context, CancellationToken ct)
    {
        attempts.Add(RestoreAttempt.Record(operation.Id, operation.Tenant, operation.Export, operation.Lines, operation.TriedBy, context.Now));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}
```
<!-- end-snippet -->

Composition sends it as the system, and registers what sends it (`services.AddRestoreLog()`, called where the app
composes); the access policy grants `"system"` to a `SystemPrincipal`, which only code where the app composes makes:

<!-- snippet: outliving-record-sender -->
```csharp
// Composition: the record sent through the Dispatcher as the system, made here and handed to nothing, in a unit of work
// of its own that commits before the restore goes on.
internal sealed class DispatchedRestoreLog(Dispatcher dispatcher) : IRestoreLog
{
    private static readonly SystemPrincipal Bookkeeping = new("restore-log");

    public Task<Result<Unit>> AttemptedAsync(RecordRestoreAttempt attempt, CancellationToken ct) => dispatcher.SendAsync(attempt, Bookkeeping, ct);
}

public static class RestoreComposition
{
    public static IServiceCollection AddRestoreLog(this IServiceCollection services) => services.AddScoped<IRestoreLog, DispatchedRestoreLog>();
}
```
<!-- end-snippet -->

The record commits before the handler goes on, on a connection apart from the operation's, so the two hold two
connections while it runs; a test of the handler alone takes a fake of the interface.
`docs/Examples/Examples.Tests/Notes/RestoreNotesTests.cs` holds the record to committing when the restore fails after it.

A retry doesn't record it twice. A write sent with an idempotency key (a client's, or a process step's) that rolled back
is run again by its retry, and each write its handler sent that committed on its own is kept under a key of the parent's,
by its place among the parent's sends of that operation: the retry's first send of it is answered what the first attempt's
first send committed, its second the second's, and a place no earlier attempt reached runs. The place is the identity, not
what's sent, since the retry builds its input anew (`context.NewId()`, `context.Now`): a handler whose sends branch on
something that moves between attempts is answered, in a place, what an earlier attempt's send there committed. A send with
a key of its own keeps it, compared by what it's sent as a caller's is. A job's operation, run again by Oxbow, has no key,
so what it sent runs again, as a repeat of what it declares allows.

**Held:** only code where the app composes makes the `SystemPrincipal` it's sent as
([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)), and Composition only sends
it, calling no port ([LEVEE015](rules.md#levee015-composition-wires-the-application-never-drives-it)); `Internal = true`
keeps it out of every client's projection; it commits in a unit of work of its own, so the parent's rollback leaves it.
**You decide:** what the record holds, the interface the handler takes, and what the handler does when the record fails.

## Known limits

None now. 0.17.0's, a holder's length in the idempotency and once-send ledgers' keys, is gone in 0.17.1: a holder of
any length is keyed by its SHA-256 once it's long ([the decision](decisions/a-holder-of-any-length-in-the-ledgers.md)).
In 0.17.2 so is a whole key's: each ledger holds its key by the SHA-256
([the decision](decisions/a-ledger-key-of-any-length.md)).

## What holds it

- **The build:** an operation is a public record with `[Operation]` (LEVEE104), declares its idempotency when it writes
  (LEVEE105) and exactly one scope (LEVEE106), has exactly one handler (LEVEE101–103), and fails only with the codes it
  declares (LEVEE110). Only the dispatcher saves and commits (LEVEE004), nothing locates services (LEVEE005), and only
  where the app composes is a principal made (LEVEE021). The [rules](rules.md) have each one's why and shape.
- **Startup:** a quota that can't be counted as declared, or one declared two ways, stops the Host; a port whose setting names no adapter of its stops the Host as it starts, naming each one that's wrong;
  the [startup checks](reference/startup-checks.md) list what Levee refuses as it starts.
- **The database:** an operation that declares no write runs in a `read only` transaction, a write outside its scope
  fails row-level security, and its audit record commits with it ([Postgres & RLS](postgres.md#per-operation)); a
  quota's count is one statement two calls can't both pass at its last slot, and only `levee_quota_take` and
  `levee_quota_take_value` reach it; a Host counting by a member starts only where its role may run the second. Windows
  long ended go with Levee's periodic sweep.

## Your choice

`IAccessPolicy` decides who may run what, once, before the unit of work opens, where the app composes; an `IAdmission`
is a check that needs the transaction (a membership row, a lease): one that reads through a port lives in Application,
registered by Composition, and one that reads nothing of the app's in Composition. Both declare what they refuse with
(`[Refuses]`). A quota's limit, window and what it counts by (by a member, what's one value: its value object's parse),
and whether a read whose count can't be taken runs, are the app's. Everything else about the pipeline is Levee's.

## Not here

- [A hand-built HTTP envelope for the app's own clients](decisions/own-clients-use-map-levee-operations.md): `MapLeveeOperations`.
- [Reading tables before there's a caller](decisions/reads-before-a-caller-are-internal-operations.md): internal operations.
- [A paid vendor call's record that outlives a rollback](decisions/vendor-call-record-as-internal-operation.md): an
  internal operation of its own ([above](#a-record-that-outlives-its-operations-rollback)); a billed send's is Levee's.
- [Helpers and constants public from Composition](decisions/composition-exposes-only-registration.md): only registration.
- [A `--joins` flag on `generate operation`](decisions/generate-operation-joins.md): held; `Joins = Join.Found` or
  `Join.Invited` on the generated write.
- [A `Guid` scope key from `generate operation`](decisions/generate-operation-a-guid-scope-key.md): held; change the
  generated `string` to `Guid` and its key to `.ToString()`.
- [A quota's limit changed at run time, per client](decisions/a-quotas-limit-changed-at-run-time.md): the app's policy,
  under the declared limit; per plan, [`[PlanLimit]`](plans.md#a-quotas-limit-per-plan).
