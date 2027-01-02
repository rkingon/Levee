# Security

## Levee decides

Authorization is one decision per operation, isolation is Postgres's, and every committed write is audited in its own
transaction, redacted and append-only, so an app's security rests on its access policy and its principals rather than on
every handler remembering. Wrong code fails the build, and what the build can't see fails at start or in the database:
the guarantees are against mistakes, not code that means harm ([Footholds](#footholds)).

## You write

Who the caller is, made where the Host authenticates and never from what the caller sends: an app's own principals,
where it composes,

<!-- snippet: principals -->
```csharp
// The callers the Host's own delegate makes (Authentication.Principal): internal, as Composition exposes only its
// registration (LEVEE014), and the Host and the tests see them (InternalsVisibleTo).
internal sealed record Member(string Subject, string Tenant) : Principal(Subject);

internal sealed record Operator(string Subject) : Principal(Subject)
{
    // The company's own staff: what their work is recorded as, and left out of a drain of what customers did.
    public override SubjectKind Kind => SubjectKind.Operator;
}
```
<!-- end-snippet -->

and the delegate `MapLeveeOperations` takes, in the Host ([an external provider's](sign-in.md#an-external-provider)):

<!-- snippet: authentication -->
```csharp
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
            // A person's own account, closed or deleted by that person alone: no delegate, client or owner of another tenant.
            (_, var caller) when request.Input is CloseAccount or DeleteAccount => caller is Person p && request.Scope.Key == p.Subject ? null
                : Error.Forbidden("access.denied", "An account is closed by its own person."),
            ("member", Member m) when request.Scope.Key == m.Tenant => null, // a member, in their own tenant only
            ("member" or "owner", Person) => null, // a person signed in: the database holds them to the tenants they belong to, by role
            ("person", Person) => null, // what any person may do before they belong: found a tenant, answer an invitation
            ("account", Person p) when request.Scope.Key == p.Subject => null, // their own account, never another's
            ("member", TenantClient c) when request.Scope.Key == c.ScopeKey => null, // a tenant's server, in its own scope key, mode and all
            ("member", OrganizationClient) => null, // an organization's server: the database holds it to the projects under its organization
            ("platform-admin", BackOffice) when request.Scope.Platform => null,
            ("member", WebhookConnection c) when request.Input is CreateNote && request.Scope.Key == c.Tenant => null, // a webhook, its one write
            ("member", NoteLink link) when request.Input is GetNote shared && shared.Id == link.Note && request.Scope.Key == link.Tenant => null, // a share link, its one note
            ("platform-admin", Operator or Staff) when request.Scope.Platform => null, // the platform's staff, however they signed in
            ("platform-admin", StaffConnection) when request.Scope.Platform => null, // a client staff connected: the dispatcher holds it to the words they selected
            // Levee's own administration, to the staff and the clients they connect: a read's word apart from a write's, and nothing but staff passes its gate.
            ("levee.directory.read" or "levee.credentials.read" or "levee.jobs.read" or "levee.deliveries.read" or "levee.audit.read" or "levee.events.read", Staff or StaffConnection) => null,
            ("levee.directory.write" or "levee.credentials.write" or "levee.jobs.write" or "levee.deliveries.write" or "levee.events.write", Staff or StaffConnection) => null,
            ("webhook", ConnectionUnderParent { Source: "texts" }) => null, // the database holds an organization's line to its own projects
            ("acme-events", ConnectionInScope { Source: "acme-events" or "acme-statements" or "acme-chat" or "acme-mail" or "acme-statuses" } c) when request.Scope.Key == c.Scope => null, // a tenant's connection, in its own scope
            ("acme-payments", ConnectionInScope { Source: "acme-payments" } c) when request.Scope.Partition == c.Scope => null, // a tenant's connection, in any of its modes
            ("system", SystemPrincipal) => null, // the platform's own work, sent only by code where the app composes
            ("sign-in", SystemPrincipal { Subject: IdentitySender.Subject }) => null, // the codes sign-in sends, and a guest's work it keeps
            ("sign-in", ParentClientAdmitter) => null, // whether an organization's client gets a token, asked at that organization alone
            ("member", Guest) => null, // a guest: the dispatcher holds it to its own partition
            ("member", ConnectedApp) => null, // a member's consented app: the dispatcher holds it to its tenant and its words, and the member's role
            ("member" or "owner", ConnectedOrganizationApp) => null, // one connected to a whole organization: the database holds it to the member's membership there
            ("sign-in", ParentNamer) => null, // what an organization is called, asked at that organization alone
            // The estimate backfill's runs, as the platform that started it: its pages, then each campaign's read and publish in that
            // campaign's tenant, and nothing else a member may do.
            ("system", JobPrincipal { System: true }) when request.Input is QueueStaleEstimates => null,
            ("member", JobPrincipal { System: true }) when request.Input is ReadCampaign or PublishEstimate => null,
            ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
            _ when request.ModuleGranted => null, // what a module grants: its own words, its sender's deliveries; an arm above refuses what it grants
            var (access, _) => Error.Forbidden("access.denied", $"Nothing grants '{access}' here."),
        });

    // What a caller's tools/list and GET /ops show: what some scope grants them, by the same words. It only hides; each call
    // is still AuthorizeAsync's.
    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        ValueTask.FromResult((operation.Access, principal) switch
        {
            ("member", Member or TenantClient or OrganizationClient or ConnectedApp) or ("member" or "owner", ConnectedOrganizationApp) or ("member" or "owner" or "person" or "account", Person) or ("platform-admin", Operator or Staff or StaffConnection or BackOffice) or ("webhook", ConnectionUnderParent) or ("acme-events" or "acme-payments", ConnectionInScope) or ("system", SystemPrincipal) or ("member", Guest) or ("anyone", _) => true,
            // Levee's own administration, listed to whom the policy grants it: the dispatcher still shows it to staff alone.
            (var word, Staff or StaffConnection) when word.StartsWith("levee.", StringComparison.Ordinal) => true,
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
| A member (`IMemberPrincipal`) | Which partitions it may work in, and with which role: its memberships, never its token | The database pins each partition's transaction to the member's row in `levee_membership` as its unit of work opens, or refuses it; the role grants the operation's access as `LeveeOptions.Membership` declares ([below](#a-subject-in-many-scopes)) |
| A caller held to a parent | Which parent's partitions it may hand work to, and the parent its parent-level reads are at (`IParentScopedPrincipal.ParentKey`) | Made where the Host authenticates (a webhook's signature), never from the input; the database compares it with the partition's parent as each unit of work opens ([below](#work-handed-from-a-parent-to-one-of-its-partitions)) |
| The scope | Which rows the operation reaches, and who the jobs it enqueues run as | Set by the unit of work as transaction settings (`levee.scope`, `levee.platform`, the parent its partition is under, `levee.parent`, and its caller's `levee.subject`, `levee.system`, `levee.caller_scope`); row-level security holds every table, and every job inserted, to it |
| The runtime role | Nothing beyond its grants | No superuser, owns nothing, doesn't bypass row-level security; granted Levee's tables a policy holds and, with jobs, enqueuing alone: it sees only what its own transaction enqueued ([Postgres & RLS](postgres.md#the-runtime-role)). Beside them, staff's admin functions (0.18.0): every tenant's jobs, deliveries and drains read, and a job retried or cancelled, a delivery or a rejected event replayed, each refused to a transaction that isn't the platform's marked `levee.admin`, a mark only Levee's admin operations set (LEVEE004 refuses it to the app's SQL). A stolen runtime login could set it, as it could `levee.platform`: what it reaches includes them |
| The jobs role | Working Oxbow's queue: claiming, running and finishing jobs, a process's steps | A login of its own, no superuser, owning nothing, granted Oxbow's tables alone; start refuses one that reaches an app's table, or the runtime role in its place. A job's operation runs through the pipeline as the runtime role ([Jobs](jobs.md#the-jobs-role)) |
| The audit | Who ran which write operation, when, with what input, and the aggregates its saves wrote | Appended only through `levee_audit_write`, at the database's time; never changed or removed by the runtime role |
| The owner | Everything | Runs migrations and grants from a Tool; never the app's connection |
| The app's Data Protection key ring | Opening every sealed credential, and every sealed job's input | The app's to keep: persisted, shared by every node under one application name, its keys protected at rest (a KMS key, Key Vault); a sealed credential is bound to its database, schema, table, column and row, so the ring opens it there alone ([A tenant's vendor connection](connections.md#the-key-ring)) |

A job runs as a `JobPrincipal` for whoever enqueued it, and the access policy decides again when it runs; an
`IJobPrincipals` turns that back into the app's own principal, as it is now ([Jobs](jobs.md)).

## What Levee defends against

Every decision Levee makes about who a request is reads what one of Levee's own schemes answered, taken at its handler
before the Host's authentication service, claims transformation or decorators see it
([the decision](decisions/levee-reads-what-its-own-schemes-answered.md)). Whatever the Host's own pipeline does:

- **A caller:** an entry point maps the credential its endpoint's authentication actually used, as Levee validated it;
  the app's mapping reads that credential's claims alone, and what it makes is held to that credential's subject and
  limits. A transformation renaming the caller changes nothing: the caller is the one Levee validated. A result the Host
  copies or builds, a user it sets in Levee's place, another scheme's answer put in place of what the endpoint's
  authentication evaluated, or a policy merging Levee's credential with another success maps no one; another request's
  credential is never this one's.
- **A delegate's words:** a third-party client's token is held to the words it was validated with; a transformation
  adding a word grants nothing, at the resource's gate or in dispatch.
- **Redemption:** a code or a refresh token is redeemed for the words its stored consent keeps at most.
- **The provider's own actions:** authorizing a client, approving a device, a consent, Connected apps, account changes,
  the staff pages, an external sign-in's callback and a sign-out act for the account and the sign-in the browser
  presented, its cookie's ticket copied as its handler read it, whatever a validation event of the Host's makes of it,
  its forms bound to that sign-in. The staff pages also check that sign-in themselves (not ended, its security stamp
  still the account's, the account able to sign in), so a validation event that checks nothing opens them to no ended
  or stale sign-in.
- **Staff:** claims alone never make staff, nor a staff delegate.
- **A first-party sign-in:** only a client the owner's Tool registered first-party sends a code, checks it or redeems its
  verification, authenticated at every step against its registration as it is now (a web by its secret, a native app by
  the Host's attestation of that very request and instance); a verification is redeemed once, by its client, under the
  challenge it was verified in, within ten minutes, and only that redemption signs anyone in. What it can't defend: a
  person typing a code into a page that isn't the app's. A code a person reads and types is never phishing-resistant;
  passkeys at the provider are ([the decision](decisions/a-first-party-web-signs-a-person-in-server-to-server.md)).
- **What Levee can't see:** an authentication service or policy evaluator registered after Levee's refuses the Host's
  start, and where Levee.Identity is composed, an antiforgery data provider.

What Levee assumes rather than defends (the app's own schemes; the Host's own authentication code, an authentication
service it registers before Levee's and the authentications and policy evaluations its code makes with the user or result
it then sets, which can choose among the genuine credentials Levee's schemes validated for a request but never make one,
so forged claims never reach a mapping; the cookie's configuration; the passkey ceremony's state; and the web process's
sessions, whose tokens the Host validates again) is stated in
[the trusted-pipeline decision](decisions/the-hosts-authentication-pipeline-is-trusted.md), with one limit, failing
closed: on an endpoint that allows anonymous callers, an `IAuthorizationPolicyProvider` that answers the endpoint's policy
differently when it's asked again in the same request can make a valid Levee credential map no one, answered 401.

## Footholds

What someone who has each can and can't do:

| With | Can | Can't |
|---|---|---|
| A caller's credentials | Run what the access policy grants that principal, in the scopes it grants | Reach a tenant the policy doesn't grant by naming it in an input; see a `[Secret]` again after the write that issued it |
| An API key, or a registered client's token | Run what the policy grants its record, among the access words it was issued, in its own scope key whole; until it's revoked or expires, at once for a key and a client a scope registered, within the token's lifetime for the Tool's client | Reach another scope key or another mode of its own, an operation whose access it wasn't given, or every scope, whatever the policy grants; issue a key or register a client with more than it holds ([Sign-in](sign-in.md#registered-clients)) |
| A forged input (another tenant's key, a subject) | Nothing the policy didn't grant: the scope it names is what the policy judges | Choose its own principal: the Host made it from credentials |
| A parent's credentials (an organization's webhook secret) | Run what the policy grants its principal in any partition under that parent, and read the parent's own rows and its routes | Reach a partition under another parent, or one moved away since its transaction opened; read a partition's rows at the parent's level; enqueue, start a process, open a stream or run across every scope |
| A tenant's say over its own single sign-on provider (its authority, its client secret) | Have its people sent to any https issuer it names, and the secret it entered sent to that issuer's token endpoint as their code is redeemed | Have the platform fetch its discovery, keys or tokens from a private address, the cloud's metadata or the platform's own machine; have a secret sent to an issuer it wasn't entered for, or read back ([External logins the app supplies](sign-in.md#external-logins-the-app-supplies)) |
| Code of the app's that's wrong, not hostile | What the build doesn't refuse | Commit, open a connection, set the scope, make a principal, write the audit or a job's end or skip the pipeline by any shape the build knows; reach a table of its own that has no policy; read, change or remove a queued job but its own transaction's, cancel one but from a write's handler or of another scope, learn whether another caller's job is queued, enqueue one that runs as anyone but its caller, where its caller may run, or notify Oxbow's channels |
| Code running as the app's role that means harm (reflection, a raw connection, SQL the build can't see), or a dependency the app trusts | Set the scope settings and read or write every tenant's rows the grants reach, unaudited; add a misleading audit record through `levee_audit_write`; set `levee.job_end` and record or refuse any job's end; with jobs, set the caller settings too and enqueue a job that runs as anyone, anywhere, and cancel any queued job of Levee's through `levee_oxbow_cancel_job`; send Oxbow's control messages, which Postgres grants no channel against; in a process that works the queue, reach the jobs role's data source it holds | Change, remove or backdate an audit record; reach a table the grants don't name; read a queued job but its own transaction's, or change or remove one but by cancelling it; cancel a job, or pause or resume a queue, by a control message alone, once every Host that works the queue runs 0.20.1 (Oxbow 1.2.1 acts on what the row says); change the schema or the grants |
| The runtime role's password | The same as the line above, from outside the app | The same |
| The jobs role's password (held by each process that works the queue, never one that only enqueues) | Read and change every tenant's queued jobs: their inputs (a sealed one's excepted), steps and outcomes; cancel any job and pause or resume any queue; enqueue a job that runs as anyone | Read or write the app's tables; write the audit |
| A separate context's role | What the owner granted it: its library's schema, when provisioned so | Connect as the app's role: start refuses the same user name. Levee checks nothing else of its grants |
| The identity role's password | Read and change sign-in's store: users, their passwords' hashes, tokens, clients | Read or write the app's tables; write the audit: `LeveeIdentitySetup.Grants` holds it to the `identity` schema |
| A login of the database's other than Levee's, granted SELECT (a reporting or CDC reader) | Read what it's granted that no policy of Levee's holds, and a shared table's rows, every scope's: shared data isn't partitioned | Read an isolated table's row, whatever scope settings it sets: every policy reads the scope through `levee_scope()` and `levee_platform()`, whose default execute PUBLIC loses (the grants give it to the runtime role, and an operator to a role that owns a writer of Levee's apart from their owner), so its read is refused ([the decision](decisions/a-login-not-levees-reads-no-isolated-row.md)) |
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
  (LEVEE004), as SQL setting `levee.scope` does for every table a policy holds, in every project but a test project's,
  whose SQL may set them to prove a policy holds as the app's role.
- **The jobs role's credential is in the process that works the queue.** Hostile code in that process can reach it. The
  stronger boundary is the worker as a process of its own: a Host that works the queues, given `Postgres:Logins:jobs`,
  and the Host that serves requests enqueuing only, `AddLeveeOxbow(jobs: null)`, with no jobs login at all
  ([which process works which queue](jobs.md#which-process-works-which-queue)).
- **A process's keys say whether its job is live.** Levee's sweep of a process's idempotency keys removes them once its
  job completes or is deleted, so a key's surviving tells the tenant whose process it is that the job is still queued or
  running: its own process, by its own keys.

Postgres grants no privilege on a channel, so the app's role can notify Oxbow's; SQL of the app's that does fails the
build (LEVEE022), and since Oxbow 1.2.1 (Levee 0.20.1) a cancel, pause or resume notification is a hint: a node acts
only on what the job's or queue's row says, which the app's role writes only through Levee's cancel functions: a node on
Oxbow 1.2.0 (a 0.20.0 Host) still acts on the notification alone ([the decision](decisions/oxbow-control-messages-held-to-the-queue.md)). Separating tenants against
hostile code is the database's roles (a role per tenant, a database per service), not Levee's.

The audit is the dispatcher's record of each write operation, not a log of the database: a write inside an operation
(raw SQL and set-based writes included) is covered by its operation's record, which names the aggregates the unit of
work's saves wrote but not the rows other SQL changed; a write outside the pipeline (hostile code, the role's password,
the owner) has no record at all. Oxbow's own tables aren't audited; the operations a job runs are.

## A link that carries its own token

A share link, a receipt opened from an email: whoever holds the link is its caller, for what it opens and nothing else.
The token is a credential, so it's read where the app authenticates, never in an operation: a `Projection` route whose
caller delegate, which the Host supplies, verifies it and makes a principal scoped to the record it opens, and the
access policy grants that principal that one record. The route sends the operation any caller would:

<!-- snippet: share-link-route -->
```csharp
// A note's share link: its caller is the link the delegate verified from the token in its path, so the access policy
// decides what it opens, and no input carries the token.
public static RouteGroupBuilder MapSharedNote(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal?>> caller)
{
    var shared = endpoints.MapLeveeApi("/shared", caller, document: "shared");
    shared.MapGet("/{tenant}/{note:guid}/{token}", (string tenant, Guid note) => new GetNote(note, tenant));
    return shared;
}
```
<!-- end-snippet -->

The caller it runs as, where the app composes, and the delegate that makes it, in the Host:

<!-- snippet: share-link-principal -->
```csharp
// Who a share link is: the link to one note, in its note's tenant, recorded as the link; no member, so its token opens what
// the policy grants a link and nothing else.
internal sealed record NoteLink(string Tenant, Guid Note) : Principal($"link/{Note}"), IScopedPrincipal
{
    string IScopedPrincipal.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

<!-- snippet: share-link-caller -->
```csharp
// Where the app keeps the links it issued: whether a token opens a note, until the link is revoked or expires.
internal interface IShareLinks
{
    ValueTask<bool> OpensAsync(string tenant, Guid note, string token, CancellationToken ct);
}

internal static class ShareLinks
{
    // Null, for a token that opens nothing, answers 401.
    public static async ValueTask<Principal?> CallerAsync(HttpContext http) =>
        http.GetRouteValue("tenant") is string tenant
        && Guid.TryParse(http.GetRouteValue("note") as string, out var note)
        && http.GetRouteValue("token") is string token
        && await http.RequestServices.GetRequiredService<IShareLinks>().OpensAsync(tenant, note, token, http.RequestAborted)
            ? new NoteLink(tenant, note)
            : null;
}
```
<!-- end-snippet -->

The Host maps the route with its delegate, `app.MapSharedNote(ShareLinks.CallerAsync)`, once `IShareLinks` has the
app's adapter over the links it issued. The docs' Examples issue no links, so their Host maps no share route; the code
above is compiled, not served.

The policy's arm grants the link its own note, in its own tenant ([You write](#you-write)):

<!-- snippet: share-link-grant -->
```csharp
("member", NoteLink link) when request.Input is GetNote shared && shared.Id == link.Note && request.Scope.Key == link.Tenant => null, // a share link, its one note
```
<!-- end-snippet -->

A token that doesn't verify makes no one, and the route answers 401 before anything is sent. What the link reads is
held by row-level security to its tenant, and by the policy to its one note, which the policy's tests hold.

**Held:** a principal is made only where the app composes, and a Projection's route acts as the caller its delegate
makes ([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)); a route of the Host's
own that sends an operation carrying the token (`[Secret]`) as a principal it made there fails the build
([LEVEE045](rules.md#levee045-a-links-token-is-turned-into-a-principal-where-the-app-authenticates-never-checked-by-a-handler));
the policy reads the scope's key ([LEVEE113](rules.md#levee113-an-access-policy-decides-by-scope)). A token in an
input left unmarked is ordinary text to the build. **You decide:** the
token (signed, or a row the delegate reads and the app revokes), how long it holds, and what the policy grants a link.

## Redaction

`[Secret]` is shown once: a password, a token, an issued key. `[Personal]` is data about a person (a name, an email, a
complaint), answered to its caller as it is but never kept where it can't be forgotten. Both mark a value wherever Levee
keeps it (an input, a result, a declared event) as it's serialized; the audit keeps the principal's subject and the scope's key as they are, so each is an opaque id (a token's
`sub`, a tenant's id), never an email or a name. Each is marked on the member, where the contract declares it:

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

| Where | `[Secret]` | `[Personal]` |
|---|---|---|
| The audit (append-only) | `[secret]` in its place | `[personal]` in its place |
| `IOperationOutcome`'s input and `Result` | `[secret]` | `[personal]` |
| A product event, observed or committed ([Events](events.md#redaction-and-erasure)) | `[secret]` | `[personal]` |
| An audited child row's column | Kept as its marker; its value is never selected | The same |
| An entity's column | As it is, with the audit's marker; a vendor credential an entity keeps is a `Sealed<TCredential>`, its column ciphertext under the app's key ring, opened only as an adapter sends it, or as Levee redeems a confidential sign-in scheme's code ([A tenant's vendor connection](connections.md), [Its client secret](sign-in.md#its-client-secret)) | As it is |
| Every schema the catalog shows | Write-only on an input | As it is |
| A job's stored input | Refused, unless jobs seal it (`AddLeveeJobs(sealSecrets: true)` with Oxbow's `AddArgsEncryption` and its `UniqueKeySecret`, which [the Host refuses to start without](jobs.md#an-operation-as-a-job)) | As it is, or sealed with the rest of the input where jobs seal |
| A key's input hash (`levee_idempotency`) | The wire as received, hashed with the secret as its marker, so no digest of it is kept to try values against: a repeat under the key that differs only in it is the same request | As it is |
| A process step's write's key | Hashed with the run's keyed hash (Oxbow's `UniqueKeySecret`), so two writes that differ only in it stay two; an unsealed process refuses to send one from a step | As it is |
| A kept read's key (`[Cached]`) | Refused: a read whose input holds one isn't cached (LEVEE121) | Hashed as it is |
| A provider action's kept answer and its key (`Keeps = true`) | Refused in its request but as its credential, whose value is never part of the key (LEVEE292) | Sealed by the app's key ring under its key, in the shared store, for the time its reply said; its key an HMAC under the installation's secret, so nothing of it is readable ([Vendor calls](providers.md#a-vendors-answer-kept)) |
| A keyed write's kept answer (`levee_idempotency`), so a retry with the key gets it back | Never kept: a keyed repeat is 409 `idempotency.replayed` | Kept as answered, in its scope and for its subject alone, for the key's lifetime (`IdempotencyKeyLifetime`, 24 hours), until the key is claimed afresh or it's swept, by Levee's jobs every few minutes (or, with no queue worked, the owner's `LeveeSchema.SweepExpiredKeys()`) ([held](decisions/a-keyed-answer-kept-as-answered.md)) |
| A result | Answered by the write that makes it, never replayed (a keyed repeat is 409 `idempotency.replayed`); a read answering one fails the build (LEVEE116) | Answered to its caller as it is; its copy in the audit, a product event and `OperationOutcome.Result` is `[personal]` ([built](decisions/personal-on-a-result.md)) |

A denial's log names the operation and the reason, never the caller.

- **Property-only.** On a positional record it's `[property: Secret]`; a bare `[Secret]` there would land on the
  constructor's parameter and protect nothing, so it doesn't compile.
- **Through the contract's shape.** A mark on an abstract or interface member holds for the property that implements it.
  A mark only the value's own type carries is seen when the member is written through an interface or is virtual: mark
  the member where the contract declares it.
- **Not a key.** The audit names every row it writes by its key, in the clear, so a marked key, a root's or a child's, is
  refused at start: key it by an id of its own and mark the value's column.

**Held:** a read answering a `[Secret]` fails the build and the start
([LEVEE116](rules.md#levee116-a-read-answers-no-secret)), and a read found by one isn't cached
([LEVEE121](rules.md#levee121-only-a-scopes-read-is-cached)); a bare `[Secret]` on a positional record doesn't compile;
a marked key is refused at start; a job, a process or a step carrying one is refused as it's enqueued or run unless jobs
seal it ([run-time checks](reference/run-time-checks.md#jobs)), and jobs that seal with nothing to seal them don't start
([startup checks](reference/startup-checks.md#jobs)). **You decide:** which members are secret, and whether jobs seal
(`AddLeveeJobs(sealSecrets: true)`, its `UniqueKeySecret` a `[Secret]` setting).

### An input only the handler reads

A sensitive identifier the handler sends on and nothing else may keep (a tax id for an identity check) is `[property: Secret]`
on the input member, whatever its type:

<!-- snippet: secret-input -->
```csharp
// The handler reads the tax id and sends it on to the verifier; nothing else keeps it.
[Operation("identity.verify", "member", Summary = "Verifies a person's identity with the provider.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record VerifyIdentity(Guid Person, string Tenant, [property: Secret] TaxId TaxId) : IOperation<IdentityVerified>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record IdentityVerified(Guid Person, string LastFour);
```
<!-- end-snippet -->

The handler reads it as it was sent, through `LeveeClient`, HTTP, MCP or a job. Every schema shows it write-only; the
audit, outcomes and product events keep `[secret]`; a job carrying it is sealed; no hash that's kept is an unkeyed digest of it;
and no read answers it (LEVEE116). Its value object is written by its own converter as any other is: the mark is the
member's, so the converter needn't refuse to write it, and one that does can't be sent by `LeveeClient`, enqueued or
retried. What it prints is the value object's own (`ToString`), for a log line of the app's.

### Data about a person

A name, an email, a phone number, a complaint: `[Personal]` on the member (`[property: Personal]` on a positional record),
on an input, a result, a declared event or an entity's column. Its caller is answered it as it is, every time; the audit,
`IOperationOutcome` and product events keep `[personal]` in its place ([above](#redaction)), so forgetting a person never
means rewriting what's append-only. A write needn't answer it back: one answering what it made by its id keeps it out of
the answer its key keeps for a retry ([held](decisions/a-keyed-answer-kept-as-answered.md)), and the caller reads the rest.

<!-- snippet: personal-member -->
```csharp
[Operation("keys.issue", "member", Summary = "Issues an API key for a tenant's integration.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts)]
public sealed record IssueKey(Guid Id, string Tenant, [property: Personal] string ContactEmail) : IOperation<IssuedKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

**Held:** once it's marked, by Levee: the audit, outcomes and product events never hold the value, and a marked key is
refused at start ([startup checks](reference/startup-checks.md#marked-key)); a read's personal value marked `[Secret]`
instead fails the build ([LEVEE116](rules.md#levee116-a-read-answers-no-secret)). Nothing finds a member left unmarked.
**You decide:** which members are personal, and whether a write answers one, kept as answered under its key for the
key's lifetime.

## What a caller is shown

A listing (MCP's `tools/list`, `GET /ops`) shows each caller what the policy's `ListsAsync` lists to them. A listing has no
input and no scope to judge, so it's asked by the principal and the operation alone, and answers true when some scope
would grant the operation to them, by the same access words `AuthorizeAsync` grants. Then the app's admissions leave
out what they'd refuse the caller whatever the input ([below](#through-the-apps-admissions)). A credential's access words
narrow a listing as they narrow a call, whatever the policy answers. `Levee.Mcp`'s in-process `tools/list` is the same
listing, of the caller its `Principal` maps for that request: one that presented nothing and maps no one is listed every
tool where neither the policy nor an admission answers listing and no operation is listed to staff alone, and a credential
or a signed-in user that maps no one is listed none.

<!-- snippet: access-policy-lists -->
```csharp
// What a caller's tools/list and GET /ops show: what some scope grants them, by the same words. It only hides; each call
// is still AuthorizeAsync's.
public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
    ValueTask.FromResult((operation.Access, principal) switch
    {
        ("member", Member or TenantClient or OrganizationClient or ConnectedApp) or ("member" or "owner", ConnectedOrganizationApp) or ("member" or "owner" or "person" or "account", Person) or ("platform-admin", Operator or Staff or StaffConnection or BackOffice) or ("webhook", ConnectionUnderParent) or ("acme-events" or "acme-payments", ConnectionInScope) or ("system", SystemPrincipal) or ("member", Guest) or ("anyone", _) => true,
        // Levee's own administration, listed to whom the policy grants it: the dispatcher still shows it to staff alone.
        (var word, Staff or StaffConnection) when word.StartsWith("levee.", StringComparison.Ordinal) => true,
        _ => false,
    });
```
<!-- end-snippet -->

A listing at a place hides, too, what the caller's roles there don't grant. The place is the caller's own where its
credential binds it to one (a delegate's partition, the one its member consented to), or the one a member's request names on
the app's own path: `GET /ops?scope=<scope key>` for a partition, `?parent=<parent>` for a parent's level, one of them, once.
Naming none, a person is listed what the policy lists, as before; MCP's `tools/list` names none, so it lists at the caller's
own place.

- **What the roles there decide.** An operation is hidden at a place where a membership decides it and none of the
  member's roles there grants its word: a partition's operation whose input names the partition, or that runs in the
  caller's own scope where that's the place; a parent's level's whose input names the parent. A joining write, an
  operation of every scope's or the platform's, and one of the other level stay listed by the policy, as before.
- **A member's alone.** Only a member names a place, since the database holds that it's theirs: one that isn't a member
  there is answered `scope.member`, never the catalog, save one its credential holds to that parent, listed there by that
  hold. Any other caller naming one is refused `scope.violation`, as is a
  caller its credential binds to a place naming another (a delegate, a key, a caller held to a parent).
- **One unit of work there.** The pin and the admissions that answer listing read in the same read-only unit of work at the
  place, so a flag off in that partition hides its operations there too ([Plans](plans.md)).
- **Its roles as they are.** A role edited, or a word taken off what a tenant may hand out, shows at the next listing. A
  member its credential binds to a partition (a delegate) is listed by their roles there now, and one no longer a member there
  is answered `scope.member` rather than its consented tools.

It hides; it never grants. Every call is still `AuthorizeAsync`'s and its admissions': an operation listed and refused
in the scope the call names answers their refusal, and one hidden and called anyway is judged exactly as it would be
listed (run, if they allow it), never answered as an unknown operation. The catalog is published beside the Host and the tool names follow a fixed rule, so answering a hidden
one as unknown would protect nothing, and would make the listing a second policy to keep in step with the first.

- **Each caller's own.** An in-process `tools/list` asks the `Principal` delegate on each request, with no tool's
  parameters, keeps nothing per session, and answers `cacheScope: private`, so a shared gateway
  doesn't answer it to another caller. `GET /ops` always answers `Cache-Control: private`, keeping any stricter
  directive the host set (`no-store`). The server's tools stay the same for every session, so one caller's listing
  never sends another a `list_changed`.
- **As of the listing.** A grant revoked mid-session shows until the client lists again, and a call is refused; a grant
  added shows at the next listing.
- **No caller, no tools.** A `Principal` that answers null is shown none of the catalog's tools (every call would answer
  `unauthenticated`), save a request that presented nothing where neither the policy nor an admission answers `ListsAsync`
  and no operation is listed to staff alone, listed every tool as before; `GET /ops` answers 401, as before.
- **A failure fails the listing.** A lookup, a policy or an admission that throws answers an error (`caller.unconfirmed`,
  `internal`), never every operation.
- **Beside the client, by the platform.** An MCP server with no dispatcher (`Send`) asks the platform's `GET /ops` as its
  caller (`List`) and shows what that lists, of what `Include` leaves (a caller it refuses, its 401, is refused the
  listing), less a module of Levee's own's operations, the
  staff's, which are the Host's own server's.
- **The platform's staff's, to staff.** A module's operation ([A module's operations](modules.md#a-modules-operations)) is
  shown only to staff, and to whom the app opened it, whatever the policy and admissions answer of listing: a catalog
  holding one lists by caller, and a policy answering nothing of listing still hides it from everyone else.

**Held:** every call, listed or hidden, is still `AuthorizeAsync`'s and its admissions'; a listing is the caller's own
(`cacheScope: private`, `Cache-Control: private`, its refusals too), and a lookup, policy or admission that throws fails it
rather than listing everything; at a place, only a member is listed there, by its roles there. No rule holds `ListsAsync` to `AuthorizeAsync` ([What holds it](#what-holds-it)).
**You decide:** what each caller is shown, by the same access words, and the policy's tests that hold the two together
(`AccessRequests.For(...).Operation`).

### Through the app's admissions

A check that needs the database (a membership row of the app's own, a lease, an operator the platform still keeps) is an
`IAdmission`: asked after the policy, in the operation's own transaction once its unit of work opens, before its handler,
each in the order it's registered, its refusals declared with `[Refuses]`. It's internal, in Application where it reads
through a port, and registered as a scoped `IAdmission` by the composition root, which orders the app's admissions; one
that reads through no port of the Application's is Composition's own.

<!-- snippet: operator-admission-registration -->
```csharp
/// <summary>The operators' admission, Application's own, registered where the app composes, as an app's admissions are.</summary>
public static IServiceCollection AddOperatorAdmission(this IServiceCollection services) => services.AddScoped<IAdmission, OperatorAdmission>();
```
<!-- end-snippet -->

A caller an admission refuses every call (a suspended tenant's key, an operator the platform no longer keeps) isn't shown
them either: the admission answers `ListsAsync` too, handed every operation the policy listed and answering the ones it
leaves shown. It can't be asked `AdmitAsync`, which judges a call's input, and a listing has none to judge.

<!-- snippet: operator-admission -->
```csharp
// An operator's credential says what they are; the operators table, which the Tool seeds first and operations add to
// after, says whether they still are. Checked in the operation's transaction, before its handler runs, and once per
// listing: an operator it would refuse every call is shown none of them.
[Refuses("access.not_an_operator")]
internal sealed class OperatorAdmission(IOperatorAccounts operators) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        await RefusedAsync(context.Principal, ct)
            ? Error.Forbidden("access.not_an_operator", "This operator isn't one of the platform's.")
            : null;

    public async ValueTask<IEnumerable<OperationDescriptor>> ListsAsync(IReadOnlyList<OperationDescriptor> operations, ListingContext context,
        CancellationToken ct) =>
        await RefusedAsync(context.Principal, ct) ? [] : operations;

    private async Task<bool> RefusedAsync(Principal principal, CancellationToken ct) =>
        principal.Kind == SubjectKind.Operator && !await operators.HoldsAsync(principal.Subject, ct);
}
```
<!-- end-snippet -->

- **Once per listing.** Every admission that answers is asked once, with the whole list, all of them in one read-only
  unit of work of their own: a long catalog is one transaction and one question each, never one per operation.
- **At the caller's own scope.** A listing has no input to name a scope, so its admissions read at the place a member's
  request names ([above](#what-a-caller-is-shown)), else the caller's own: an `IScopedPrincipal`'s key, an
  `IParentScopedPrincipal`'s parent, otherwise none (only what every scope shares, as the operators table is). Never every
  scope's. A caller the store refuses its own scope (a member no longer one there) is
  answered that refusal, never the catalog.
- **A read.** A write there fails at the database (`effects.undeclared`), and what an admission sends is held to a
  read's (LEVEE117). A listing is no operation, so what reads only within one (`IBilledSends`) fails it.
- **Only what holds whatever the input.** An admission that decides by what's asked (a lease, a note's state) leaves
  `ListsAsync` unimplemented, and its operations stay listed: their calls are refused as before.
- **It only hides.** What it answers beyond what it was handed is ignored, and an operation it hides but would admit
  still runs when called.

**Held:** it decides and doesn't act: nothing it holds sends, enqueues or resolves services, and a vendor it reaches
through a port's adapter answers it a read alone (`Acts.Reads`)
([LEVEE117](rules.md#levee117-a-check-decides-it-doesnt-act)), and what it sends as it runs is held to a read's; it
refuses with no literal or constant code it doesn't declare
([LEVEE111](rules.md#levee111-access-policies-and-admissions-refuse-only-with-the-codes-they-declare));
a call it refuses never reaches its handler. **You decide:** what it checks, the order the
composition root registers the app's admissions in, and whether it answers `ListsAsync`.

## A module's grants

A module of the app's own (a tenant's single sign-on, billing) declares its operations in access words of its own, and
says who may run them: an `IAccessGrants` in the module's Application, beside the handlers of those operations,
composed with them by the project's generated registration, as they are, so it's registered by nothing else
([A module](modules.md)). The
dispatcher asks it for those words alone, before the app's policy, and hands its answer to the policy as
`request.ModuleGranted`, so the app's one policy still decides every call, and composing a module never rewrites it.

<!-- snippet: module-grants -->
```csharp
internal sealed class SingleSignOnGrants : IAccessGrants
{
    public IReadOnlyCollection<string> Words => ["sso"];

    // The module's own system, in no one's scope: what the Host sends as SystemPrincipal("examples.sso").
    public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is SystemPrincipal { Subject: "examples.sso" } && request.Scope is { Unscoped: true, Key: null });
}
```
<!-- end-snippet -->

The app accepts what its modules grant with one arm, `_ when request.ModuleGranted => null`, below any arm that refuses
whatever a module grants (a tenant suspended, the platform closed for maintenance), as the policy [above](#you-write)
does and the scaffold's has.

- **Its own words alone.** As the dispatcher is first resolved, a grant is refused where an operation declaring one of
  its words has no handler in the grant's own assembly (the app's, another module's, Levee's), where two grants answer
  one word, and where no operation declares it ([startup checks](reference/startup-checks.md#security)). So a module
  never answers for the app's words, and its operations need a word their own handlers alone handle.
- **The app still decides.** Where the module didn't grant, `ModuleGranted` is false and the policy decides the call as
  any other: its own arm may grant the module's word (to its operators), and a refusal is the policy's, by its own code.
- **Everything else still holds.** Where the caller may act at all is judged first (an anonymous caller across every
  scope, a guest outside its partition), a credential's access words after, a member's role (the word granted by a role
  of `LeveeOptions.Membership`), then the app's admissions in the operation's transaction. A job's enqueue is asked as
  its enqueuer, its run afresh as whoever the app restores; a stream as it opens and at each recheck.
- **It decides by scope, and acts on nothing.** A grant reads the scope's key in `GrantsAsync` or what it calls, as a
  policy does (LEVEE113), and holds nothing that sends, enqueues or resolves services (LEVEE117).
- **A listing is the app's.** What a caller is shown is the policy's `ListsAsync` and the admissions', as for any word.

A grant to the module's system in whatever tenant the input names fails the build (LEVEE113):

<!-- snippet: levee113-grant-wrong -->
```csharp
internal sealed class SingleSignOnGrants : IAccessGrants
{
    public IReadOnlyCollection<string> Words => ["sso"];

    // The module's system, in whatever tenant the input names
    public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is SystemPrincipal { Subject: "examples.sso" });
}
```
<!-- end-snippet -->

**Held:** a grant reads the scope's key ([LEVEE113](rules.md#levee113-an-access-policy-decides-by-scope)), acts on
nothing ([LEVEE117](rules.md#levee117-a-check-decides-it-doesnt-act)) and is one its registration can name
([LEVEE197](rules.md#levee197-a-grant-or-start-check-its-registration-can-name)); a grant answering a word its module's
handlers don't alone handle, a word two grants answer, or a word no operation declares is refused as the dispatcher is
first resolved ([startup checks](reference/startup-checks.md#security)). **You decide:** the module's words and whom its
grant grants them, and where the app's policy accepts `request.ModuleGranted`, below what it refuses everyone.

## Work handed from a parent to one of its partitions

An organization's webhook is authenticated for the organization (its texting line, whose key its delivery verifies), and
its work belongs in one of the organization's projects, which routing of the app's own chooses. The principal is held to
the parent, never named by the input: the inbox makes it from the line's own row, a `ConnectionUnderParent` whose parent
is the organization the row names ([From a connection](inbound.md#from-a-connection)):

<!-- snippet: inbound-registration -->
```csharp
// An organization's texts, read from its line: Levee binds each under the organization the line's row names, verifies it
// with the line's sealed keys and the profile it is, and processes it as the line. A line moved to another organization is
// another namespace, so what was accepted as the first's isn't processed as the second's.
public static IServiceCollection AddTextsInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<TextsInbound, VendorText>("texts", o => o.ConnectFrom<TextLine, TextsWebhookKey>(
        [l => l.WebhookKeyA, l => l.WebhookKeyB], k => k.Secret, where: l => l.Enabled, account: l => l.Profile));
```
<!-- end-snippet -->

The route sends a read at the organization's level first: its own rows (`EnableScopeParentIsolation`) and the claims its
projects made, and no project's rows.

<!-- snippet: parent-level-read -->
```csharp
// What an organization's webhook sends first: at its organization's level, reading the organization's own rows (its
// keywords) and its route claims, and no project's.
[Operation("texts.route", "webhook", Summary = "Which of the organization's projects an inbound text goes to.", Level = ScopeLevel.Parent,
    Internal = true)]
public sealed record RouteText(string Line, string Phone, string Keyword) : IOperation<TextRoute>;
```
<!-- end-snippet -->

<!-- snippet: parent-level-read-handler -->
```csharp
internal sealed class RouteTextHandler(IPartitionClaims claims, IKeywordRoutes keywords) : IOperationHandler<RouteText, TextRoute>
{
    // The conversation's project, where it began; a new one by the organization's keyword.
    public async Task<Result<TextRoute>> HandleAsync(RouteText operation, OperationContext context, CancellationToken ct) =>
        new TextRoute(await claims.FindAsync($"conversation:{operation.Line}:{operation.Phone}", ct)
            ?? await keywords.ProjectForAsync(operation.Line, operation.Keyword, ct));
}
```
<!-- end-snippet -->

- **Held to the parent as the unit of work opens.** A partition's transaction sent by an `IParentScopedPrincipal` pins its
  parent by comparing the partition's current parent with the principal's `ParentKey`, before anything is read: another
  parent's partition, one with no parent, or one moved since the call was authorized is refused `scope.parent`. A write
  holds the partition's row of the parent mapping for share from that pin to its commit, so a move waits for it, claims
  or not, and never lands between its pin and its claims. A read takes no lock, so it runs at repeatable read: every
  statement sees the snapshot its pin checked, none of what a move and a write under the new parent commit after. The
  policy may grant such a caller by its kind alone ([LEVEE113](rules.md#levee113-an-access-policy-decides-by-scope)),
  and Levee never runs it across every scope.
- **What it never asks for:** a job or a process (they'd run later, as whoever enqueued them, where nothing holds them to
  the parent), and a stream (it opens no transaction). Each is refused as it's asked.
- **The parent's level reads.** `Level = ScopeLevel.Parent` is an operation's one scope declaration
  ([LEVEE106](rules.md#levee106-every-operation-declares-its-scope)), a read for a caller held to a parent
  ([LEVEE124](rules.md#levee124-a-parents-level-reads-or-writes-the-parent-its-input-names)); a member of the parent its input
  names writes there too ([below](#an-organizations-own-rows)). Its transaction is
  read-only, at repeatable read, with no partition and its parent pinned: it sees the parent's own tables and every
  scope's shared ones, no partition's, and no billed send. It sends no billed vendor call, raises no signal and enqueues nothing.

**Held:** the database compares the partition's parent with the principal's `ParentKey` as each unit of work opens
(`scope.parent`), a move waiting for a write's commit; such a caller reads at a parent's level and writes nothing there
([LEVEE124](rules.md#levee124-a-parents-level-reads-or-writes-the-parent-its-input-names)), and the operation declares it as
its one scope ([LEVEE106](rules.md#levee106-every-operation-declares-its-scope)); the principal is made only where the
app composes ([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)); a job, a
process and a stream are refused as they're asked. **You decide:** the principal and where its `ParentKey` comes from
(a connection's row, a client's registration), the routing that picks a partition, and what the policy grants it.

### Written once across the parent, kept where it began

Then the write, in the project the read chose. Its claims are made in its own transaction, so they commit or roll back
with what they guard: a delivery's (`ClaimKind.Dedup`), so a redelivery is a duplicate whichever project it's routed to,
and a conversation's (`ClaimKind.Route`), so it stays in the project it began in.

<!-- snippet: parent-handed-write -->
```csharp
// Then the project's write: in the project the route chose, which the database holds to the webhook's organization. Its
// connection is its caller's, so no input names one.
[Operation("texts.receive", "webhook", Summary = "Writes an inbound text into its project, once per delivery across the organization.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["routing.elsewhere"])]
public sealed record ReceiveText(string Project, string EventId, string Line, string Phone, [property: Personal] string Body)
    : IOperation<TextReceived>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}
```
<!-- end-snippet -->

<!-- snippet: parent-handed-write-handler -->
```csharp
internal sealed class ReceiveTextHandler(IPartitionClaims claims, IInbox inbox) : IOperationHandler<ReceiveText, TextReceived>
{
    public async Task<Result<TextReceived>> HandleAsync(ReceiveText operation, OperationContext context, CancellationToken ct)
    {
        // The line is the caller's, never an input's: the database holds the write to the organization, but a foreign key
        // finds any organization's line.
        var line = context.PrincipalAs<ConnectionUnderParent>().Connection;
        // Once per delivery across the organization: a redelivery is answered, and written nowhere.
        if (!(await claims.ClaimAsync(ClaimKind.Dedup, $"event:{line}:{operation.EventId}", ct)).Acquired)
        {
            return new TextReceived(Duplicate: true);
        }
        // The conversation stays where it began: begun in another project since the route was read, this write fails, its
        // claims rolled back with it, and the route sends it there.
        var route = await claims.ClaimAsync(ClaimKind.Route, $"conversation:{operation.Line}:{operation.Phone}", ct);
        if (route.Partition != context.Scope.Partition)
        {
            return Error.Conflict("routing.elsewhere", "The conversation began in another project.")
                with { Fields = new Dictionary<string, IReadOnlyList<string>> { ["project"] = [route.Partition] } };
        }
        await inbox.AddAsync(context.NewId(), operation.Project, $"{line}", operation.EventId, operation.Line, operation.Phone, operation.Body, ct);
        return new TextReceived(Duplicate: false);
    }
}
```
<!-- end-snippet -->

The source's hook, as the line, through the inbox: the route decided once and read back on every attempt, each write a
step answered what it committed:

<!-- snippet: inbound-source -->
```csharp
// The vendor's texts: verified over the raw body with the connection's secrets, named by the event id the signed body carries,
// then routed and written as the organization's connection.
public sealed partial class TextsInbound : IInboundSource<VendorText>
{
    // From the body the signature covers, never the bound record, so a payload that won't bind is still named.
    public string? EventId(InboundEnvelope envelope) => Member(envelope, "eventId");

    // The vendor signs "{timestamp}.{body}", hex HMAC-SHA256; any of the line's keys verifies it while one rotates out. One key
    // signs every profile of the vendor's account, so the profile the signed body names must be the line's own.
    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now)
    {
        var sent = envelope.Header("Webhook-Timestamp");
        if (!InboundSignatures.Fresh(sent, now, TimeSpan.FromMinutes(5)))
        {
            return false;
        }
        var verified = false;
        foreach (var key in material.Keys)
        {
            var expected = Convert.ToHexStringLower(InboundSignatures.HmacSha256(key, Encoding.ASCII.GetBytes($"{sent}."), envelope.Body));
            verified |= InboundSignatures.Equal(expected, envelope.Header("Webhook-Signature"));
        }
        return verified && Member(envelope, "profile") is { } profile && profile == material.Account;
    }

    // The route is decided once, and read back on every attempt after: a text with no project yet is tried again later.
    // Each write is a step, answered what it committed if the delivery runs again.
    public async Task<Result<Unit>> DeliverAsync(VendorText text, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var route = await send.DecideAsync("route", new RouteText(text.Line, text.Phone, text.Keyword), r => r.Project is not null, ct);
        if (!route.IsSuccess)
        {
            return route.Error;
        }
        var received = await send.WriteAsync("receive", Receive(route.Value.Project!), ct);
        // Begun in another project since the route was decided: the write's claims rolled back, and it goes where the conversation is.
        if (received.Error is { Code: "routing.elsewhere", Fields: { } held } && held["project"] is [var elsewhere])
        {
            received = await send.WriteAsync("receive-elsewhere", Receive(elsewhere), ct);
        }
        return received.IsSuccess ? Unit.Value : received.Error;

        ReceiveText Receive(string project) => new(project, delivery.EventId, text.Line, text.Phone, text.Body);
    }

    private static string? Member(InboundEnvelope envelope, string name)
    {
        try
        {
            using var body = JsonDocument.Parse(envelope.Body);
            return body.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
```
<!-- end-snippet -->

- **Two claims, two lifetimes.** An event's claim is the parent's: kept when the partition that made it moves, so a
  redelivery after a move is still a duplicate. A route's is the partition's: dropped as the partition moves to another
  parent, whose routes it no longer gives. A claim is made only by such a caller's write, in a partition under its parent;
  a route is found only from a parent-level read. The runtime role reaches the claims through Levee's functions alone.
- **Rerouted once.** A route read before another write claimed the conversation sends the write to the wrong project: the
  write fails `routing.elsewhere`, rolling back its claims, and the route sends it to the project that holds the
  conversation. A retry after a lost answer is a duplicate there, or wherever it's routed.

**Held:** a claim is made in the write's own transaction, so it commits or rolls back with what it guards, and only by a
caller held to the parent, in a partition under it; a route is found only from a parent-level read; the runtime role
reaches the claims through Levee's functions alone. **You decide:** the claims' keys (a delivery's id, a conversation's
line and number), what a duplicate answers, and where a write a route sent elsewhere goes.

### Switching routing to claims

Texts written before claims have none, so routing turns to them in three steps:

1. **Dual-write.** Deploy the write that claims both, while routing still reads what it read before.
2. **Backfill.** A Tool claims, across scopes as the owner, what was written before: each delivery and each conversation.
   A claim made live since is kept, so a conversation begun during the backfill stays where it began.
3. **Switch.** Routing reads the claims. A delivery whose answer was lost before the switch is a duplicate after it.

<!-- snippet: tool-claims-backfill -->
```csharp
// Before routing reads the claims: every text written before they were, its delivery's claim and its conversation's
// route, once live writes already claim both. A claim made live since is kept, so a conversation begun during the
// backfill stays where it began.
if (args is ["backfill-claims"])
{
    await using var backfill = await connection.BeginTransactionAsync(ct);
    await LeveeOwner.AcrossScopesAsync(backfill, ct);
    await using var texts = new NpgsqlCommand("select project, connection, event_id, line, phone from inbound_texts order by id", connection, backfill);
    List<(string Project, string Connection, string EventId, string Line, string Phone)> written = [];
    await using (var read = await texts.ExecuteReaderAsync(ct))
    {
        while (await read.ReadAsync(ct))
        {
            written.Add((read.GetString(0), read.GetString(1), read.GetString(2), read.GetString(3), read.GetString(4)));
        }
    }
    foreach (var text in written)
    {
        await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Dedup, $"event:{text.Connection}:{text.EventId}", text.Project, ct);
        await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Route, $"conversation:{text.Line}:{text.Phone}", text.Project, ct);
    }
    await backfill.CommitAsync(ct);
}
```
<!-- end-snippet -->

Writes at a parent's level (an organization's own: inviting a member) are membership, a partition's write
([below](#a-subject-in-many-scopes)).

A vendor account no organization holds (the platform's own short code, every project's) hands its work the same way with
no parent between: its delivery runs as the system, routes at the platform's level, and is handed to one partition, where
Levee holds it from there ([Handed to one partition](inbound.md#handed-to-one-partition)).

## A subject in many scopes

A person belongs to several tenants, holding a set of roles in each, and who belongs where is the scope's, never the
token's. Membership (subject, partition, roles) is Levee's table, read by the dispatcher and by row-level security both, so a
tenant's operation admits only its members, by what any of their roles grants, with no admission of the app's, and a
membership commits with the write that grants it. The roles are declared once, where the app composes, each with the access
words it grants, the first the top one, which no change leaves a tenant without: `o.Membership(m => m.Role("owner", "owner",
"member").Role("member", "member"))` in the options `AddLeveeOperations` takes ([where the app composes](operations.md#you-write)).
A role is a `MembershipRole`: one declared there is a `DeclaredRole`, by its name, and written as its name where a set is
asked for (`GrantAsync(subject, ["owner", "billing"], ct)`), so its kind is in its type and never in how it's spelled; one a
tenant defines for its own people is a `TenantRole`, by its id ([Roles a tenant defines](#roles-a-tenant-defines)).

The caller is an `IMemberPrincipal`, made from the token's subject alone
([Sign-in](sign-in.md)). The scope is the input's, as for any caller (`IScopedOperation`): the dispatcher and the database
decide whether the caller belongs there. Setting a member's roles is a write of the tenant's, and someone new is
[invited by address](#an-invitation-by-address):

<!-- snippet: membership-contract -->
```csharp
// Setting a member's roles, the whole set: a write in the tenant, by a member one of whose roles grants "owner". Someone new is
// invited by address.
[Operation("members.grant", "owner", Summary = "Sets a member's roles in the tenant.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record GrantMember(string Tenant, string Subject, IReadOnlyList<MemberRole> Roles) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The tenants the caller belongs to, before it's in any (a switcher): no scope of its own.
[Operation("members.mine", "member", Summary = "The tenants the caller belongs to, and its roles in each.", Unscoped = true)]
public sealed record MyTenants : IOperation<IReadOnlyList<MyTenant>>;
```
<!-- end-snippet -->

<!-- snippet: membership-handler -->
```csharp
internal sealed class GrantMemberHandler(IMemberships memberships) : IOperationHandler<GrantMember, Unit>
{
    // In the grant's own transaction: the membership commits with it, or not at all.
    public async Task<Result<Unit>> HandleAsync(GrantMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, Roles.Of(operation.Roles), ct);
        return Unit.Value;
    }
}

internal sealed class MyTenantsHandler(IMemberships memberships) : IOperationHandler<MyTenants, IReadOnlyList<MyTenant>>
{
    // Only the caller's own: Levee reads their subject's memberships, never another's.
    public async Task<Result<IReadOnlyList<MyTenant>>> HandleAsync(MyTenants operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<MyTenant>>.Success([.. (await memberships.MineAsync(ct)).Select(m => new MyTenant(m.Partition, Roles.Named(m.Roles)))]);
}
```
<!-- end-snippet -->

The app's contracts name its roles as it likes (an enum of its own here); the handler hands Levee the declared ones by name:

<!-- snippet: membership-roles -->
```csharp
/// <summary>The app's roles as its contracts name them, and as LeveeOptions.Membership declares them.</summary>
internal static class Roles
{
    public static IReadOnlyCollection<MembershipRole> Of(IEnumerable<MemberRole> roles) =>
        [.. roles.Select(r => r == MemberRole.Owner ? "owner" : "member")];

    public static IReadOnlyList<string> Named(IEnumerable<MembershipRole> roles) => [.. roles.Select(r => r.ToString())];
}
```
<!-- end-snippet -->

- **Held as the unit of work opens.** A member's transaction is pinned to their membership of its partition before
  anything reads: none there is `scope.member`, and roles none of which grants the operation's access are `scope.role`;
  the handler reads them as `context.Roles`. A write holds the membership's row for share until it commits, so a removal,
  or a change of their roles, waits for it; a read runs at repeatable read, so it sees one snapshot, none of what a removal
  and the writes after it commit since. The policy may grant a member by
  its kind alone ([LEVEE113](rules.md#levee113-an-access-policy-decides-by-scope)), since the database holds it. A member
  is never across every scope: an operation of the platform's is `scope.member`.
- **The database's own.** Row-level security reads the pin: a member's transaction the dispatcher didn't pin reads no
  partition's rows, a parent's or every scope's, whatever its settings say. The runtime role reaches the table through
  Levee's functions alone.
- **A partition's.** A member of `acme` is one in `acme:live` and `acme:test`. A partition's operation lists its members,
  each with their roles (`ListAsync`); its writes change them (`GrantAsync`, `RevokeAsync`), one change at a time per
  partition, never leaving it without a holder of the top role (`scope.last_owner`): a grant replaces the member's whole
  set (duplicates collapsed; none is refused, since revoking is how a member holds none), so one without the top role takes
  it from them. A caller that isn't a member (the platform's own, a scope's client) changes them where the policy lets it.
- **No more than its granter holds.** A grant names only roles whose every word the caller holds (a member's roles here
  together, a credential's own words), or it's refused `access.beyond_issuer`, naming the word and the role; a credential
  bound to one scope key grants no membership, which reaches every mode of the partition. The whole set is held to it, so a
  member can't re-save the roles of someone who holds more than they do.
- **Its own partitions, before it's in one.** `MineAsync`, from an unscoped read a member sends, lists its own
  memberships and never another's; a read that asks is never cached.
- **The first.** A person founds a tenant of their own, its first owner as their founding write opens
  ([below](#a-tenant-founded-by-a-person)); a tenant the platform seeds gets its first owner from the Tool,
  `LeveeOwner.GrantMembershipAsync`, which keeps a membership already there. A self-serve tenant is a founding write,
  never a platform operation sent beside it: that commits apart from the founder's own write, and takes no turn with it.
- **Jobs.** A member's job or process runs as the member the app's `IJobPrincipals` restores (`job.Member`), held to their
  membership as it is when it runs; restored as anything else, it's cancelled.
- **A guest.** A visitor before it verifies is no member: an `IGuestPrincipal`, held to a partition of its own by the
  dispatcher whatever the policy grants (`scope.guest`), its jobs too. Verifying makes it one: the app's operation grants
  the member the guest's partition ([Sign-in](sign-in.md#guests)).

**Held:** the database pins a member's transaction to their membership as its unit of work opens (`scope.member`, and
`scope.role` where none of their roles grants the access), and row-level security reads that pin; a grant hands out no word
its granter doesn't hold (`access.beyond_issuer`); a change never leaves a partition without its top role (`scope.last_owner`); `MineAsync` lists the caller's own; a call outside a handler, a
change from an operation declaring no write, or `MineAsync` from a cached read, throws ([run-time
checks](reference/run-time-checks.md#security)). **You decide:** the roles and the words each grants
(`LeveeOptions.Membership`), the operations that change members, and what the policy grants a member by kind.

### What a caller may do here

A page hides what its person can't do by asking what they may do here: `context.Access`, the access words the caller may use
in the operation's scope, as its unit of work found them opening. For a member, what their roles here grant together (the
declared ones' words and their tenant roles' still assignable, of those some operation declares), held to what their
credential was issued (a delegate's consent, the words a job's enqueuer's credential carried); for any other caller, its
credential's words; null where nothing limits the caller, and the policy alone decides. It's the same ceiling a grant, an
invitation or a key is held to (`access.beyond_issuer`), so a page's buttons and what its person may hand out agree. The app
answers it from a read of its own in the place:

<!-- snippet: my-access-contract -->
```csharp
// What the caller may do in the tenant, for a page hiding the buttons it can't use: the access words it may use there, null
// where nothing limits it. "member" is the word the app grants to ask; every call is still the policy's.
[Operation("access.mine", "member", Summary = "What the caller may do in the tenant.")]
public sealed record MyAccess(string Tenant) : IOperation<IReadOnlyList<string>?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

<!-- snippet: my-access-handler -->
```csharp
internal sealed class MyAccessHandler : IOperationHandler<MyAccess, IReadOnlyList<string>?>
{
    // As this call's unit of work found the caller's roles: what their next call here is held to.
    public Task<Result<IReadOnlyList<string>?>> HandleAsync(MyAccess operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Result<IReadOnlyList<string>?>.Success(context.Access?.Order(StringComparer.Ordinal).ToList()));
}
```
<!-- end-snippet -->

- **It only tells.** Every call is still the policy's and its admissions': `context.Access` is what the membership and the
  credential allow, never a grant.
- **Each caller's own.** A read that reads it isn't kept, nor any read it's part of (a shared read that sends it, a result
  that reads it as it's written), so no cached answer hands one caller's words to the next; a shared read's handler that
  reads it is refused at build ([LEVEE041](rules.md#levee041-a-shared-cached-read-reads-nothing-of-its-caller)). An admission
  reads it freely, deciding its own call.
- **As of the call.** A role edited, a word taken off what a tenant may hand out, holds from the next call; a page asks again
  as it renders.

**Held:** `context.Access` is what the call's membership pin and its credential allow, the ceiling a grant, an invitation or a
key is held to (`access.beyond_issuer`); no kept read holds it, and a shared read's handler reading it is refused at build
(LEVEE041); a listing at a place is a member's alone (`scope.violation`, `scope.member`) and only hides. **You decide:** the
read that answers it, and what each page hides by it; every call is still the policy's.

### A tenant founded by a person

A person signed in creates their own tenant (a workspace, an account) and becomes its owner, in the transaction the app's
own founding write commits in. The write declares it, `Joins = Join.Found`, on an `IScopedOperation` whose key the app picks
(a fresh id, or a slug the person chose):

<!-- snippet: tenant-founding-contract -->
```csharp
// A person's own new tenant: they become its owner as its unit of work opens, in the transaction its first team is formed in.
// The key is the app's to pick; one that has a member, or was ever written in, is taken (scope.taken).
[Operation("tenants.found", "person", Summary = "Founds a tenant, its caller its owner, and forms its first team.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
public sealed record FoundTenant(string Tenant, string Team) : IOperation<MyTenant>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

<!-- snippet: tenant-founding-handler -->
```csharp
internal sealed class FoundTenantHandler(ITeams teams) : IOperationHandler<FoundTenant, MyTenant>
{
    // Its caller is the tenant's owner already: what it writes is in the new tenant, by them, or nothing is.
    public Task<Result<MyTenant>> HandleAsync(FoundTenant operation, OperationContext context, CancellationToken ct)
    {
        teams.Add(Team.Form(new TeamId(context.NewId()), operation.Tenant, operation.Team));
        return Task.FromResult<Result<MyTenant>>(new MyTenant(operation.Tenant, Roles.Named(context.Roles)));
    }
}
```
<!-- end-snippet -->

- **Joined as it opens.** Before anything reads, after the partition's turn, the unit of work makes the caller the
  partition's top role and pins the transaction to it, so the handler runs as its owner, `context.Roles` the top role, and
  what it writes is in the new partition, by them, or the database refuses it (`scope.violation`). Rolled back, nothing of
  it stays, the membership included.
- **A key that collides is taken.** A partition with a member, or in which any write was ever audited (a guest's, the
  platform's), is `scope.taken`, the founder's own included: two founding at once take turns, and one is refused. The
  founder's retry under its idempotency key is answered as it was. Taken too is a partition anything was ever written in
  that still shows: an audited write (one from before writes were counted included), a row of it in any table the
  installation isolates (a platform's write, whose audit names no scope, a backfill's, raw SQL's), and a vendor send a
  failed founding made, its record kept apart from the rollback, so a founding write's vendor work is a job it enqueues.
  The rows are found through each isolated table's scope column, so one with no index on it makes a founding read the
  table whole: index the column (`create index on <your_table> (<your_column>)`), as its policy reads it anyway. A platform
  write with no audit scope whose rows are all gone left nothing to find.
- **A person's alone.** Only an `IMemberPrincipal` joins: a guest verifies first, and a credential or the platform is
  `scope.member`. The access policy decides who may found, as for any operation; the role check doesn't apply, since the
  role is the one it joins as. A member already, founding again under the same key, keeps their roles.

**Held:** a partition is joined in its own write
([LEVEE129](rules.md#levee129-a-partition-is-joined-in-its-own-write)), as its unit of work opens; a key already taken is
`scope.taken`, the founder's own included; only a person (`IMemberPrincipal`) joins. **You decide:** the key (a fresh id,
a slug), who may found by the policy, and what the founding write writes.

### An account of each person's own

An app people just sign in to, with no organizations, has tenants all the same: each person's account is one, with one
member. Its key is its person's subject, so nothing looks it up, and two first sign-ins at once open one account. Its
person is the app's signed-in record on Levee.Identity (`Person` here, the scaffold's `Member`), and its one role
`o.Membership(m => m.Role("owner", "owner", "member"))`; a Host still on Development's stand-in moves to Levee.Identity first
([From the scaffold](sign-in.md#from-the-scaffold)). It's opened by a founding write
([above](#a-tenant-founded-by-a-person)):

<!-- snippet: own-account-contract -->
```csharp
// A person's own account, in an app with no organizations: a tenant of one, its key their subject, opened as them after their
// first sign-in, before anything reads it. Each operation on the account's data is an IScopedOperation of the same key.
[Operation("accounts.open", "account", Summary = "Opens the caller's own account.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
public sealed record OpenAccount(string Account) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}
```
<!-- end-snippet -->

and the access policy grants a person that account alone:

<!-- snippet: own-account-policy -->
```csharp
// The access policy of an app whose people each have an account and nothing else: a person is granted the account whose key
// is their subject, and no other, whoever its members are. Its one role: o.Membership(m => m.Role("owner", "owner", "member")).
// Levee.Identity's subjects hold no ':', which would divide the key; a provider's that may is escaped here as in the key.
[Refuses("access.denied")]
internal sealed class OwnAccountPolicy : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            ("account", Person p) when request.Scope.Key == p.Subject => null, // opening it: no membership is asked of a founding write, so this is all that holds it
            ("member" or "owner", Person p) when request.Scope.Key == p.Subject => null, // all they do in it, closing it too, where a second member is refused
            ("sign-in", SystemPrincipal { Subject: IdentitySender.Subject }) => null, // the codes sign-in sends
            (var access, AnonymousPrincipal) => Error.Unauthenticated($"'{access}' needs a caller who's signed in: sign in first."),
            var (access, _) => Error.Forbidden("access.denied", $"Nothing grants '{access}' here."),
        });
}
```
<!-- end-snippet -->

- **Opened after the first sign-in.** A person with no account yet signs in: with no sign-in decision declared every
  account signs in as a person, and one the app declares admits them with no membership
  ([Sign-in](sign-in.md#staff-and-who-signs-into-which-web); `--sign-in`'s refuses everyone until it's written). The
  web sends `accounts.open` as them before it reads the account. Sent again it's `scope.taken`, which says the key is
  occupied (a member, or anything ever written there), not by whom: go on to the read, which answers `scope.member` where
  the account isn't theirs. A lost answer is sent again under its idempotency key.
- **A second person gets nothing.** Nothing in Levee adds a member by itself: one takes a write of the app's that calls
  `IMemberships.GrantAsync`, an invitation (the `Levee.Invitations` package), or the Tool's
  `LeveeOwner.GrantMembershipAsync`. An app with accounts alone writes none of them, and the policy refuses whoever one of
  them let in, since the key isn't their subject. Test it so: another person made a member, refused.
- **Rows are the account's, never filtered by hand.** Each operation on the account's data is an `IScopedOperation` of its
  key, and each table is held to it by `EnableScopeIsolation`. `Unscoped` operations over shared tables, with a `where` on
  the user's id, compile and isolate nothing: one filter left out shows everyone's rows. What's no account's (a code's
  delivery, the sign-in decision, what anyone may read) stays `Unscoped`.
- **The subject is one the provider keeps for good,** as Levee.Identity's is: an account doesn't follow a person whose subject
  changes. A key's first `:` divides its partition from its subscope, so where a provider's subjects may hold one,
  every subject is escaped (`Uri.EscapeDataString`) wherever the key is made, the policy's comparison included.
- **With [guests](sign-in.md#guests), the key isn't the subject.** A guest's partition becomes its person's account, by the
  operation `Guests(...)` names, under the guest's key. The app reads which accounts are a person's with
  `IMemberships.MineAsync`, from an unscoped read, founds one only where there's none, and picks where there are several (a
  person with an account who was a guest again). The policy grants `member` to the person by kind, whom the database
  holds to their memberships, and to a `Guest` only where `request.Scope.Partition` is its subject: an unscoped call, that
  read of accounts among them, is the person's.
- **Sharing, later,** is more members in the same account, and no row moves: an invitation adds them, and the policy grants
  `member` by kind. `accounts.open` keeps its comparison, or anyone could open the account of a person yet to sign in.
- **Deleted by its person, in one write with its tenant** ([An account ended by its person](#an-account-ended-by-its-person)):
  their account at the identity provider and the tenant that's theirs end together, the rows each table of the app's keeps
  declared by its migration ([Rows when a partition ends](postgres.md#rows-when-a-partition-ends)). Never by closing the
  tenant alone: its key is the person's subject, which stays theirs, and a tenant ended never comes back, so every
  `accounts.open` and read of theirs would answer `scope.ended` for good. Signing up again at the same address after a
  deletion is someone new, a new subject, whose own account opens.

**Held:** the database holds each call to the account it names, its rows to that account, and its caller to a membership
there (`scope.member`); a key already occupied is `scope.taken`. **You decide:** that an account has one person, which is
the policy's comparison and its test, and no rule's: a policy granting a person by kind builds, and admits a second member;
what a new account starts with; and what of it is kept once the person deletes it.

### A partition ended

A tenant closed (an account of one person's own, a workspace wound down) ends Levee's rows of it and the app's in one write:
the partition's own write, declaring it with `EndsPartition = true`, calls `IMemberships.EndAsync`:

<!-- snippet: own-account-close-contract -->
```csharp
// A person's own account closed, by its owner: its write ends the partition, holding it from every other write as it opens.
[Operation("accounts.close", "owner", Summary = "Closes the caller's own account.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseAccount(string Account) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}
```
<!-- end-snippet -->

<!-- snippet: own-account-close-handler -->
```csharp
internal sealed class CloseAccountHandler(IMemberships memberships) : IOperationHandler<CloseAccount, Unit>
{
    // Levee's rows of the account and the app's end together: what the migrations declare removed or kept is finished before the
    // commit, and a table left undeclared with rows fails the write. Under a parent it's refused (scope.partition_held).
    public Task<Result<Unit>> HandleAsync(CloseAccount operation, OperationContext context, CancellationToken ct) => memberships.EndAsync(ct);
}
```
<!-- end-snippet -->

- **Levee's, at once, in every scope of it.** Every member, the last owner included; every tenant role homed there; its
  route claims; every OAuth grant of its connections (its tokens and anything staged cleared, its consent moved on, as a
  row's removal retires it) and every attempt begun there; and each installed module's rows of it, through the module's
  own part of the ending: its API keys and registered clients revoked, its pending invitations revoked, its webhook
  endpoints retired, its plan, flags and settings removed. The write's audit is the record of who ended it.
- **Its deliveries, unsent.** A webhook delivery still to send ends unsent and a vendor's delivery still to process
  ends `refused`, each with `scope.ended` as its outcome: one claimed opens nothing after, one on the wire (its unit holding
  the partition) finishes first and nothing follows it, and a replay is refused `scope.ended`. A vendor's delivery arriving
  for the ended partition is answered as declined and kept nowhere, and its polls and held sockets stop.
- **What Levee keeps, each for its own lifetime:** the audit (who ended it, and every write before; a `[Personal]` value is
  `[personal]` there), usage, billed sends, once markers, idempotency answers until their key expires, and an inbound
  delivery's sealed payload until its source's `ReplayFor`.
- **The app's, as its migrations say.** Each table held to a scope is looked in, every subscope's and holder's rows:
  what the handler removed is gone, a table declared `RemoveAtEnding` is emptied by Levee after the handler's last save,
  and one declared `KeepAfterEnding` keeps its rows, with the reason and period it was declared with, until that period has
  passed since the ending, when Levee's sweep removes them
  ([Rows when a partition ends](postgres.md#rows-when-a-partition-ends)). A row left in any other fails the write, rolled
  back: the log names the tables and the fix, the caller is answered `internal`.
- **Its key never comes back.** The partition's tombstone (`levee_partition_ended`) holds every unit of work from then on:
  a read, a write, a founding, a Tool-provisioned client with no membership to lose, in any subscope, is answered
  `scope.ended`; so is a grant, a tenant role, an invitation, a key, a client or a subscription after `EndAsync` in the
  same write, and a credential the platform names there, or a plan it sets, from the commit. The Tool's
  `LeveeOwner.GrantMembershipAsync` refuses it too, and a platform's write that would map it under a parent.
- **Its background work ends with it.** A job or a process of it, queued or running, ends once with `scope.ended`
  recorded, its discard not sent, and isn't attempted again; a process running as it ends finishes its step and nothing of
  it follows ([A job in an ended partition](jobs.md#a-job-in-an-ended-partition)).
- **Refused, nothing changed.** `scope.partition_held` while the partition is under a parent (the platform's write removes
  or moves its row first), or a module refuses it (a credential receipt still open). The call is refused outright from a
  write that doesn't declare it, at a subscope's key, by a caller bound to a subscope or holding a holder, or sent from
  inside another operation, and a write declaring it sends no write of its own.
- **Held still while it commits.** The write declaring it holds the partition from every other write as its unit of work
  opens: a write begun before it commits first (its rows the ending's to remove), one begun after waits and is refused
  `scope.ended`. It polls for that hold rather than queue for it, so a write already holding the partition, and one it
  sends from inside its handler or a transaction beside it (an OAuth grant's tokens the vendor issued once), are never held
  up by an ending waiting; a partition written steadily can keep its ending waiting up to ten seconds, then it's answered
  `store.contention`, to send again. Reads take no hold: one begun before the commit reads as before it. A write sent again
  after the ending committed is answered `scope.ended`, unless the same write ended its person's account too: then their
  token is refused first (401), the same idempotency key or not, so a web that lost the answer treats that 401 as signed
  out ([An account ended by its person](#an-account-ended-by-its-person)).
- **Told to a caller who was never a member, on purpose.** The ending removes every membership, so nothing tells a past
  member from anyone else, and a founding at the key must be refused: any caller whose call reaches the partition (the
  app's policy admits it) is answered `scope.ended` there, where a live partition answers a stranger `scope.member`. So
  whoever can name a key learns that it was a tenant and was closed. Where a key says something of its own (an address, a
  company's name), key partitions by an id that says nothing instead, or refuse strangers in the policy first
  (`access.denied`), as an account of one's own does by comparing the key with the caller.
- **Refused, with its fix, where the schema is older:** Levee's, a module keeping partitions' rows, or the runtime role's
  grants; a Host whose catalog declares an ending doesn't start on a schema that can't end one. No partition is ended
  until every Host, worker and Tool runs the release that ends them, which for an app that deploys by rolling is two
  deploys: the upgrade, then the operation that ends one ([From 0.36 to 0.37](deploying.md#from-036-to-037)).

**Held:** only the partition's own write declaring it ends it, with every row of Levee's there, and the database refuses
every unit of work in it from the commit (`scope.ended`); a row of it left in a table no migration declared fails the
write. **You decide:** when a partition is ended and who may send the write, what of the app's each table keeps and for how
long, and what the handler removes itself.

### An account ended by its person

A person deletes their own account in a write of their own, and the tenant of one that's theirs with it: the handler ends the
partition (`IMemberships.EndAsync`) and the account (`ICallerAccount.EndAsync`, Levee.Identity's), in either order. Here the
caller is judged first (`ICallerAccount.JudgeAsync`), what a vendor keeps of them goes next, and what the app keeps is copied
while the account still answers:

<!-- snippet: own-account-delete-contract -->
```csharp
// A person deleting their account, and the tenant of one that's theirs with it, in one write: it holds the tenant as it opens,
// and it's External, since it removes their saved cards at the payment vendor before anything ends.
[Operation("accounts.delete", "owner", Summary = "Deletes the caller's account and the tenant that's theirs.", Effects = Effects.Write | Effects.External,
    Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record DeleteAccount(string Account) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}
```
<!-- end-snippet -->

<!-- snippet: own-account-delete-handler -->
```csharp
internal sealed class DeleteAccountHandler(ISavedCards cards, ICallerAddresses addresses, IAgreements agreements,
    IMemberships memberships, ICallerAccount account) : IOperationHandler<DeleteAccount, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DeleteAccount operation, OperationContext context, CancellationToken ct)
    {
        // Judged before the vendor: a call the ending would refuse (an assistant's, an MCP call, a Host from before) reaches nothing.
        await account.JudgeAsync(ct);
        // The vendor next: a rollback can't undo it, so it's one that's safe to repeat when the write is sent again.
        if (await cards.ForgetAsync(operation.Account, ct) is { IsSuccess: false } failed)
        {
            return failed.Error;
        }
        // What's kept of them is copied while the account still answers: the agreement's table is kept after the ending.
        var phone = (await addresses.MineAsync(ct)).FirstOrDefault(a => a.Kind == AddressKind.Phone)?.Address;
        (await agreements.FindAsync(operation.Account, ct))?.Close(phone, context.Now);
        if (await memberships.EndAsync(ct) is { IsSuccess: false } refused)
        {
            return refused.Error;
        }
        // Either order: their other memberships go too, and the last owner of another tenant rolls back all but the vendor's act.
        await account.EndAsync(ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

The web sends it as the person and signs them out once it's done (`LeveeSignIn.SignOut`):

<!-- snippet: own-account-delete-web -->
```csharp
// Deleted, then signed out: the web's session ends with the account, and the browser lands on the web's sign-in. Refused (the
// last owner of another tenant), neither their account nor their tenant has ended, and they stay signed in to read why.
app.MapPost("/account/delete", async (HttpContext http, LeveeClient platform, CancellationToken ct) =>
    await platform.SendAsync(new DeleteAccount(http.User.FindFirstValue("sub")!), ct) is { IsSuccess: false } refused
        ? LeveeResults.Failure(refused.Error!)
        : LeveeSignIn.SignOut($"{http.Request.PathBase}/start"));
```
<!-- end-snippet -->

- **The person's own, and no one else's.** The account is the caller's, never a subject the input names, and only the person
  themselves ends it: their own token, validated by Levee's sign-in for that very request, mapped to them, and sent by their own
  client over Levee's routes (the ops route, or the app's own API route). A third-party client acting for them, staff, a guest,
  an API key, a server's client, a job or a process run for them, a write sent from inside another, an assistant's call (its
  `Levee-Origin`) and an MCP call are all refused `account.person_only`, nothing changed: `ICallerAccount.JudgeAsync`, awaited
  first, refuses them before the handler reaches the vendor, and `EndAsync` judges the same again; the policy's comparison
  refuses anyone else first (`access.denied`). A write with no tenant of the person's (an `Unscoped` one) ends the account alone, which
  in an app of accounts of one's own leaves the tenant's rows with no one to reach them: end both.
- **Every membership of theirs goes with it.** Their memberships of other partitions and of organizations are removed in the same
  transaction, and every partition's cached reads move on. The top role is judged once the write is done, with what each
  organization gives its partitions counted and the partition this write ends left out: leaving another partition or
  organization with no holder of it fails the write `scope.last_owner`, and everything in the database rolls back, the tenant's
  ending included; an act at a vendor before it doesn't.
  The app tells them to hand that one to another owner, or close it, and delete again.
- **Judged first, then the vendor, safe to repeat.** `ICallerAccount.JudgeAsync` refuses, changing nothing and holding no lock,
  everything the ending would of the caller and the deployment: anyone but the person, a process without Levee.Identity's Host
  side, a schema, grants or sign-in store from before. Refused, it fails the write even where the handler catches it. Then what
  a vendor keeps of them (their saved cards at the payment vendor) is removed before anything ends, since no rollback reaches it:
  a delete by id (`Acts.Idempotently`), its "already gone" answer read as done, so the write sent again after a refusal finds it
  done. Judging first doesn't promise the ending: `scope.last_owner`, `store.contention`, the tenant's own refusals and the
  provider's proof that it reaches the app's database come after the vendor's act, which stands.
- **Copy what you keep before ending it.** `ICallerAddresses.MineAsync` answers in the same handler before
  `ICallerAccount.EndAsync` (the phone onto the agreement, whose table is kept,
  [Rows when a partition ends](postgres.md#rows-when-a-partition-ends)). From the commit, every unit of work in the ended
  tenant is refused `scope.ended`, so a kept row is read by the platform's operations alone. A write that ends its partition
  sends no write at all; one ending the account alone sends none after `ICallerAccount.EndAsync`, which throws on a refusal:
  the write answers it and commits nothing, so it isn't caught.
- **From the commit, no membership of theirs is made again.** Every grant, acceptance, founding or Tool's
  `LeveeOwner.GrantMembershipAsync` naming them is refused `account.ended` (the Tool's as SQLSTATE `LVU01`), one that waited on
  the ending included; one that committed first is ended with the rest. Each of them, and the ending, runs at read committed.
- **Held in one order, never waited on for ever.** What the ending holds (each partition it leaves, each organization, the
  subject) is taken in one order and polled: past ten seconds it's `store.contention`, to send again
  ([the order](decisions/an-account-ended-by-its-person.md)).
- **Refused everywhere from the commit, the rest erased after it.** Every token of the account, its refresh, the provider's
  cookie and every sign-in are refused from the commit; the finisher erases its user, tokens and codes once the write has
  committed, or the provider's sweep where that fails; a code a vendor checked and that was spent keeps its row, the address
  with it, until the sweep's hour, since that row is what refuses the vendor's reference again
  ([Revoking, and what's immediate](sign-in.md#revoking-and-whats-immediate)).
  The web's own session, signed out here, ends at once; another browser's lasts on pages the web renders alone until its
  `Recheck` (five minutes by default), every call it makes refused. Sent again after it committed, the write's token is refused
  (401): it's done. A sign-up at the same address is someone new.
- **Not here, on purpose.** [Staff deleting another person's account](decisions/staff-deleting-another-persons-account.md),
  [restoring a deleted one](decisions/restoring-a-deleted-account.md) and
  [a grace period before it ends](decisions/a-grace-period-before-an-account-ends.md): nothing undoes the write, so the page
  asks the person to confirm first.
- **Refused, nothing changed,** where Levee's schema, the runtime role's grants, sign-in's store, its module or the identity
  login's grants are from before, or in a process that doesn't activate Levee.Identity's Host side; no person deletes an
  account until every Host that accepts the app's tokens, writer and queue worker runs the release
  ([From 0.36 to 0.37](deploying.md#from-036-to-037)).

**Held:** only the person's own call, with their own token, ends their account; every membership of theirs ends in the same
transaction, no later one is made, and the last owner of another partition or organization can't leave it. **You decide:** when
a person may delete their account (what the page confirms first, since nothing restores it), what a vendor keeps of them and
removes first, what of them the app keeps (which table, why, for how long) and copies before ending it, and whether their
tenant ends in the same write.

### An invitation by address

An owner invites someone by their email address or phone number, never by a subject they can't know, and the person who
verified that address accepts it, becoming a member with its roles in the tenant's write. Invitations are a module of Levee's
own: the app composes them by referencing the `Levee.Invitations` package from the Adapter project that declares its
context, and its Tool installs them with `LeveeSchema.Modules(LeveeComposition.Modules)`
([A module of Levee's own](modules.md#a-module-of-levees-own)):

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

<!-- snippet: invitation-handlers -->
```csharp
internal sealed class InviteMemberHandler(IInvitations invitations) : IOperationHandler<InviteMember, TenantInvitation>
{
    // Answered alike whether or not anyone holds the address: Levee never looks.
    public async Task<Result<TenantInvitation>> HandleAsync(InviteMember operation, OperationContext context, CancellationToken ct)
    {
        var invited = await invitations.InviteAsync(operation.Address, Roles.Of(operation.Roles), context.Now.AddDays(7), ct);
        return invited.IsSuccess ? Invitations.View(invited.Value) : invited.Error;
    }
}

internal sealed class MyInvitationsHandler(IInvitations invitations) : IOperationHandler<MyInvitations, IReadOnlyList<MyInvitation>>
{
    public async Task<Result<IReadOnlyList<MyInvitation>>> HandleAsync(MyInvitations operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<MyInvitation>>.Success([.. (await invitations.MineAsync(ct)).Select(i => new MyInvitation(i.Id, i.Partition, Roles.Named(i.Roles), i.ExpiresAt))]);
}

internal sealed class AcceptInvitationHandler : IOperationHandler<AcceptInvitation, MyTenant>
{
    // A member by the time it runs: the invitation was accepted as its unit of work opened.
    public Task<Result<MyTenant>> HandleAsync(AcceptInvitation operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<MyTenant>>(new MyTenant(operation.Tenant, Roles.Named(context.Roles)));
}
```
<!-- end-snippet -->

- **Invited in the tenant's write.** `IInvitations.InviteAsync(address, roles, expiresAt)`, from the handler of a partition's
  write: the address as given and its canonical form (an email trimmed and upper-cased, a phone number its `+` and digits),
  `[property: Personal]` on the contract, and the set of roles accepting it grants. Inviting an address again while it's
  pending refreshes the same invitation, with the roles it's invited with now. An invitation can't grant more than its
  inviter holds: a role granting an access word none of a member's own roles here grants is `access.beyond_issuer`, and so is any invitation by a credential bound to a scope key (an API key, a registered client),
  since a membership reaches every mode of the partition and the credential only its own key. Levee never looks up who holds the address, so inviting one no one holds answers
  the same.
- **Accepted by its address's owner.** Accepting is the invitee's own write in the tenant, `Joins = Join.Invited`: as it
  opens, after the partition's turn, the pending invitation to one of the caller's verified addresses ([below](#verified-addresses):
  Levee.Identity's confirmed email and phone, and an email a provider the app trusts vouches for, never one given and not
  proved) becomes their membership: every invitation pending to any of their verified addresses is accepted together, and
  they hold the roles those name together (one no longer declared left out), claimed once so the ones granted are the ones
  accepted. None pending (never sent, expired, revoked, declined), or none naming a role still declared, is
  `scope.uninvited`; one naming a tenant's role that grants there no longer (its tenant left the organization that defined
  it) is `role.unknown`, and every one stays pending until it's invited again with roles that do, or revoked; a member already keeps their roles, the invitations accepted. Someone the tenant's parent alone made a
  member is no member of the tenant's own: accepting holds them the invited roles there too, and the parent's still reach it. A forwarded email lets no one else in: the address is what's proved. An accepting write that names
  the invitation its link carried (`IAcceptsInvitation`) and finds it pending to an address the caller doesn't hold is
  `invitation.another_address`, the address masked in its message, so the page can say they're signed in as another
  account; only who holds the id learns it ([Invite-only](sign-in.md#invite-only)).
- **The invitee's own.** Before they're in the tenant, a person lists the invitations to their verified addresses
  (`MineAsync`, from an unscoped read) and declines one (`DeclineAsync`, an unscoped write). The tenant lists its own
  (`ListAsync`), each pending, accepted, declined, revoked or expired, and revokes one (`RevokeAsync`).
- **Its email is the app's.** `o.Invitations(i => i.Deliver(invite => new <YourSendInvitation>(...)))` names the
  app's internal, unscoped operation, its address `[property: Personal]` and its send id made there, of the invitation and
  its expiry, so a refresh is sent again and a retry isn't: Levee enqueues it as a job with each invitation (so one a job
  can't run, `Idempotency.None` or a stream, refuses the start, from either option)
  and each refresh, so it's sent only if the invitation commits, through the app's port to its vendor. It's enqueued and
  runs as the platform, `InvitationSender.Subject` (`levee.invitations`), so it's sent whatever becomes of whoever invited
  (`invite.InvitedBy` names them). The module grants that sender its delivery operations alone, by their types, as it's
  enqueued and as its job runs, and refuses it anything else whatever the policy grants by kind; the policy accepts the grant
  with its `_ when request.ModuleGranted => null` arm, and refuses it in an arm above. A sender the policy refuses refuses
  the invitation. Its link is the app's invitations page, plain: no token, since the
  address is what's proved. Without it, invitations still work, and the invitee finds theirs once signed in.
- **Kept a while.** An invitation that has ended or expired is removed 30 days on, in batches, as invitations are made or
  the jobs' sweep runs; the delivery job's input keeps the address as long as Oxbow keeps the job.

<!-- snippet: invitation-delivery -->
```csharp
// An invitation's email: the app's own, enqueued by Levee as a job with the invitation, so it's sent only if the invitation
// commits, as the platform, so it's sent whatever becomes of whoever invited. Its link is the app's invitations page, plain: the
// address it was sent to is what's proved.
[Operation("invitations.send", "invitations", Summary = "Emails an invitation to a tenant.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendInvitationEmail(Guid Invitation, [property: Personal] string To, string Tenant, string Roles, DateTimeOffset Expires, string InvitedBy,
    string SendId)
    : IOperation<Unit>;
```
<!-- end-snippet -->

<!-- snippet: invitation-delivery-handler -->
```csharp
internal sealed class SendInvitationEmailHandler(IMailer mailer) : IOperationHandler<SendInvitationEmail, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendInvitationEmail operation, OperationContext context, CancellationToken ct) =>
        mailer.SendAsync(new Mail(operation.Tenant, $"You're invited to {operation.Tenant}",
                $"Join as {operation.Roles} before {operation.Expires:d}: {Link(operation.Invitation, operation.To)}", operation.To),
            operation.SendId, ct);

    // Who it's for, as the provider's hint, and the invitation, which the page's accept names: signed in as another account, it says so.
    private static string Link(Guid invitation, string to) =>
        $"https://app.example/sign-in?returnUrl={Uri.EscapeDataString($"/invitations/{invitation}")}&loginHint={Uri.EscapeDataString(to)}";
}
```
<!-- end-snippet -->

A new person's first sign-in through an invitation is its email's link: they sign in with a code sent to that address,
which makes their account with it confirmed, or a guest verifies with one, and the invitations page lists theirs and
accepts it ([Sign-in](sign-in.md#an-invitations-first-sign-in)).

**Held:** an invitation grants no more than its inviter holds (`access.beyond_issuer`), and is accepted only for one of
the caller's verified addresses (`scope.uninvited` otherwise), as the accepting write opens; its email is a job enqueued
with the invitation, so it's sent only if it commits, and an email operation whose address isn't `[Personal]` refuses the
start ([startup checks](reference/startup-checks.md#delivery-unmarked)); an accepting write composed without Levee.Invitations
fails the build ([LEVEE235](rules.md#levee235-what-a-module-of-levees-own-provides-is-composed-with-it)). **You decide:** the roles and expiry each
invitation carries, the email operation and its send id, and the policy's arm for its sender.

### Verified addresses

What an invitation is matched against is the provider's word, never an address given and not proved. Levee.Identity
registers its own (Levee.Identity's Host side): each person's confirmed email and phone, and an email a provider the app trusts
vouches for ([Sign-in](sign-in.md#an-invitations-first-sign-in)). An app whose people sign in with another provider reads
them from the caller its Host makes from that provider's token, never the request: the record carries the email only
where the token says the provider verified it (`email_verified`), and Levee reads it from the caller as it holds it, so a
send through the dispatcher (a test's, a job's) is matched as a request is.

<!-- snippet: verified-person -->
```csharp
// A person as the Host's delegate makes them from another provider's token: their email where the token says the provider
// verified it (email_verified), null where it doesn't.
internal sealed record ProvidedPerson(string Subject, [property: Personal] string? VerifiedEmail) : Principal(Subject), IMemberPrincipal;
```
<!-- end-snippet -->

<!-- snippet: verified-addresses -->
```csharp
// Read from the caller as Levee holds it, never the request, so a send through the dispatcher (a test's, a job's) is
// matched as a request is; a caller of another record has none.
builder.Services.AddLeveeVerifiedAddresses<ProvidedPerson>(person => [person.VerifiedEmail]);
```
<!-- end-snippet -->

A caller of any other record has no verified address. A job that accepts an invitation runs as the caller its
`IJobPrincipals` restores, so the address goes on that record too. A pipeline test gives each person theirs with
Levee.Testing's book, in place of the provider's ([Testing](testing.md#through-the-dispatcher-as-a-principal)).

A provider answers each address as a `VerifiedAddress` saying how it's held: `Confirmed` on the person's account (a code
to it, or the Tool's [persona](sign-in.md#a-persona-the-tool-makes)), which one account alone holds, or `Vouched` for by
a provider the app trusts, which two people may share. Levee.Identity answers both; another provider's, read from the
caller, is its word, vouched.

**Held:** the addresses are read from the caller as Levee holds it, never the request, and a caller of any other record
has none; an invitation is matched to them alone. **You decide:** the provider, and what its record carries: only what
the provider verified.

### A caller's own addresses

A profile's phone row, a vendor's check of a number the person already proved: an operation reads the addresses of the
person sending it, typed, never anyone it names ([the decision](decisions/verified-addresses-read-by-kind.md)).

<!-- snippet: caller-addresses-contract -->
```csharp
// The caller's own phone and email, for their profile: in no one's scope, and never [Cached] (LEVEE162).
[Operation("profile.contact", "person", Summary = "The caller's verified phone number and email, for their profile.", Unscoped = true)]
public sealed record ProfileContact : IOperation<ProfileContactView>;

public sealed record ProfileContactView([property: Personal] string? Phone, [property: Personal] string? Email, bool EmailConfirmed);
```
<!-- end-snippet -->

<!-- snippet: caller-addresses-handler -->
```csharp
internal sealed class ProfileContactHandler(ICallerAddresses addresses) : IOperationHandler<ProfileContact, ProfileContactView>
{
    public async Task<Result<ProfileContactView>> HandleAsync(ProfileContact operation, OperationContext context, CancellationToken ct)
    {
        var mine = await addresses.MineAsync(ct);
        var email = mine.FirstOrDefault(a => a.Kind == AddressKind.Email);
        return new ProfileContactView(mine.FirstOrDefault(a => a.Kind == AddressKind.Phone)?.Address, email?.Address,
            email?.Verification == AddressVerification.Confirmed);
    }
}
```
<!-- end-snippet -->

`ICallerAddresses.MineAsync` answers each address once, in the form sign-in keeps it (an email lower-cased, a phone number
its `+` and digits), its `Kind` an email where it has an `@`, and `Confirmed` over `Vouched` where it's both. It's a
person's (`IMemberPrincipal`) to send, and read in its handler. It's never kept: what verifies an address commits in no
partition, so a `[Cached]` read is refused it ([LEVEE162](rules.md#levee162-a-cached-read-reads-no-verified-address)),
and so, as it runs, is one sent from inside a cached read: by its handler or admissions, by the admissions of a stream it
opens, or by the handler of a stream it reads.

**Held:** a `[Cached]` read is refused it ([LEVEE162](rules.md#levee162-a-cached-read-reads-no-verified-address)), and
it's read only by the person sending the operation, from its handler, or it throws
([run-time checks](reference/run-time-checks.md#security)). **You decide:** what the operation answers, and whom the
policy grants it.

### Who holds an address

Suppressing an address, or support finding a person by the number they give, is the platform's own work: it asks who
holds an address confirmed, from an operation of the platform's that no generated client sends.

<!-- snippet: address-holder-contract -->
```csharp
// Who holds an address confirmed, for the platform's own suppression: internal, and the platform's caller's alone.
[Operation("suppressions.holder", "platform-admin", Summary = "Who holds an email or phone number, for the platform's suppression list.",
    Platform = true, Internal = true)]
public sealed record AddressHolder([property: Personal] string Address) : IOperation<AddressHolderView>;

public sealed record AddressHolderView(string? Subject);
```
<!-- end-snippet -->

<!-- snippet: address-holder-handler -->
```csharp
internal sealed class AddressHolderHandler(IAddressHolders holders) : IOperationHandler<AddressHolder, AddressHolderView>
{
    public async Task<Result<AddressHolderView>> HandleAsync(AddressHolder operation, OperationContext context, CancellationToken ct) =>
        new AddressHolderView(await holders.HolderAsync(operation.Address, ct));
}
```
<!-- end-snippet -->

`IAddressHolders.HolderAsync` answers the subject of the one account holding the address confirmed, compared as sign-in
finds the account a code signs into; null where none does, where it's only vouched for, where it's no address, or where an
account holds an email spelled otherwise that Identity normalizes alike (`ς` and `σ`), which no code to this one signs
into. The lookup holds its own caller whatever the access policy grants: an operation declared `Platform = true, Internal = true`,
sent by the system, staff (`[SignedIn(Caller.Staff)]`) or the platform's client (`[SignedIn(Caller.Platform)]`); any
other caller, or an operation declared otherwise, throws. It's Levee.Identity's (its Host side registers it): an app
on another provider asks that provider's directory instead.

**Held:** a `[Cached]` read is refused it ([LEVEE162](rules.md#levee162-a-cached-read-reads-no-verified-address)); it
answers only from an internal platform operation sent by the system, staff or the platform's client, or it throws
([run-time checks](reference/run-time-checks.md#security)). **You decide:** the operation, which of those callers the
policy grants it, and, on another provider, its directory instead.

### Who the caller is

No operation is needed to learn who's signed in. A web reads its cookie's user: `sub`, the subject, and
`User.LeveeCaller()`, `Caller.Guest` or `Caller.Person` ([Webs](web.md#in-production)). A client with no web (a CLI on the device grant) asks the app's own unscoped
read, answering from `context.Principal` (`context.Principal.Subject`, `context.Principal is IGuestPrincipal`), granted to
the kinds that may ask. Nobody needs their subject to be added to a tenant: an invitation is by address.


## Membership at a parent's level

Where projects are under an organization ([a parent](postgres.md)), the organization has members of its own, with the same
declared roles: a role there reaches every project under it, and is changed, listed and invited at the organization's
level, by its own members. An operation names its organization (`IParentScopedOperation`) and runs at its level
(`Level = ScopeLevel.Parent`, [LEVEE131](rules.md#levee131-an-operation-that-names-its-parent-runs-at-its-level));
`dotnet levee generate operation <name> <Type> --parent-by Organization ...` writes one:

<!-- snippet: organization-membership-contract -->
```csharp
// An organization's own membership, at its level: its members name it, and the database pins their membership there as each
// operation opens. A role granted here reaches every project under the organization; no project's roles reach the organization.
[Operation("organizations.members", "member", Summary = "The organization's members.", Level = ScopeLevel.Parent)]
public sealed record OrganizationMembers(string Organization) : IOperation<IReadOnlyList<OrganizationMember>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

[Operation("organizations.grant", "owner", Summary = "Sets a member's roles in the organization, and so in every project under it.",
    Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantOrganizationMember(string Organization, string Subject, IReadOnlyList<MemberRole> Roles) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

// The invitee's write at the organization's level, which makes them its member.
[Operation("organizations.accept", "person", Summary = "Accepts the invitation to an organization, joining it with its roles.", Level = ScopeLevel.Parent,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record AcceptOrganizationInvitation(string Organization) : IOperation<MyTenant>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

// The platform's write that makes an organization: its first owner commits with it.
[Operation("organizations.create", "system", Summary = "Creates an organization, its first owner with it.", Platform = true, Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CreateOrganization(string Organization, string Owner) : IOperation<Unit>;
```
<!-- end-snippet -->

<!-- snippet: organization-membership-handlers -->
```csharp
internal sealed class OrganizationMembersHandler(IMemberships memberships) : IOperationHandler<OrganizationMembers, IReadOnlyList<OrganizationMember>>
{
    // At the organization's level, its members: a project's are listed from the project.
    public async Task<Result<IReadOnlyList<OrganizationMember>>> HandleAsync(OrganizationMembers operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<OrganizationMember>>.Success([.. (await memberships.ListAsync(ct)).Select(m => new OrganizationMember(m.Subject, Roles.Named(m.Roles)))]);
}

internal sealed class GrantOrganizationMemberHandler(IMemberships memberships) : IOperationHandler<GrantOrganizationMember, Unit>
{
    // The same call as a tenant's: at the organization's level, it's the organization's membership.
    public async Task<Result<Unit>> HandleAsync(GrantOrganizationMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, Roles.Of(operation.Roles), ct);
        return Unit.Value;
    }
}

internal sealed class AcceptOrganizationInvitationHandler : IOperationHandler<AcceptOrganizationInvitation, MyTenant>
{
    public Task<Result<MyTenant>> HandleAsync(AcceptOrganizationInvitation operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<MyTenant>>(new MyTenant(operation.Organization, Roles.Named(context.Roles)));
}

internal sealed class CreateOrganizationHandler(IMemberships memberships) : IOperationHandler<CreateOrganization, Unit>
{
    // Refused where the organization has a member already (scope.taken).
    public async Task<Result<Unit>> HandleAsync(CreateOrganization operation, OperationContext context, CancellationToken ct)
    {
        await memberships.FoundParentAsync(operation.Organization, operation.Owner, ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

- **Held to the organization's own membership.** As the unit of work opens, the database pins the caller to their
  membership of the organization the input names, or refuses it (`scope.member`); a role of theirs there must grant the
  access (`scope.role`). A project's roles never reach the organization: owning one project is no authority over its siblings
  or over who belongs to the organization. A read sees the organization's own rows and no project's; a credential bound to
  a scope, a guest and the platform are refused, and a caller held to the organization (`IParentScopedPrincipal`) reads at
  its level by that hold and changes nothing there.
- **Granted by the policy there too.** The access policy is asked at the organization's level as in a tenant, with the
  scope's `Key` null and its `Parent` the organization: a grant written for a tenant alone (`request.Scope.Key is not
  null`) refuses every member's work there. The scaffold's grants an owner's work where either is set,
  `(request.Scope.Key ?? request.Scope.Parent) is not null`, never across every scope, and the database holds them to
  their roles there.
- **Its memberships, and its own rows.** `IMemberships` and `IInvitations`, at the organization's level, are the
  organization's: `GrantAsync`, `RevokeAsync`, `ListAsync`, `InviteAsync`, one change at a time per organization, none
  leaving it without a holder of the top role (`scope.last_owner`). A member's write there writes the organization's own rows
  too ([below](#an-organizations-own-rows)); it signals, sends, enqueues and starts nothing (refused as a bug, with the fix),
  and its audit is no one's scope, naming the organization in its own column, from the pin.
- **Reaching every project.** In a project, a member is held to what their own roles there and their organization's grant
  together; `context.Roles` is both sets together (the pin keeps them apart, so an invitation tells a project's own member
  from one the organization alone makes).
  A project's `ListAsync` lists its own members; a project whose owners are all the organization's needs none of its own.
  A write holds the project's mapping row and the organization's membership row for share, so a move or a revoke waits for
  its commit, and a read sees one snapshot of both. A project under an organization is the organization's: founding it is
  `scope.taken`.
- **Invited at its level.** An invitation made at the organization's level is to the organization; the invitee accepts it
  with their own write there, `Joins = Join.Invited` on an `IParentScopedOperation`, which joins and does nothing more (an
  accepting write that grants or invites fails, at a tenant's level too). `MineAsync` lists invitations to both, each with
  its `Level`. Its email is the app's, declared apart, `o.Invitations(i => i.DeliverToParents(invite => new
  <YourSendOrganizationInvitation>(...)))`, so a tenant's email is never sent for an organization. It's the one job a write
  at the organization's level may enqueue, and only as the invitations' own sender. With `Deliver` declared and not this,
  an organization's invitation is refused rather than made unsent, and a Host serving the staff's `levee.invitations.invite`
  doesn't start.
- **Its own, apart from a tenant's.** `MineAsync` lists the caller's organizations beside their tenants, each with its
  `Level` (`ScopeLevel.Parent`), so an organization and a tenant with the same key are told apart; a project reached
  through an organization is listed once, as the organization.
- **The first.** An organization's row is the platform's to write, so its first owner commits with that write:
  `IMemberships.FoundParentAsync(organization, subject)`, from the platform operation that creates it, `scope.taken` where
  it has a member already. A key is compared as the declared parent column spells it (`'01'` and `1` are one integer
  organization); a column whose values have more than one spelling (a `numeric`, a nondeterministic collation) is refused.
- **Upgrading.** Every Host and worker runs this release before an organization's first member is granted: an earlier one
  pins a project's own members alone, so it refuses (and a worker cancels) what an organization's role admits.

**Held:** an operation that names its parent runs at its level
([LEVEE131](rules.md#levee131-an-operation-that-names-its-parent-runs-at-its-level)), and writes there only as a member
([LEVEE124](rules.md#levee124-a-parents-level-reads-or-writes-the-parent-its-input-names)); the database pins its
caller to their membership of the organization (`scope.member`, `scope.role`), and no change leaves it without its top
role (`scope.last_owner`). **You decide:** the roles, who may grant and invite there, the policy's grant at a parent's
level, and the organization's invitation email (`DeliverToParents`).

### Roles a tenant defines

A tenant names roles of its own for its people: a name and the access words it grants, kept as data and held by its members
beside the roles the app declares. The app says which words a tenant may hand out, where it declares its roles:
`o.Membership(m => m.Role("owner", ...).Role("member", ...).Assignable("leads.read", "leads.assign"))`; never one of Levee's
own (`levee.*`), and each one an operation declares, or the Host doesn't start. Its code defines presets, if it wants any, by
calling the same write; Levee ships none.

<!-- snippet: tenant-roles-contract -->
```csharp
// A role the tenant defines for its own people: a name and the access words it grants, of those the app lets a tenant hand out.
// Defined at the organization over the tenant where it has one (from its level), else at the tenant.
// The words it hands out marked: a connected app calling it without one is asked to come back with it consented.
[Operation("roles.define", "owner", Summary = "Defines a role of the tenant's own.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record DefineRole(string Tenant, string Name, [property: HandsOutAccess] IReadOnlyList<string> Access) : IOperation<Guid>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("roles.list", "member", Summary = "The roles that may be granted in the tenant.")]
public sealed record ListRoles(string Tenant) : IOperation<IReadOnlyList<TenantRoleView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// A member's whole set of roles: the app's declared ones and the tenant's own, by id.
[Operation("roles.grant", "owner", Summary = "Sets a member's roles, the app's and the tenant's own.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record GrantRoles(string Tenant, string Subject, IReadOnlyList<MemberRole> Declared, IReadOnlyList<Guid> Defined) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

<!-- snippet: tenant-roles-handlers -->
```csharp
internal sealed class DefineRoleHandler(ITenantRoles roles) : IOperationHandler<DefineRole, Guid>
{
    // Refused for a word the app doesn't let a tenant hand out (access.unassignable) or the caller doesn't hold
    // (access.beyond_issuer), and from a tenant under an organization, whose roles are defined at its level (role.at_parent).
    public async Task<Result<Guid>> HandleAsync(DefineRole operation, OperationContext context, CancellationToken ct) =>
        (await roles.DefineAsync(operation.Name, operation.Access, ct)).Map(r => r.Id);
}

internal sealed class ListRolesHandler(ITenantRoles roles) : IOperationHandler<ListRoles, IReadOnlyList<TenantRoleView>>
{
    public async Task<Result<IReadOnlyList<TenantRoleView>>> HandleAsync(ListRoles operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<TenantRoleView>>.Success([.. (await roles.ListAsync(ct))
            .Select(r => new TenantRoleView(r.Role.Id, r.Name, [.. r.Access.Order(StringComparer.Ordinal)], r.Level == ScopeLevel.Parent))]);
}

internal sealed class GrantRolesHandler(IMemberships memberships) : IOperationHandler<GrantRoles, Unit>
{
    // One set, the declared and the tenant's together; a role granting a word the caller doesn't hold is refused.
    public async Task<Result<Unit>> HandleAsync(GrantRoles operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, [.. Roles.Of(operation.Declared), .. operation.Defined.Select(id => new TenantRole(id))], ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

- **Its home is fixed where it's defined.** `ITenantRoles.DefineAsync(name, access)` answers its `TenantRole`. From a
  tenant's write while the tenant is under no organization, it's the tenant's; from a member's write at an organization's
  level, the organization's, reaching every tenant under it. A tenant under an organization defines none of its own
  (`role.at_parent`): its organization's members do, at its level. It's edited (`EditAsync`, its name and its whole set of
  words) and removed (`DeleteAsync`) from a write at its home's level alone; a name is its home's once (`role.taken`).
- **What grants where.** A tenant grants through the roles homed at it and at the organization it's under now; an
  organization through its own. A tenant that comes under an organization keeps its own roles granting, and new ones go to the
  organization; one that leaves it stops granting through the organization's, at the next call, and its own still grant.
  `ListAsync()` lists what may be granted here, each with its `Level`; a member's set lists only the roles that grant there,
  so one held from an organization the tenant left isn't listed (a member holding only that lists none), and re-saving the set
  that's shown drops it. Granting a role that isn't defined there is `role.unknown`. The platform names an organization to list
  its roles (`ListAsync(organization)`) for its own grants and invitations; defining them is the organization's.
- **Held as each call opens.** A member's unit of work reads their tenant roles' words in the same look that pins their
  membership, and a write holds those roles from change until it commits, so an edit waits for it and holds from the next call:
  their own, their jobs' (pinned again as they run) and a delegate's (held to its consented words and what the roles grant
  now). A word the app takes off `Assignable` stops granting through every role at once, and nothing is refused at start for
  what a tenant stored.
- **No more than its giver holds.** No one defines, edits, removes or assigns a role granting a word they don't hold
  (`access.beyond_issuer`), nor a word the app doesn't let a tenant hand out (`access.unassignable`); a credential bound to one
  scope key changes none. What's issued next is held to the roles as they are (a key, a client, an invitation, a consent); a
  key already issued keeps the words it was issued, being the tenant's credential rather than its issuer's, and is revoked
  like any other.
- **Removed only once no one holds it.** A role a member it reaches holds, or a pending invitation there names, is refused
  removal (`role.held`); a grant racing the removal either commits first and is seen, or finds no role to grant. An
  organization ended takes its roles with it, so one founded again under its key starts with none, and an id a tenant's member
  still holds grants nothing anywhere.
- **Where it's kept.** `levee_tenant_role`, the runtime role reaching it through Levee's functions alone, each holding a role to
  its home; row-level security on and no policy, so a role granted it by mistake reads none of it. A membership's and an
  invitation's tenant roles are a column of their own beside the declared ones (`tenant_roles uuid[]`), never a spelling.

**Held:** a role grants only words the app lets a tenant hand out and its giver holds (`access.unassignable`,
`access.beyond_issuer`); its home is fixed where it's defined, and it grants only at its home and the tenants under it now
(`role.at_parent`, `role.unknown`); an edit holds from the next call; a role held or invited is never removed (`role.held`).
**You decide:** the words a tenant may hand out, the operations that define and grant roles, and any presets your code
defines.

### The platform administers an organization

The platform's staff, a back-office client or the platform's own work manage an organization they're no member of by naming
it, from a platform operation (`Platform = true`), whoever the access policy lets send it: `IMemberships.ListAsync(organization)`,
`GrantAsync(organization, subject, roles)`, `RevokeAsync(organization, subject)`, and `IInvitations.InviteAsync(organization,
address, roles, expiresAt)`, `RevokeAsync(organization, id)`, `ListAsync(organization)`; the roles it may grant there beside the
declared ones are the organization's own, `ITenantRoles.ListAsync(organization)`:

<!-- snippet: organization-administration-contract -->
```csharp
// The platform's staff administer an organization by naming it: across every scope, never at its level, so no membership
// of theirs is needed.
[Operation("organizations.admin_members", "platform-admin", Summary = "An organization's members, for the platform's staff.", Platform = true)]
public sealed record AdminOrganizationMembers(string Organization) : IOperation<IReadOnlyList<OrganizationMember>>;

[Operation("organizations.admin_invite", "platform-admin", Summary = "Invites someone to an organization by address, its first owner included.",
    Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AdminInviteToOrganization(string Organization, [property: Personal] string Address, IReadOnlyList<MemberRole> Roles) : IOperation<Guid>;
```
<!-- end-snippet -->

<!-- snippet: organization-administration-handlers -->
```csharp
internal sealed class AdminOrganizationMembersHandler(IMemberships memberships) : IOperationHandler<AdminOrganizationMembers, IReadOnlyList<OrganizationMember>>
{
    // The same call a member makes at the organization's level, naming it.
    public async Task<Result<IReadOnlyList<OrganizationMember>>> HandleAsync(AdminOrganizationMembers operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<OrganizationMember>>.Success([.. (await memberships.ListAsync(operation.Organization, ct)).Select(m => new OrganizationMember(m.Subject, Roles.Named(m.Roles)))]);
}

internal sealed class AdminInviteToOrganizationHandler(IInvitations invitations) : IOperationHandler<AdminInviteToOrganization, Guid>
{
    // An organization with no member yet is invited its owner by address: accepting it at the organization's level makes them one.
    public async Task<Result<Guid>> HandleAsync(AdminInviteToOrganization operation, OperationContext context, CancellationToken ct) =>
        (await invitations.InviteAsync(operation.Organization, operation.Address, Roles.Of(operation.Roles), context.Now.AddDays(14), ct)).Map(i => i.Id);
}
```
<!-- end-snippet -->

- **One rule, two ways in.** The calls are a member's at the organization's level, with the organization named: the same
  turn per organization, the same `scope.last_owner` (a grant or revoke never takes the last owner, its revoke included; an
  organization with none may be granted its owner), the same invitation refreshed by address and delivered through `DeliverToParents`, its
  inviter the platform's caller.
- **A client grants no more than it holds.** A caller limited to access words (the back office's client, an
  `IAccessLimitedPrincipal`) grants and invites only roles whose every word it holds, or it's refused
  `access.beyond_issuer` ("The caller doesn't hold 'owner', so it can't invite as owner, which grants it."), as a member's
  invitation is. Its words are those it was registered for, not what the policy grants it: a back office that makes an
  organization's first owner is registered for every word the top role grants beside its own
  ([Sign-in](sign-in.md#you-write) shows it), and the policy still lets it send only its own operations. Staff and the
  system carry no such limit, and are held by the policy alone.
- **A first owner with no account.** An organization with no member yet is invited its owner by address; the invitee signs in
  with it and accepts at the organization's level (`Joins = Join.Invited`), as any invitee does. `FoundParentAsync` stays the
  founding of one whose owner has a subject already, held to the same ceiling as a grant of the top role
  (`access.beyond_issuer`, failing its operation).
- **The directory.** `IMemberships.ParentsAsync(after, limit)`, from a platform operation, lists every organization with a
  member, a project under it or a pending invitation, a page at a time by key. Levee ships these as staff-only operations of
  its own too ([The platform's administration](admin.md)).
- **The platform's alone.** Naming an organization from any other operation, or changing one from an operation declaring no write, is refused as a bug,
  with the fix. A change sent from inside another operation's handler is refused too: that handler's transaction may hold the
  organization's turn until it commits, so the change would wait on it forever; make it in the handler itself, which shares
  its transaction. For the same reason, a write that changed an organization this way sends no other write until it commits.
- **A decision that reads them.** An unscoped read sent as the system (Levee.Identity's sign-in decision) sends an internal
  platform read naming the organization, and answers from it.
- **Upgrading.** The calls are this release's (0.12.0): on a schema the owner hasn't upgraded, or whose runtime role an earlier
  release's grants have since reset, each call is refused with the fix, upgrade then grants. Nothing an app declares tells the
  Host it names an organization, so it's asked on each call, not at start.

**Held:** naming an organization from anything but a platform operation's handler, or changing one from an operation
declaring no write, is
refused as it runs ([run-time checks](reference/run-time-checks.md#security)); a caller limited to access words grants
and invites only roles whose every word it holds (`access.beyond_issuer`); no change takes the last owner
(`scope.last_owner`). **You decide:** who the policy lets send the platform's operation, the words a back office's
client is registered for, and the email `DeliverToParents` delivers.

### An organization ended

Offboarding, an erasure request, staff closing an account: the platform's write that ends the organization ends Levee's rows
of it, and the app's, together. `IMemberships.EndParentAsync(organization)`, from a platform write naming it:

<!-- snippet: organization-close-contract -->
```csharp
// The platform's write that closes an organization: Levee's rows of it and the app's end together, or neither does.
[Operation("organizations.close", "platform-admin", Summary = "Closes an organization: its members, clients and invitations ended, its profile removed.",
    Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CloseOrganization(string Organization) : IOperation<Unit>;
```
<!-- end-snippet -->

<!-- snippet: organization-close-handler -->
```csharp
internal sealed class CloseOrganizationHandler(IMemberships memberships, IOrganizationProfiles profiles) : IOperationHandler<CloseOrganization, Unit>
{
    // Levee's first, as a member's write at its level takes the organization's turn before its profile row; refused
    // (scope.parent_held), nothing of either is ended.
    public async Task<Result<Unit>> HandleAsync(CloseOrganization operation, OperationContext context, CancellationToken ct)
    {
        var ended = await memberships.EndParentAsync(operation.Organization, ct);
        if (!ended.IsSuccess)
        {
            return ended.Error;
        }
        await profiles.RetireAsync(operation.Organization, ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

- **All of Levee's, at once.** Every member removed, the last owner included (the one change `scope.last_owner` lets take
  them all); every client registered at the organization revoked; with Levee.Invitations installed, every pending
  invitation to it ended. What the app keeps of it (its profile, its plan) the same handler retires, so both commit or
  neither does, and the write's audit is the record of who ended it.
- **Refused, nothing changed (`scope.parent_held`).** While a project under it would be left with no owner, the
  organization's having been its only ones: retire or move it in the same write, before the call (the mapping follows the
  app's rows as they're written, so flush tracked changes first, `IFlush`), or grant it an owner of its own. While a credential
  receipt for a client at it is open: only the staff who asked may cancel it, or end the organization once it lapses. An
  organization with no owner left takes none from its projects, and is ended whatever they hold. An expired invitation
  stays as it's listed, expired.
- **Ended once, never retired.** A later founding, owner's grant, invitation or client makes the organization again; whether
  one may is the app's to decide, from its own row.
- **Held still while it commits.** Until its write commits, the ending holds every project's membership change, every
  project's move, every credential receipt, every client issued and, where the app issues clients, every one the
  platform revokes across the app, and the organization's own clients, a token issued to one included (not reads, not a
  member's work pinned to another organization's membership, and not by itself a token to another organization's client,
  which only a write waiting on the ending and holding that client delays), so what it looked at stays as it was: keep
  what follows it in the write short, as the example's one delete. A project's last owner of its own removed as it runs
  either commits first, and the ending refuses, or waits and is refused `scope.last_owner`; a client the platform issues
  or rotates at the organization as it runs either commits first, and is revoked, or waits and is made after, while a
  member's write at it waits and finds them no longer a member. A token is ordered by its client's recording as active,
  which the Host commits before it hands the token out: one whose client was recorded before the ending is refused at
  its next use once the ending commits, one after finds the client revoked and is never issued. A write that holds one
  of these and then waits on another the ending holds (the organization's turn, a receipt after a client's revoke) is a
  lock cycle Postgres breaks: one of the two answers `store.contention`, to try again.
- **Upgrading.** The call is this release's (0.20.0): Levee's schema, by a new migration of the app's whose `Up` is
  `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's),
  then its modules (Levee.Invitations' and API access' version 4), as the Tool deploys them. On a schema not yet
  upgraded the call is refused with the fix; a module installed before its version 4 refuses it too, rather than leave
  its rows of the organization live, whether or not the Host composes it. A 0.19 Host runs beside it unchanged.

**Held:** the ending is the platform's write's alone, and ends every member, client and pending invitation of the
organization together, or refuses while a project would be left with no owner or a receipt to it is open
(`scope.parent_held`). **You decide:** when an organization is ended, what of the app's goes with it, and whether it may
be made again.

### An organization's own rows

Its profile, its settings, the name its projects go by: rows the organization's members change, at its level, as their role
there grants. A table opens to them in its migration, `EnableScopeParentWrites` in `EnableScopeParentIsolation`'s place
(`dotnet levee db isolate <table> <column> --parent --members-write` prints its SQL):

<!-- snippet: parent-writes-migration -->
```csharp
// The organization's own profile, which its members change at its level, each the rows of the organization their
// membership pins; its members' list beside it stays the platform's to write.
migrationBuilder.EnableScopeParentWrites("organization_profiles", "OrganizationId");
```
<!-- end-snippet -->

The write names its organization at its level, its access a word the member's role there grants:

<!-- snippet: organization-rename-contract -->
```csharp
// The organization's own row, written by its member at its level: a role of theirs there grants the access, and the database writes
// only the rows of the organization their membership pins.
[Operation("organizations.rename", "owner", Summary = "Renames the organization.", Level = ScopeLevel.Parent, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record RenameOrganization(string Organization, string Name) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
```
<!-- end-snippet -->

<!-- snippet: organization-rename-handler -->
```csharp
/// <summary>An organization's own profile, a table its members write at its level (EnableScopeParentWrites).</summary>
[Port]
public interface IOrganizationProfiles
{
    /// <summary>How many of the organization's profiles it renamed: none of another organization's, whatever it names.</summary>
    Task<int> RenameAsync(string organization, string name, CancellationToken ct);

    /// <summary>Removes the organization's profile, from the platform's write that closes it.</summary>
    Task RetireAsync(string organization, CancellationToken ct);
}

internal sealed class RenameOrganizationHandler(IOrganizationProfiles profiles) : IOperationHandler<RenameOrganization, int>
{
    public async Task<Result<int>> HandleAsync(RenameOrganization operation, OperationContext context, CancellationToken ct) =>
        await profiles.RenameAsync(operation.Organization, operation.Name, ct);
}
```
<!-- end-snippet -->

- **Held to the organization their membership pins.** The database admits a member's write of such a table only for the
  organization the unit of work pinned their membership of, the rows it reads and the rows it leaves alike: a row of another
  organization is never reached, whatever the handler names, and none is moved to one. The organization's turn and their
  membership row are held until the write commits, so a demotion or a revoke waits for it and the role it ran under is the
  one it commits under. No project's write, no caller held to the organization by its credentials, no invitee's acceptance
  (it joins, and writes nothing else) and no Host from before 0.18.0 writes these rows; the platform still writes every
  organization's.
- **Its own tables alone.** A table under `EnableScopeParentIsolation` (an organization's vendor credentials, its members'
  list) stays the platform's to write: a member's write to one fails at the database as any write outside its scope does.
  An app's own policy that admits a transaction by `levee_parent()` admits a member's write at the organization's level too.
- **The projects' table.** Where the table naming each project's organization (`EnableScopeParents`) is opened to its
  members, on its parent column, a member changes a project's other columns (its name) and makes, moves or removes no project:
  the table's own trigger refuses it to anything but the platform's write, `scope.violation` with the fix, so no project
  under an organization ever adopts a key something else was kept under. A table that's partitioned or inherits isn't opened.
- **Kept under the organization, apart.** The write's audit, its aggregates' history and its committed events name the
  organization in a column of their own, from the pin, their scope no one's: the organization's members read its history at
  its level (`IAggregateHistory`), and no project does. An idempotency key's answer is replayed only at the organization it
  was kept at (`idempotency.mismatch` at another), and every partition's kept read moves on.
- **Upgrading.** Every Host, worker and image the app could roll back to runs 0.18.0 or later before a table is opened to
  its members: an earlier Host's write at the organization's level writes none of its rows, and an earlier Host proving the
  table refuses it.

**Held:** the database writes a member's rows of the organization their membership pins, on a table opened to them
(`EnableScopeParentWrites`), and a partition is made, moved or removed by the platform alone; the dispatcher holds them to
their role there (`scope.role`). **You decide:** which tables the organization's members write, which role's words grant
which write, and what a write there changes.

## What holds it

- **The build** refuses every way it knows for the app's code to step around the pipeline: committing, opening a
  connection of its own, setting the scope settings, writing the audit, locating services, I/O in the core, calling the
  application from a Host, making or holding a principal outside where the app composes (LEVEE004, LEVEE005, LEVEE012,
  LEVEE013, LEVEE018, LEVEE021), or, in a Host, sending a secret's operation other than a sign-in as a principal made there
  (LEVEE045). An access policy, and a module's grant, reads the scope's key (LEVEE113); a policy refuses only with the
  codes it declares (LEVEE111); a check decides and doesn't act (LEVEE117); a read answers no secret (LEVEE116), and one found by a
  secret isn't cached (LEVEE121), nor one that reads a verified address (LEVEE162); a parent's level reads, and writes only its memberships (LEVEE124); a partition is joined in its own write (LEVEE129). Turning the rules
  off is refused too (LEVEE006, LEVEE009): by property, by severity or a global config's `build_property.Levee*`, by a
  generated-file header, or by a Test role on a project with no test framework.
- **The dispatcher, as it's first resolved,** refuses a module's grant answering a word an operation it doesn't handle
  declares, a word two grants answer, or one no operation declares ([startup checks](reference/startup-checks.md#security)).
- **The Host's start** refuses a second context, a context the guard can't reach, a separate context connecting as the
  app's role, a role row-level security doesn't bind, and a table or view it reaches that row-level security doesn't
  hold: connected as the app's role, before any hosted service starts, so the Host doesn't start
  ([startup checks](reference/startup-checks.md#postgres)). A database start didn't reach (a connection chosen per call)
  is checked by its first operation, answered `internal` until it holds.
- **At run time** the app's context refuses any command outside an operation's transaction: a seeder, a hosted loop, a
  context resolved by hand ([run-time checks](reference/run-time-checks.md#postgres)); a principal made with a blank
  subject is refused as it's made, and a projection answers it `internal`; a caller's addresses read by anyone but the
  person, who holds an address asked by anyone but the platform's caller, and either read under a kept one, throw
  ([run-time checks](reference/run-time-checks.md#security)).
- **The database** refuses an undeclared write (a read-only transaction), a row outside the scope (row-level security),
  any change to an audit record (no grant of it), and a caller held to a parent in a partition that isn't under it as its
  unit of work opens (`scope.parent`), a move waiting for its write to commit.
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

- **Who belongs where:** the roles and the access words each grants (`LeveeOptions.Membership`), the operations that
  change memberships (`IMemberships`), the writes a person founds a tenant and accepts an invitation with (`Joins`), and
  how an invitation is delivered (`Invitations(...)`, the app's own operation) and whose addresses are verified
  (Levee.Identity's, or another provider's read from the caller, `AddLeveeVerifiedAddresses`).
- **Who the caller is:** the Host's authentication and the principals it makes (an `IScopedPrincipal` for credentials
  bound to one tenant, its operations `CallerScoped = true`, and an `IAccessLimitedPrincipal` too for a key or a client
  Levee issues, held to its access words; an `AnonymousPrincipal` for what anyone may do). Before
  the identity provider is wired, Development's sign-in is Levee's mechanism carrying the app's shape: the claims a web's
  `AddLeveeDevelopmentSignIn` asks for are the app's to name, and the Host's same delegate makes the principal from them
  as from its provider's token. It's unsigned, so the Host and the web each refuse to start with it outside Development
  ([Webs](web.md#signing-in)). In production it's Levee.Identity's, or an external provider's, never a scheme of the
  app's own ([Sign-in](sign-in.md)).
- **Who may do what:** the app's one `IAccessPolicy`, before the transaction opens, and an `IAdmission` for a check that
  needs it (a membership row, a lease); each declares what it refuses with `[Refuses]`. What each caller is shown is the
  same policy's `ListsAsync`, or everything when it doesn't answer it. No rule knows the app's tenancy, so the policy's
  own tests hold it: the scaffold's test its default (a member granted by kind, whom the database holds to their
  memberships; an owner's work only in a tenant or at a parent's level; an anonymous caller refused), and `Levee.Testing`'s `AccessRequests.For`
  makes the request for each grant the app adds.
- **What a module's operations need:** the module's `IAccessGrants`, for its own words, and the policy's arm that
  accepts what it grants, or refuses it.
- **Who a job runs as:** an `IJobPrincipals`, restoring the enqueuer as they are now.
- **Where a parent's work goes:** the routing (keywords, a conversation's first project) is the app's; a caller held to
  a parent is an `IParentScopedPrincipal`, and its keys are claimed through `IPartitionClaims`.
- **What's personal and what's secret:** `[Personal]` and `[Secret]`, on the contract.

How each decision is enforced (once, before the handler; isolation by the database; the audit) is Levee's.

## Not here

- [A rule that refuses a grant not comparing the caller's tenant with the scope](decisions/the-policy-is-the-apps-the-scaffold-tests-its-default.md):
  the policy is the app's; the scaffold tests its default, and the app tests each grant it adds.
- [A member's read across their organizations, run across every scope](decisions/a-members-read-across-every-scope.md): one
  read per organization, at its level ([above](#membership-at-a-parents-level)).

- [Sign-in endpoints that run internal operations as a principal taken from the request](decisions/sign-in-endpoints-stay-in-the-host.md):
  in the Host, which authenticates.
- [Production sign-in the app writes itself](decisions/sign-in-composed-by-levee.md): Levee.Identity, the principal
  made from its claims by generated code ([Sign-in](sign-in.md)).
- [A server-to-server API's client-credentials token endpoint](decisions/client-credentials-through-the-identity-provider.md):
  OpenIddict's, a client registered for one scope key.
- [Reading tables before there's a caller](decisions/reads-before-a-caller-are-internal-operations.md): internal
  operations.
- [An operation that answers who the caller is](decisions/who-the-caller-is.md): a web reads its cookie, a client the app's
  own read from `context.Principal`.
- [A keyed write's answer kept in the clear](decisions/a-keyed-answer-kept-as-answered.md): a write whose answer needn't
  carry a personal value answers its id, and the caller reads the rest; the owner's sweep bounds how long a row stays.
- [Handing a secret to a vendor before the operation commits](decisions/secret-handover-as-a-job.md): a job, which
  commits with the operation.
- [An input-only marker, or a value object that refuses to be written](decisions/an-input-only-the-handler-reads.md):
  `[property: Secret]` on the input member ([above](#an-input-only-the-handler-reads)).
