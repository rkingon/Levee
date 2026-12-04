# Security

## Levee decides

Authorization is one decision per operation, isolation is Postgres's, and every committed write is audited in its own
transaction, redacted and append-only, so an app's security rests on its access policy and its principals rather than on
every handler remembering. Wrong code fails the build, and what the build can't see fails at start or in the database:
the guarantees are against mistakes, not code that means harm ([Footholds](#footholds)).

## You write

Who the caller is, made where the Host authenticates and never from what the caller sends: an app's own principals, and
the delegate `MapLeveeOperations` takes ([the Host](operations.md#you-write)).

<!-- snippet: principals -->
```csharp
// Public, as a principal the Host's tests send as is.
public sealed record Member(string Subject, string Tenant) : Principal(Subject);

internal sealed record Operator(string Subject) : Principal(Subject)
{
    // The company's own staff: what their work is recorded as, and left out of a drain of what customers did.
    public override SubjectKind Kind => SubjectKind.Operator;
}

internal static class Authentication
{
    // Who the request runs as, from what the Host's authentication verified; null answers 401. The subject is kept in the
    // audit as it is, so it's an opaque id (the token's sub), never an email or a name.
    public static Principal? Principal(HttpContext http)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            return new AnonymousPrincipal();
        }
        if (http.User.FindFirstValue("sub") is not { } subject || string.IsNullOrWhiteSpace(subject))
        {
            return null;
        }
        if (http.User.IsInRole("operator"))
        {
            return new Operator(subject);
        }
        return http.User.FindFirstValue("tenant") is { } tenant && !string.IsNullOrWhiteSpace(tenant) ? new Member(subject, tenant) : null;
    }
}
```
<!-- end-snippet -->

Who may do what, in one place, by the operation's access word and its scope, and what a caller is shown, by the same
words ([below](#what-a-caller-is-shown)):

<!-- snippet: access-policy -->
```csharp
[Refuses("access.denied")]
internal sealed class AccessPolicy : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            ("member", Member m) when request.Scope.Key == m.Tenant => null, // a member, in their own tenant only
            ("member", WebhookConnection c) when request.Input is CreateNote && request.Scope.Key == c.Tenant => null, // a webhook, its one write
            ("platform-admin", Operator) when request.Scope.Platform => null,
            ("system", SystemPrincipal) => null, // the platform's own work, sent only by code where the app composes
            ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
            var (access, _) => Error.Forbidden("access.denied", $"Nothing grants '{access}' here."),
        });

    // What a caller's tools/list and GET /ops show: what some scope grants them, by the same words. It only hides; each call
    // is still AuthorizeAsync's.
    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        ValueTask.FromResult((operation.Access, principal) switch
        {
            ("member", Member) or ("platform-admin", Operator) or ("system", SystemPrincipal) or ("anyone", _) => true,
            _ => false,
        });
}
```
<!-- end-snippet -->

What's personal and what's secret, marked where the contract declares it:

<!-- snippet: security-marks -->
```csharp
[Operation("keys.issue", "member", Summary = "Issues an API key for a tenant's integration.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts)]
public sealed record IssueKey(Guid Id, string Tenant, [property: Personal] string ContactEmail) : IOperation<IssuedKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record IssuedKey(Guid Id, [property: Secret] string Key); // answered once, by the write that makes it
```
<!-- end-snippet -->

A policy that grants by the access word alone lets a member into whatever tenant the input names, and fails the build
(LEVEE113):

<!-- snippet: levee113-wrong -->
```csharp
[Refuses("access.denied")]
internal sealed class AccessPolicy : IAccessPolicy
{
    // Any member, in whatever tenant the input names
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is Member ? null : Error.Forbidden("access.denied", "Sign in."));
}
```
<!-- end-snippet -->

Code inside the app acts as its caller. A principal made there acts as someone the caller isn't, and fails the build
(LEVEE021):

<!-- snippet: levee021-wrong -->
```csharp
public Task<Result<IReadOnlyList<TenantView>>> EveryTenantAsync(CancellationToken ct) =>
    dispatcher.SendAsync(new ListTenants(), new SystemPrincipal("directory"), ct); // runs at platform scope, whoever asked
```
<!-- end-snippet -->

## Who trusts what

| Part | Trusted for | Held by |
|---|---|---|
| The Host's authentication | Who the caller is: it makes the principal | The app; Levee takes the principal as given |
| The principal | What the access policy decides on, and the audit's subject | Made only in Composition, a Host, a Tool or a test (LEVEE021); never read from the input; never with a blank subject |
| The access policy | Whether this caller may run this operation in this scope | Asked once per operation, before the transaction opens; reads the scope's key (LEVEE113) |
| The scope | Which rows the operation reaches, and who the jobs it enqueues run as | Set by the unit of work as transaction settings (`levee.scope`, `levee.platform`, the parent its partition is under, `levee.parent`, and its caller's `levee.subject`, `levee.system`, `levee.caller_scope`); row-level security holds every table, and every job inserted, to it |
| The runtime role | Nothing beyond its grants | No superuser, owns nothing, doesn't bypass row-level security; granted Levee's tables a policy holds and, with jobs, enqueuing alone: it sees only what its own transaction enqueued ([Postgres & RLS](postgres.md#the-runtime-role)) |
| The jobs role | Working Oxbow's queue: claiming, running and finishing jobs, a process's steps | A login of its own, no superuser, owning nothing, granted Oxbow's tables alone; start refuses one that reaches an app's table, or the runtime role in its place. A job's operation runs through the pipeline as the runtime role ([Jobs](jobs.md#the-jobs-role)) |
| The audit | Who ran which write operation, when, with what input, and the aggregates its saves wrote | Appended only through `levee_audit_write`, at the database's time; never changed or removed by the runtime role |
| The owner | Everything | Runs migrations and grants from a Tool; never the app's connection |

A job runs as a `JobPrincipal` for whoever enqueued it, and the access policy decides again when it runs; an
`IJobPrincipals` turns that back into the app's own principal, as it is now ([Jobs](jobs.md)).

## Footholds

What someone who has each can and can't do:

| With | Can | Can't |
|---|---|---|
| A caller's credentials | Run what the access policy grants that principal, in the scopes it grants | Reach a tenant the policy doesn't grant by naming it in an input; see a `[Secret]` again after the write that issued it |
| A forged input (another tenant's key, a subject) | Nothing the policy didn't grant: the scope it names is what the policy judges | Choose its own principal: the Host made it from credentials |
| Code of the app's that's wrong, not hostile | What the build doesn't refuse | Commit, open a connection, set the scope, make a principal, write the audit or skip the pipeline by any shape the build knows; reach a table of its own that has no policy; read, change or remove a queued job but its own transaction's, learn whether another caller's job is queued, enqueue one that runs as anyone but its caller, where its caller may run, or notify Oxbow's channels |
| Code running as the app's role that means harm (reflection, a raw connection, SQL the build can't see), or a dependency the app trusts | Set the scope settings and read or write every tenant's rows the grants reach, unaudited; add a misleading audit record through `levee_audit_write`; with jobs, set the caller settings too and enqueue a job that runs as anyone, anywhere; send Oxbow's control messages (cancel, pause, resume), which Postgres grants no channel against; in a process that works the queue, reach the jobs role's data source it holds | Change, remove or backdate an audit record; reach a table the grants don't name; read, change or remove a queued job but its own transaction's; change the schema or the grants |
| The runtime role's password | The same as the line above, from outside the app | The same |
| The jobs role's password (held by each process that works the queue, never one that only enqueues) | Read and change every tenant's queued jobs: their inputs (a sealed one's excepted), steps and outcomes; send Oxbow's control messages; enqueue a job that runs as anyone | Read or write the app's tables; write the audit |
| A separate context's role | What the owner granted it: its library's schema, when provisioned so | Connect as the app's role: start refuses the same user name. Levee checks nothing else of its grants |
| The owner's password | Everything | (kept out of the app's process, so the app never holds it) |

Every table the runtime role reaches is held by a policy, checked as the Host starts. With jobs (`--jobs`), that
includes Oxbow's `oxbow_job`: it inserts only the columns Oxbow's enqueue names, a job waiting to run in no batch,
sequence or partition, one of Levee's naming the caller its unit of work runs as; it reads, and updates the `kind` of,
only the rows its own transaction inserted. A unique key is partitioned by who enqueued it, so a duplicate it's told of
is one of its caller's own jobs (one queued before the upgrade too, once its row says whose it is; a sealed one's can't,
so its twin is queued once more), and an enqueue the policy refuses is refused alike whatever is queued. A process's
write is held to its attempt in its own transaction, by a function of the owner's that holds it only for that process's
own caller, where it may write: any other call is refused alike, and locks nothing. It reads Oxbow's schema version, and
none of Oxbow's other tables. The jobs role reaches all of Oxbow's tables and none of the app's.

Three limits, each the same trust the rest of this page rests on:

- **A forged enqueue needs the settings.** A job naming another caller passes the insert policy only if the
  transaction's `levee.subject`, `levee.system` and `levee.caller_scope` say so, and SQL that sets them fails the build
  (LEVEE004), as SQL setting `levee.scope` does for every table a policy holds.
- **The jobs role's credential is in the process that works the queue.** Hostile code in that process can reach it. The
  stronger boundary is the worker as a process of its own: a Host that works the queues, given `Postgres:Logins:jobs`,
  and the Host that serves requests enqueuing only, `AddLeveeOxbow(jobs: null)`, with no jobs login at all
  ([which process works which queue](jobs.md#which-process-works-which-queue)).
- **A process's keys say whether its job is live.** Levee's sweep of a process's idempotency keys removes them once its
  job completes or is deleted, so a key's surviving tells the tenant whose process it is that the job is still queued or
  running: its own process, by its own keys.

Postgres grants no privilege on a channel, so the app's role could notify Oxbow's (`oxbow_control` cancels, pauses and
resumes jobs); SQL of the app's that does fails the build (LEVEE022), and Oxbow acting only on what its tables hold is
[open](decisions/oxbow-control-messages-held-to-the-queue.md). Separating tenants against hostile code is the database's roles (a role per tenant, a
database per service), not Levee's.

The audit is the dispatcher's record of each write operation, not a log of the database: a write inside an operation
(raw SQL and set-based writes included) is covered by its operation's record, which names the aggregates the unit of
work's saves wrote but not the rows other SQL changed; a write outside the pipeline (hostile code, the role's password,
the owner) has no record at all. Oxbow's own tables aren't audited; the operations a job runs are.

## Redaction

`[Secret]` is shown once: a password, a token, an issued key. `[Personal]` is data about a person (a name, an email, a
complaint), answered to its caller as it is but never kept where it can't be forgotten. Both mark a value wherever Levee
keeps it (an input, a result, a declared event) as it's serialized; the audit keeps the principal's subject and the scope's key as they are, so each is an opaque id (a token's
`sub`, a tenant's id), never an email or a name.

| Where | `[Secret]` | `[Personal]` |
|---|---|---|
| The audit (append-only) | `[secret]` in its place | `[personal]` in its place |
| `IOperationOutcome`'s input and `Result` | `[secret]` | `[personal]` |
| A product event, observed or committed ([Events](events.md#redaction-and-erasure)) | `[secret]` | `[personal]` |
| An audited child row's column | Kept as its marker; its value is never selected | The same |
| Every schema the catalog shows | Write-only on an input | As it is |
| A job's stored input | Refused, unless jobs seal it (`AddLeveeJobs(sealSecrets: true)` with Oxbow's `AddArgsEncryption` and its `UniqueKeySecret`, which [the Host refuses to start without](jobs.md#an-operation-as-a-job)) | As it is, or sealed with the rest of the input where jobs seal |
| A key's input hash (`levee_idempotency`) | The wire as received, hashed with the secret as its marker, so no digest of it is kept to try values against: a repeat under the key that differs only in it is the same request | As it is |
| A process step's write's key | Hashed with the run's keyed hash (Oxbow's `UniqueKeySecret`), so two writes that differ only in it stay two; an unsealed process refuses to send one from a step | As it is |
| A kept read's key (`[Cached]`) | Refused: a read whose input holds one isn't cached (LEVEE121) | Hashed as it is |
| A keyed write's kept answer (`levee_idempotency`), so a retry with the key gets it back | Never kept: a keyed repeat is 409 `idempotency.replayed` | Kept as answered, in its scope and for its subject alone, for the key's lifetime (`IdempotencyKeyLifetime`, 24 hours), until the key is claimed afresh or the owner's `LeveeSchema.SweepExpiredKeys()` runs ([held](decisions/a-keyed-answer-kept-as-answered.md)) |
| A result | Answered by the write that makes it, never replayed (a keyed repeat is 409 `idempotency.replayed`); a read answering one fails the build (LEVEE116) | Answered to its caller as it is; its copy in the audit, a product event and `OperationOutcome.Result` is `[personal]` ([built](decisions/personal-on-a-result.md)) |

A denial's log names the operation and the reason, never the caller.

- **Property-only.** On a positional record it's `[property: Secret]`; a bare `[Secret]` there would land on the
  constructor's parameter and protect nothing, so it doesn't compile.
- **Through the contract's shape.** A mark on an abstract or interface member holds for the property that implements it.
  A mark only the value's own type carries is seen when the member is written through an interface or is virtual: mark
  the member where the contract declares it.
- **Not a key.** The audit names every row it writes by its key, in the clear, so a marked key, a root's or a child's, is
  refused at start: key it by an id of its own and mark the value's column.

### An input only the handler reads

A sensitive identifier the handler sends on and nothing else may keep (a tax id for a credit pull) is `[property: Secret]`
on the input member, whatever its type:

<!-- snippet: secret-input -->
```csharp
// The handler reads the tax id and sends it on to the bureau; nothing else keeps it.
[Operation("credit.pull", "member", Summary = "Pulls an applicant's credit file.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record PullCredit(Guid Applicant, string Tenant, [property: Secret] TaxId TaxId) : IOperation<CreditPulled>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record CreditPulled(Guid Applicant, string LastFour);
```
<!-- end-snippet -->

The handler reads it as it was sent, through `LeveeClient`, HTTP, MCP or a job. Every schema shows it write-only; the
audit, outcomes and product events keep `[secret]`; a job carrying it is sealed; no hash that's kept is an unkeyed digest of it;
and no read answers it (LEVEE116). Its value object is written by its own converter as any other is: the mark is the
member's, so the converter needn't refuse to write it, and one that does can't be sent by `LeveeClient`, enqueued or
retried. What it prints is the value object's own (`ToString`), for a log line of the app's.

## What a caller is shown

A listing (MCP's `tools/list`, `GET /ops`) shows each caller what the policy's `ListsAsync` lists to them. A listing has no
input and no scope to judge, so it's asked by the principal and the operation alone, and answers true when some scope
would grant the operation to them, by the same access words `AuthorizeAsync` grants. A policy that doesn't answer it
lists every operation, as before, and `Levee.Mcp` asks no one who's listing.

It hides; it never grants. Every call is still `AuthorizeAsync`'s: an operation listed and refused in the scope the call
names answers the policy's refusal, and one hidden and called anyway answers exactly as it would listed, never as an
unknown operation. The catalog is published beside the Host and the tool names follow a fixed rule, so answering a hidden
one as unknown would protect nothing, and would make the listing a second policy to keep in step with the first.

- **Each caller's own.** Where the policy answers `ListsAsync`, `tools/list` asks the `Principal` delegate on each
  request, with no tool's parameters, keeps nothing per session, and answers `cacheScope: private`, so a shared gateway
  doesn't answer it to another caller. `GET /ops` always answers `Cache-Control: private`, keeping any stricter
  directive the host set (`no-store`). The server's tools stay the same for every session, so one caller's listing
  never sends another a `list_changed`.
- **As of the listing.** A grant revoked mid-session shows until the client lists again, and a call is refused; a grant
  added shows at the next listing.
- **No caller, no tools.** Where the policy answers `ListsAsync`, a `Principal` that answers null is shown none of the
  catalog's tools (every call would answer `unauthenticated`); `GET /ops` answers 401, as before.
- **A failure fails the listing.** Where the policy answers `ListsAsync`, a lookup or a policy that throws answers an
  error (`caller.unconfirmed`, `internal`), never every operation.
- **In the app's process.** An MCP server with no dispatcher (`Send`) has no policy to ask, so it lists what `Include`
  leaves.

## What holds it

- **The build** refuses every way it knows for the app's code to step around the pipeline: committing, opening a
  connection of its own, setting the scope settings, writing the audit, locating services, I/O in the core, calling the
  application from a Host, making or holding a principal outside where the app composes (LEVEE004, LEVEE005, LEVEE012,
  LEVEE013, LEVEE018, LEVEE021). An access policy reads the scope's key (LEVEE113) and refuses only with the codes it
  declares (LEVEE111); a check decides and doesn't act (LEVEE117); a read answers no secret (LEVEE116), and one found by a
  secret isn't cached (LEVEE121). Turning the rules
  off is refused too (LEVEE006, LEVEE009): by property, by severity or a global config's `build_property.Levee*`, by a
  generated-file header, or by a Test role on a project with no test framework.
- **The Host's start** refuses a second context, a context the guard can't reach, a separate context connecting as the
  app's role, a role row-level security doesn't bind, and a table or view it reaches that row-level security doesn't
  hold: connected as the app's role, before any hosted service starts, so the Host doesn't start
  ([startup checks](reference/startup-checks.md#postgres)). A database start didn't reach (a connection chosen per call)
  is checked by its first operation, answered `internal` until it holds.
- **At run time** the app's context refuses any command outside an operation's transaction: a seeder, a hosted loop, a
  context resolved by hand ([run-time checks](reference/run-time-checks.md#postgres)); a principal made with a blank
  subject is refused as it's made, and a projection answers it `internal`
  ([run-time checks](reference/run-time-checks.md#security)).
- **The database** refuses an undeclared write (a read-only transaction), a row outside the scope (row-level security),
  and any change to an audit record (no grant of it).
- **Every call is authorized, listed or not:** the projections ask `ListsAsync` only to list, and a tool or an operation
  it hides, called anyway, is refused by `AuthorizeAsync` as before.
- **Where it stops:**
  - **Hostile code and leaked credentials**, as [above](#footholds).
  - **A surface of the app's own** that picks an operation by a name it was handed (a `switch` over strings, a dictionary
    of factories) is a second catalog: ordinary code to the build. Every operation it sends still runs the pipeline, but
    its names, schemas and refusals are its own. `MapLeveeOperations` and `WithLeveeOperations` are the surfaces.
  - **What a save wrote, as EF tells it:** an aggregate's history names what the unit of work's saves wrote through EF,
    as ABP's entity history and Hibernate Envers name their ORM's. A save callback or interceptor that stops EF's account
    and the database's agreeing (suppressing the save, accepting its changes itself, clearing the change tracker), a
    session's `search_path` changed mid-operation, and raw SQL or a set-based write of a root's table are outside it.
    The ordinary shapes are refused: a callback that tracks or moves a root or a child once the save writes, a save
    interceptor registered after Levee's, a flush inside a save, a set-based write of a child table.
  - **What a caller is shown against what they're granted:** no rule can hold `ListsAsync` to `AuthorizeAsync`. Listing
    what the policy refuses only shows it, and hiding what it grants only hides it; the policy's tests hold the two
    together (`AccessRequests.For(...).Operation` is the operation to ask `ListsAsync` about).
  - **SQL of the app's own that runs as someone else:** a `security definer` function a migration creates runs with its
    owner's rights, which row-level security may not bind. Levee's own (`levee_audit_write`) is held by the audit's
    insert policy when the schema's owner is an ordinary role (no superuser, not bypassing row-level security); an
    app's is the app's to answer for, as any grant of its own is.

## Your choice

- **Who the caller is:** the Host's authentication and the principals it makes (an `IScopedPrincipal` for credentials
  bound to one tenant, its operations `CallerScoped = true`; an `AnonymousPrincipal` for what anyone may do). Before
  the identity provider is wired, Development's sign-in is Levee's mechanism carrying the app's shape: the claims a web's
  `AddLeveeDevelopmentSignIn` asks for are the app's to name, and the Host's same delegate makes the principal from them
  as from its provider's token. It's unsigned, so the Host and the web each refuse to start with it outside Development
  ([Webs](web.md#signing-in)). In production it's an identity provider's, never a scheme of the app's own
  ([Sign-in](sign-in.md)).
- **Who may do what:** the app's one `IAccessPolicy`, before the transaction opens, and an `IAdmission` for a check that
  needs it (a membership row, a lease); each declares what it refuses with `[Refuses]`. What each caller is shown is the
  same policy's `ListsAsync`, or everything when it doesn't answer it. No rule knows the app's tenancy, so the policy's
  own tests hold it: the scaffold's test its default (another tenant's scope, the platform's and an anonymous caller each
  refused), and `Levee.Testing`'s `AccessRequests.For` makes the request for each grant the app adds.
- **Who a job runs as:** an `IJobPrincipals`, restoring the enqueuer as they are now.
- **What's personal and what's secret:** `[Personal]` and `[Secret]`, on the contract.

How each decision is enforced (once, before the handler; isolation by the database; the audit) is Levee's.

## Not here

- [A rule that refuses a grant not comparing the caller's tenant with the scope](decisions/the-policy-is-the-apps-the-scaffold-tests-its-default.md):
  the policy is the app's; the scaffold tests its default, and the app tests each grant it adds.

- [Sign-in endpoints that run internal operations as a principal taken from the request](decisions/sign-in-endpoints-stay-in-the-host.md):
  in the Host, which authenticates.
- [Production sign-in the app writes itself](decisions/production-sign-in-through-an-identity-provider.md): an identity
  provider, the principal made from its claims ([Sign-in](sign-in.md)).
- [A server-to-server API's client-credentials token endpoint](decisions/client-credentials-token-endpoint.md): in the
  Host, reading its clients through one internal operation that answers every refusal alike, in the same time.
- Open: [a Host route that sends a link's token for the operation to check](decisions/link-route-in-the-host.md): the
  token is the caller, made a principal where the app authenticates ([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)).
- [Reading tables before there's a caller](decisions/reads-before-a-caller-are-internal-operations.md): internal
  operations.
- [A keyed write's answer kept in the clear](decisions/a-keyed-answer-kept-as-answered.md): a write whose answer needn't
  carry a personal value answers its id, and the caller reads the rest; the owner's sweep bounds how long a row stays.
- [Handing a secret to a vendor before the operation commits](decisions/secret-handover-as-a-job.md): a job, which
  commits with the operation.
- [An input-only marker, or a value object that refuses to be written](decisions/an-input-only-the-handler-reads.md):
  `[property: Secret]` on the input member ([above](#an-input-only-the-handler-reads)).
