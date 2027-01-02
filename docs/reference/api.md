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
- `ModuleGranted { get; init; } -> bool`: The module's `IAccessGrants` that answers for the operation's access word granted it: the app's policy accepts it by an arm of its own, after what it refuses everyone (`_ when request.ModuleGranted => null`), or refuses it. False where no module answers the word, or it didn't grant.
- `Operation { get; init; } -> Levee.OperationDescriptor!`
- `Principal { get; init; } -> Levee.Principal!`
- `Scope { get; init; } -> Levee.WorkScope!`

**`Levee.AccessWordAttribute`**: What an access word lets a caller do, in the one line a person reads before letting an app act for them: the consent page shows it, and `catalog.json` and OpenAPI publish it. Declared once in the app (LEVEE154), in a project whose own operations declare the word (Contracts, or Application for an internal one); a word a third-party resource offers needs one, or the Host doesn't start.

- `AccessWordAttribute(string! word, string! description) -> void`
- `Description { get; } -> string!`
- `Word { get; } -> string!`

**`Levee.AdapterAttribute`**: Names an adapter of a port that is `PortAttribute.SelectedBy` a setting, or sets its lifetime. An unnamed, scoped adapter needs no attribute.

- `AdapterAttribute(string? name = null) -> void`
- `Lifetime { get; set; } -> Levee.AdapterLifetime`
- `Name { get; } -> string?`
- `TakesCredentials { get; set; } -> bool`: It's handed a sealed credential opened for what isn't an HTTP send (a CLI's environment, a socket's handshake), through `ICredentialHandover`: trusted with it, as a provider's handlers are with what's on the wire (LEVEE152).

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

**`Levee.AddressKind`**: What an address is: an email, or a phone number.

- `Email = 0 -> Levee.AddressKind`
- `Phone = 1 -> Levee.AddressKind`

**`Levee.AddressVerification`**: How a verified address is held.

- `Confirmed = 0 -> Levee.AddressVerification`: Confirmed on the person's account, which alone holds it so: by a code sent to it, or made so by the Tool (`LeveeIdentitySetup.PersonAsync`).
- `Vouched = 1 -> Levee.AddressVerification`: The word of a provider the app trusts (an external login's `EmailVouchedBy`, another provider's token): two people's logins may vouch for the same one.

**`Levee.AggregateChange`**: One committed write of an aggregate: when, by whom (the principal's subject), and through which operation.

- `AggregateChange(System.DateTimeOffset At, string! Subject, string! Operation) -> void`
- `At { get; init; } -> System.DateTimeOffset`
- `Operation { get; init; } -> string!`
- `Subject { get; init; } -> string!`

**`Levee.AnonymousPrincipal`**: A caller with no credentials, for what anyone may do (a customer's shared link, a sign-in). The access policy decides what that is, within what's in no one's scope (`Unscoped`); an operation that runs in its caller's own scope, or across every scope, answers it `ErrorKind.Unauthenticated`, since what it lacks is credentials, not permission.

- `AnonymousPrincipal() -> void`
- `override Credential { get; } -> Levee.CredentialKind?`
- `override Kind { get; } -> Levee.SubjectKind`

**`Levee.ApiKey`**: A key of the scope, as listed: never its secret.

- `Access { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `ApiKey(System.Guid Id, string! Prefix, System.Collections.Generic.IReadOnlyList<string!>! Access, string! IssuedBy, System.DateTimeOffset IssuedAt, System.DateTimeOffset? ExpiresAt, System.DateTimeOffset? RevokedAt, System.DateTimeOffset? LastUsedAt) -> void`
- `ExpiresAt { get; init; } -> System.DateTimeOffset?`
- `Holder { get; init; } -> string?`: The holder it was issued for (`IApiKeys.IssueForAsync`); null for a key of the scope's own.
- `Id { get; init; } -> System.Guid`
- `IssuedAt { get; init; } -> System.DateTimeOffset`
- `IssuedBy { get; init; } -> string!`
- `LastUsedAt { get; init; } -> System.DateTimeOffset?`
- `Prefix { get; init; } -> string!`
- `RevokedAt { get; init; } -> System.DateTimeOffset?`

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
- `Failure { get; init; } -> string?`: Levee's code for how it failed (`provider.unavailable`, `operation.cancelled`, `internal`), when it did; for one answered, `provider.credential_refused` where the vendor refused its credential.
- `Id { get; init; } -> System.Guid`: The send's id, which its logs carry as the call's id.
- `MayHaveReached { get; init; } -> bool`: Whether the vendor may have received it, and so may bill it: true unless nothing of it was handed to the wire.
- `Operation { get; init; } -> string!`: The operation whose handler sent it.
- `Origin { get; init; } -> string?`: The origin of the tenant's endpoint it was sent to (`TenantEndpoint.Origin`: its scheme, host and port), never its path or query, which can carry the tenant's secret; null for a send to the provider's own address, and for every send recorded before 0.10.0.
- `Outcome { get; init; } -> Levee.BilledOutcome`: How it ended, as far as the app knows.
- `Provider { get; init; } -> string!`: The provider's name, as `[Provider]` declares it.
- `RetryOf { get; init; } -> System.Guid?`: The send this one was sent again after, when the vendor refused that one's credential and the credential was had afresh for one more (`ProviderCredentialExchange`, or Levee's own client credentials): the pair is one call the app made, the first refused (`BilledSend.Failure``provider.credential_refused`). Null for any other send.
- `Status { get; init; } -> int?`: The vendor's status, when it answered.
- `Subject { get; init; } -> string!`: Who that operation ran for (`Principal.Subject`).

**`Levee.BriefAttribute`**: A need an app meets, and the shape this type gives it. `dotnet levee brief` reads it from the assemblies the tool ships, and in an app from every project and package its Hosts build with, so an agent working in the app reads a module's shapes beside Levee's.

- `BriefAttribute(string! need) -> void`
- `Doc { get; init; } -> string!`: Where it's documented. Levee's: a page and one of its headings (`docs/jobs.md#Scheduled work`), a page alone, or a rule (`LEVEE021`). An app's: a file in the app, relative to its root (where its solution is), and a heading, or a rule.
- `Index { get; init; } -> string?`: The brief's index row, in markdown: what to write, short enough for one line (``[ProviderAction("name", Acts.ByKey)]``). The type's own name when unset, which is enough only where the name is what's written.
- `Need { get; } -> string!`: What the app needs, in its own words.
- `Shape { get; init; } -> string!`: What to write, in a sentence an agent can act on.

**`Levee.CachedAttribute`**: A read whose result the dispatcher keeps and answers again, after the access policy and admissions allow each call: keyed by its input, the database it reads, its scope's partition and the caller (unless `CachedAttribute.Shared`), and dropped by any write that commits in that partition, which bumps the partition's generation in its own transaction. Every call is still authorized as it's answered. A read only, never a subscription, a platform one or one whose input holds a `SecretAttribute` (LEVEE121).

- `AcrossScopes { get; set; } -> bool`: One result for every caller in every scope, kept its `CachedAttribute.Seconds` whatever commits: a read of what no tenant owns (a market rate, a public search), `Unscoped` and `CachedAttribute.Shared` alone (LEVEE121). What it's sent to a vendor with is the platform's own credential; a tenant's, anywhere under it, is refused before it's sent.
- `CachedAttribute() -> void`
- `Seconds { get; set; } -> int`: How long a result is kept at most, from 1 second to a day: a write in the partition drops it sooner.
- `Shared { get; set; } -> bool`: One result for every caller in the scope, where the handler reads nothing of who asks (LEVEE041); otherwise each caller's is their own.

**`Levee.Caller`**: Who a token Levee's identity provider issued was issued to, as its `levee_caller` claim names it.

- `Client = 1 -> Levee.Caller`: A server's client, bound to the one scope it was registered for: an `IScopedPrincipal`.
- `Delegate = 4 -> Levee.Caller`: A third-party client a member consented to, acting for them: an `IDelegatePrincipal`, held to the partition the member chose and the access words they consented to.
- `Guest = 3 -> Levee.Caller`: A visitor who hasn't verified who they are, held to a partition of its own (its subject): an `IGuestPrincipal`. Verifying makes it a person, and what it made moves to them in the operation the app declares.
- `ParentClient = 6 -> Levee.Caller`: A server's client registered at a parent's level (an organization's), reaching each partition under that parent that a call names: an `IParentScopedPrincipal`.
- `ParentDelegate = 8 -> Levee.Caller`: A third-party client a member consented to at a parent (an organization), acting for them in every partition under it and at its own level: an `IParentDelegatePrincipal`, held on every call to the member's membership of that parent as it is then, the partition's parent as it is then, their roles there and the access words they consented to.
- `Person = 0 -> Levee.Caller`: A person, signed in with a password, a passkey or an external login: an `IMemberPrincipal`.
- `Platform = 2 -> Levee.Caller`: The platform's own client (a back-office server), registered as the platform's.
- `Staff = 5 -> Levee.Caller`: The platform's own staff, signed in as people are, decided per sign-in by the app (`o.SignIn.Decides`): no `IMemberPrincipal`, holding no membership, granted by the access policy, its `Principal.Kind``SubjectKind.Operator`.
- `StaffDelegate = 7 -> Levee.Caller`: A third-party client the platform's staff connected, acting for them: an `IStaffDelegatePrincipal`, held to the access words they selected, to the staff grant they signed in under and to their connection, which a fresh sign-in began; no membership, no scope, its `Principal.Kind``SubjectKind.Operator`.

**`Levee.ChangeSignal`**: That something of `ChangeSignal.Kind` changed, in `ChangeSignal.Scope`: a hint to read again, never the data.

- `ChangeSignal(string! Kind, string? Key, string? Scope) -> void`
- `Key { get; init; } -> string?`
- `Kind { get; init; } -> string!`
- `Scope { get; init; } -> string?`

**`Levee.ClaimKind`**: Whose a claim is, and so how long it lasts.

- `Dedup = 0 -> Levee.ClaimKind`: An event's: the parent's, kept when the partition that claimed it moves, so a redelivery after a move is still a duplicate.
- `Route = 1 -> Levee.ClaimKind`: A route's: the partition's, dropped as the partition moves to another parent, since the route is no longer that parent's to give.

**`Levee.ConnectionInScope`**: Who a delivery runs as when the connection it came for (`InboundOptions.ConnectFrom`) is one scope's root: its deliveries run in that scope. Made by Levee alone, as the delivery is verified with the root's own keys, its subject the source and the root's row; sealed, so nothing poses as one. The app's access policy grants it by its `ConnectionInScope.Source`.

- `Connection { get; } -> System.Guid`: The root's key: the connection the route named.
- `override Credential { get; } -> Levee.CredentialKind?`
- `Holder { get; } -> string!`: The holder the root's row is held by (`EnableScopeHolderIsolation`), its deliveries run as inside `ConnectionInScope.Scope`; blank for a row held by none.
- `override Kind { get; } -> Levee.SubjectKind`: No person's: a vendor's account, recorded as the platform acting, so no drain counts its deliveries as a customer's.
- `Scope { get; } -> string!`
- `Source { get; } -> string!`: The inbound source the delivery came to, as it's registered.

**`Levee.ConnectionUnderParent`**: Who a delivery runs as when the connection it came for is a parent's own root (an organization's): its deliveries run in partitions under that parent. Made by Levee alone, as `ConnectionInScope` is.

- `Connection { get; } -> System.Guid`: The root's key: the connection the route named.
- `override Credential { get; } -> Levee.CredentialKind?`
- `override Kind { get; } -> Levee.SubjectKind`: No person's: a vendor's account, recorded as the platform acting, so no drain counts its deliveries as a customer's.
- `Parent { get; } -> string!`
- `Source { get; } -> string!`: The inbound source the delivery came to, as it's registered.

**`Levee.Consent`**: A consent as it's listed.

- `Access { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`: The access words consented to.
- `Client { get; init; } -> string!`: The client's id: its metadata document's URL, or the one registration issued it.
- `ClientName { get; init; } -> string!`: The name the client gave itself.
- `Consent(System.Guid Id, string! Client, string! ClientName, string! Scope, string! Resource, System.Collections.Generic.IReadOnlyList<string!>! Access, System.DateTimeOffset GrantedAt) -> void`
- `GrantedAt { get; init; } -> System.DateTimeOffset`: When the person consented.
- `Id { get; init; } -> System.Guid`: The consent's id, which revokes it.
- `Parent { get; init; } -> string?`: The parent (an organization) a connection acts across, every partition under it and its own level, where the member consented to it as a whole (`t.ParentConnections()`); null for any other, whose `Consent.Scope` says where it acts.
- `Resource { get; init; } -> string!`: The resource its tokens are for.
- `Scope { get; init; } -> string!`: The scope key it acts at: a partition, or one of its sub-scopes where the app offers them (`acme:live`); empty for a staff connection, and for one at a whole parent (`Consent.Parent`).
- `Staff { get; init; } -> bool`: A connection the person made as the platform's staff, in no partition (`Consent.Scope` is empty), under their staff grant.

**`Levee.ConsentGeneration`**: Which consent of a connection's grant is the one that stands: the grant's own count, which grows with each consent and each disconnect and never comes back (`ConsentGeneration.Value`), of that very grant (its provider, its row, and the grant as `OAuthGrant.New()` made it, so one made again on the same row counts apart). An app that keeps something per consent (the vendor account a consent reached) keeps it under its text (`ConsentGeneration.ToString`, read back by `ConsentGeneration.Parse`). A disconnect, or the row retired, moves the count on with no consent under it. Sent with `ProviderCredential.Granted(grant, generation)`, a send goes only under that very consent.

- `ConsentGeneration() -> void`
- `static Parse(string! text) -> Levee.ConsentGeneration`: A generation as `ConsentGeneration.ToString` wrote it.
- `Value { get; } -> long`: The grant's count: 0 for a grant never consented to.

**`Levee.CredentialAttribute`**: A vendor credential an entity keeps (a tenant's own key, its OAuth client): a sealed partial record whose every member is text, its secrets `SecretAttribute`. The build writes how it prints with the secrets left out, and holds its shape (LEVEE125). Kept on an entity as `Sealed`, never as its members.

- `CredentialAttribute() -> void`

**`Levee.CredentialKind`**: How a caller proved who it is, as Levee records it: a closed set, so what's recorded means the same in every app and every release. Four, as they differ in what an analyst asks of them: no proof at all; a person's interactive session (a cookie the host can revoke); a key issued to a client or a tenant (long-lived, a machine's); a token minted by an identity provider or a link (a bearer's, short-lived, scoped). The platform acting on its own presents none.

- `ApiKey = 2 -> Levee.CredentialKind`
- `None = 0 -> Levee.CredentialKind`
- `Session = 1 -> Levee.CredentialKind`
- `Token = 3 -> Levee.CredentialKind`

**`Levee.CredentialLead`**: The leads a kind of credential is written with: `CredentialLead.Current`, what Levee issues it under, and `CredentialLead.Retired`, leads the app moved off, still read, so what it issued under them keeps working. Each is 3 to 16 of `a-z`, `0-9` and `_`, a letter first and `_` last.

- `CredentialLead(string! current, params System.Collections.Generic.IReadOnlyList<string!>! retired) -> void`
- `Current { get; } -> string!`: What a credential of this kind is issued under.
- `Retired { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`: The leads still read as this kind's besides `CredentialLead.Current`; none is issued.

**`Levee.CredentialLeads`**: The leads of the credentials an app hands out, each kind's the app's own (`LeveeOptions.CredentialLeads`), so a leaked one names the app that issued it and a secret scanner can match it. The database lists the same leads, written by the owner (`LeveeSchema.CredentialLeads`): a Host whose leads differ doesn't start. A kind the app doesn't use stays unset.

- `ApiKeys { get; init; } -> Levee.CredentialLead?`: An API key's (`IApiKeys`).
- `CredentialLeads() -> void`
- `RegisteredClients { get; init; } -> Levee.CredentialLead?`: A registered client's id and secret (`IRegisteredClients`).
- `ThirdPartyClients { get; init; } -> Levee.CredentialLead?`: The id of a client a third party registers at Levee.Identity's `connect/register`.

**`Levee.CredentialOpened`**: How a sealed credential Levee tried to open came out.

- `Opened = 0 -> Levee.CredentialOpened`
- `Unavailable = 2 -> Levee.CredentialOpened`: The key ring couldn't reach its key now: `provider.credential_unavailable` at a send.
- `Unreadable = 1 -> Levee.CredentialOpened`: It didn't open under its own row, or opened without what its use needs: `provider.credential_unreadable` at a send.

**`Levee.CredentialOpening`**: A sealed credential Levee opened, or tried to: the row and column it's kept in, how it came out, and what for, a send (`CredentialOpening.Provider`, `CredentialOpening.Action`, in `CredentialOpening.Operation`), a vendor's delivery being accepted (`CredentialOpening.Source`), before its signature is verified, or an adapter it's handed to (`CredentialOpening.Adapter`, in `CredentialOpening.Operation` or `CredentialOpening.Step`). Never the credential.

- `Action { get; init; } -> string?`: The provider's action the send is; null for a delivery's.
- `Adapter { get; init; } -> System.Type?`: The adapter it was handed to (`ICredentialHandover`); null for a send's or a delivery's.
- `At { get; init; } -> System.DateTimeOffset`: When it was judged.
- `Caller { get; init; } -> Levee.Principal?`: Who the operation or the long step runs as, or, for a delivery, the connection's own caller the row makes.
- `Column { get; init; } -> string!`: The column it's kept in.
- `Connection { get; } -> string!`: The connection, as a billed send's record names it: `schema.table/key`.
- `CredentialOpening(System.Type! Root, string! Schema, string! Table, System.Guid Key, string! Column, Levee.CredentialOpened Outcome, System.DateTimeOffset At) -> void`
- `Key { get; init; } -> System.Guid`: Its row's key.
- `Operation { get; init; } -> Levee.OperationDescriptor?`: The operation whose send opened it, or whose handler it was handed in; null for a delivery's or a long step's.
- `Outcome { get; init; } -> Levee.CredentialOpened`: How it came out, judged as what opened it uses it.
- `Provider { get; init; } -> string?`: The provider the send is to; null for a delivery's.
- `Root { get; init; } -> System.Type!`: The entity it's kept on.
- `Schema { get; init; } -> string!`: The schema its table resolved to.
- `Scope { get; init; } -> Levee.WorkScope?`: The operation's scope, or the long step's (null for the platform's); null for a delivery's.
- `Source { get; init; } -> string?`: The inbound source whose delivery opened its webhook key; null for a send's.
- `Step { get; init; } -> string?`: The process's long step it was handed in; null outside one.
- `Table { get; init; } -> string!`: Its table.

**`Levee.CredentialTarget`**: Where a credential the platform names is bound (`IApiKeys`, `IRegisteredClients` from a platform operation): a scope key, whole (mode and all); a holder in one; or, for a registered client, a parent.

- `static AtParent(string! parent) -> Levee.CredentialTarget!`: The parent `parent` (an organization): a registered client alone is bound to one.
- `Holder { get; } -> string?`: The holder in `CredentialTarget.ScopeKey` a key is issued for; null for the scope's own.
- `static HolderIn(string! scopeKey, string! holder) -> Levee.CredentialTarget!`: The holder `holder` in `scopeKey`: a key alone is issued for one.
- `Parent { get; } -> string?`: The parent a registered client is bound to; null for a scope's.
- `static Scope(string! scopeKey) -> Levee.CredentialTarget!`: The scope key `scopeKey`, whole: a key there for no holder, or a client there.
- `ScopeKey { get; } -> string?`: The scope key, whole, the credential is bound to; null for a parent's.

**`Levee.DeclaredRole`**: A role `LeveeOptions.Membership` declares, by the name it's declared with.

- `DeclaredRole(string! name) -> void`
- `Name { get; } -> string!`: Its name, as declared.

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
- `static FromResponseAsync(System.Net.Http.HttpResponseMessage! response, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Error!>!`: A platform's failure answer, read back as Levee.Client reads it, for a sender of the app's own (a remote MCP server's `Send` and `List`): a problem (`application/problem+json`) agreeing with the response's status is the platform's error, `ErrorKind.Internal` and its trace included; anything else (a proxy's page, a body that breaks off or runs past 1 MiB, the most taken to parse, a problem that disagrees with its status) is `LeveeErrors.Unreachable`, an `ErrorKind.Unavailable` failure, but for a 401 or 403 with no body, a credential refused before any operation read it: `LeveeErrors.Unauthenticated`, or `LeveeErrors.AccessNotGranted`. Each keeps the response's `Retry-After`. A success has no failure to read, and is refused.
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

**`Levee.EventBatch`**: One delivery to a drain. `EventBatch.Id` is stable across retries (the drain, the source, and the batch's first event), so a drain that writes an object per batch keys it by `EventBatch.Id` and a retry after a crash overwrites it rather than adding another. A retried batch may hold more than the one that failed (what committed past it since), never less at its start, so the overwrite is a superset. A replay of rejected events is keyed by every event it holds (`{drain}.{source}.replay.{first}.{hash}`): its retry holds exactly the same, and no other batch shares its key. A batch sent an event at a time to find the one its drain fails on is keyed by that event (`{drain}.{source}.alone.{event}`), so it never overwrites the whole batch's object, and may repeat events of a whole batch whose answer was lost.

- `Drain { get; init; } -> string!`
- `EventBatch(string! Drain, Levee.ProductEventSource Source, System.Collections.Generic.IReadOnlyList<Levee.ProductEvent!>! Events) -> void`
- `Events { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.ProductEvent!>!`
- `Id { get; } -> string!`
- `Source { get; init; } -> Levee.ProductEventSource`

**`Levee.EventsFrom`**: Where a drain starts reading the audit the first time it runs; after that, its cursor says.

- `Beginning = 0 -> Levee.EventsFrom`: Every record the audit holds, the oldest first: a warehouse's backfill.
- `Now = 1 -> Levee.EventsFrom`: Only what commits from its first start: a receiver that acts on what it's sent must never be sent history.

**`Levee.FeedCursor`**: Where a reader of a feed is: past every row it was handed, or past exactly what was committed as the set's `NowAsync` was asked. Opaque: a client keeps the text it was handed and sends it back, and never reads it. `FeedCursor.Start` (the default) is before every row.

- `FeedCursor() -> void`
- `static Start { get; } -> Levee.FeedCursor`: Before every row: a reader's first page.
- `static TryParse(string? text, out Levee.FeedCursor cursor) -> bool`: The cursor `text` is, as `FeedCursor.ToString` wrote it; empty is `FeedCursor.Start`.

**`Levee.FeedPage<T>`**: A page of a feed: its rows, in the feed's order; the cursor after the last of them (the one handed in when there are none); and whether rows the query keeps are committed past it but held back behind an older transaction still running, so a reader at the end asks again soon. A row a running transaction writes is unseen until it commits: false says only that nothing committed is waiting.

- `FeedPage(System.Collections.Generic.IReadOnlyList<T>! Rows, Levee.FeedCursor Next, bool Pending) -> void`
- `Next { get; init; } -> Levee.FeedCursor`
- `Pending { get; init; } -> bool`
- `Rows { get; init; } -> System.Collections.Generic.IReadOnlyList<T>!`

**`Levee.FlagAttribute`**: A flag, on or off for each partition: as the app's own flag service answers it (`IFlagSource`), else on where its plan turns it on (`PlanAttribute.Flags`) unless the platform set it otherwise for the partition (`IPlans.SetFlagAsync`). A public sealed record in Contracts, named by its argument, referenced by its type (LEVEE240): an operation behind it is `GatedAttribute`, a handler asks `IFlags.IsOnAsync`.

- `FlagAttribute(string! name) -> void`
- `Name { get; } -> string!`

**`Levee.GatedAttribute`**: An operation behind a `FlagAttribute`: where the flag is off for the partition it runs in, it's refused `LeveeErrors.FlagOff` before its handler, and a listing at that partition leaves it out. Only on an operation that runs in a partition's scope, in a Host where `Levee.Plans` or the app's `IFlagSource` answers it, which refuses to start otherwise.

- `Flag { get; } -> System.Type!`
- `GatedAttribute(System.Type! flag) -> void`

**`Levee.HandedCredential<TCredential>`**: A sealed credential opened for the call it's handed to (`ICredentialHandover`): the members selected, read by name. It prints as its connection alone, isn't written as JSON, and reads nothing once its call has ended.

- `Connection { get; } -> string!`: The connection it's kept under, `schema.table/key`: what a send made with it names (`ProviderCredential.Bearer(handed.Connection, ...)`).
- `Of(System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! member) -> string!`: A member it was handed for (`c => c.Key`): one the handover selected, present and more than whitespace.

**`Levee.HandsOutAccessAttribute`**: On an operation's input: the access words the operation hands out (a key's, a client's, words added to a client), a list of strings or one string. A third-party client calling it as an MCP tool, its token lacking one of them, is answered `403 insufficient_scope` naming the words it holds and those it lacks, where the person who connected it could consent to every one, so it asks them for those and calls again; otherwise the call goes on to the operation's own refusal (`access.beyond_issuer`). It only says so in HTTP's terms: what the caller may hand out is still the operation's to decide. A value the MCP server binds itself is never read. Property-only: `[property: HandsOutAccess]` on a positional record.

- `HandsOutAccessAttribute() -> void`

**`Levee.Holders`**: Whose held rows an operation reaches (`OperationAttribute.Holders`): its own holder's, every holder's in its scope, or, consenting, the one its input names. Shown in the catalog, and a change to it is breaking.

- `Any = 1 -> Levee.Holders`: Every holder's rows in its scope: what manages each holder's rows (an admin listing or rotating each agent's connections), sent by a caller that holds none.
- `Consent = 2 -> Levee.Holders`: A person's consent for the holder its input names (`IHeldOperation.HolderKey`), who has no browser to consent with (an agent): its caller, signed in (`ISessionPrincipal`) and holding none, begins and finishes the consent for that holder's grant alone, its tokens the holder's and opened only by the holder's calls, never anything else of the holder's. Its begin and finish share one access word, and its finish is the app's to confirm.
- `Own = 0 -> Levee.Holders`: Its holder's own rows and every unheld one; with no holder, the unheld ones alone.

**`Levee.IAcceptsInvitation`**: An accepting write (`Joins = Join.Invited`) that names the invitation it accepts, the id its email linked to: where that invitation is pending in the partition to an address the person doesn't hold, it's refused `LeveeErrors.InvitationAnotherAddress`, its message naming the address masked, so the app can say they're signed in as another account; anything else is accepted, or refused `LeveeErrors.Uninvited`, as an accept that names none is. Only who holds the id learns anything of it. A parent's invitation is accepted as one that names none.

- `Invitation { get; } -> System.Guid?`: The invitation's id, as its delivery carried it (`InvitationDelivery.Id`); null names none.

**`Levee.IAccessGrants`**: A module's grants: who may run its operations, for the access words they alone declare. Asked before the app's `IAccessPolicy`, for those words only, which reads the answer as `AccessRequest.ModuleGranted` and still decides. A singleton, as the policy is, registered by its Application's generated registration; checked as the dispatcher is first resolved: every operation declaring one of its words is handled in its own assembly, and no other grant answers that word.

- `GrantsAsync(Levee.AccessRequest! request, System.Threading.CancellationToken ct) -> System.Threading.Tasks.ValueTask<bool>`: Whether it grants `request`; false leaves the app's policy to decide it as any other.
- `Words { get; } -> System.Collections.Generic.IReadOnlyCollection<string!>!`: The access words it answers for, as the module's `[Operation(name, access)]` declare them.

**`Levee.IAccessLimitedPrincipal`**: A principal its credential limits to the access words it was issued (an API key, a registered client): the dispatcher refuses an operation whose access isn't among them (`LeveeErrors.AccessNotGranted`), whatever the policy grants, and, when it's an `IScopedPrincipal`, any scope but its own key, whole.

- `Access { get; } -> System.Collections.Generic.IReadOnlySet<string!>!`

**`Levee.IAccessPolicy`**: The app's authorization, asked once per operation before its unit of work opens. Required: without one, resolving the dispatcher fails, at the first operation. Handlers never check permissions.

- `AuthorizeAsync(Levee.AccessRequest! request, System.Threading.CancellationToken ct) -> System.Threading.Tasks.ValueTask<Levee.Error?>`
- `ListsAsync(Levee.Principal! principal, Levee.OperationDescriptor! operation, System.Threading.CancellationToken ct) -> System.Threading.Tasks.ValueTask<bool>`: Whether a listing of what `principal` may call (MCP's `tools/list`, `GET /ops`) shows `operation`: false when no scope and no input would grant it to them. A listing has neither, so it's asked by the principal and the operation alone. It only hides: a call is still `IAccessPolicy.AuthorizeAsync`'s, so an operation listed and refused, or called unlisted, answers as it always did. Unanswered, every operation is listed.

**`Levee.IAdapters<TPort>`**: The named adapters of a set (`PortAttribute.Many`), each made only when it's asked for: what a router over them takes (a launcher per workbench, by configuration), instead of locating services.

- `Get(string! name) -> TPort!`: The adapter named `name`; throws naming the others when there's none.
- `Names { get; } -> System.Collections.Generic.IReadOnlyCollection<string!>!`

**`Levee.IAddressHolders`**: Who holds an address confirmed on their account: Levee.Identity's accounts, for the platform's own caller alone, never an address only vouched for. Answered where the Host activates sign-in's Host side (`o.Identity` in `AddLeveeHost`), refused at its call in a process that doesn't; on another provider, that provider's own directory is it.

- `HolderAsync(string! address, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<string?>!`: The subject of the one account holding `address` confirmed (an email, or a phone number of `+` and digits, compared as sign-in keeps it); null where none does, it's only vouched for, or it's no address. From the handler of an internal platform operation (`Platform = true, Internal = true`) sent by the system, staff or the platform's client, never in a `[Cached]` read.

**`Levee.IAdmission`**: An app's check that needs the operation's own transaction (a membership row, a lease), run after the unit of work opens and before the handler. Registered as scoped; every one is asked, in registration order.

- `AdmitAsync(Levee.IOperation! operation, Levee.OperationContext! context, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Error?>!`
- `ListsAsync(System.Collections.Generic.IReadOnlyList<Levee.OperationDescriptor!>! operations, Levee.ListingContext! context, System.Threading.CancellationToken ct) -> System.Threading.Tasks.ValueTask<System.Collections.Generic.IEnumerable<Levee.OperationDescriptor!>!>`: Which of `operations` a listing of what the caller may call (MCP's `tools/list`, `GET /ops`) still shows, once the access policy has listed them: the ones this admission wouldn't refuse whatever the input. Asked once per listing, with every operation together, in a read-only unit of work of its own at the caller's own scope (`ListingContext.Scope`). It only hides: what it answers beyond `operations` is ignored, and a call is still `IAdmission.AdmitAsync`'s. Unanswered, every operation is listed.

**`Levee.IAggregateHistory`**: Who changed an aggregate, and when, read from the audit: every committed write records the roots its saves wrote. Read in the operation's own transaction and scope, so a tenant reads only its own history.

- `OfAsync<TId>(TId id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.AggregateChange!>!>!`

**`Levee.IAggregateRoot`**: An aggregate's root: the only thing a repository loads or saves, and changed only through its own methods (LEVEE007).

**`Levee.IApiKeys`**: The API keys issued in the operation's scope: Levee's one table, each key bound to the full scope key it was issued in (mode and all), limited to the access words it was issued, its secret kept as a SHA-256 hash and answered once. Issued and revoked in the scope's own write, so they're held to the access policy like any write; resolved by the scheme the Host reads them with (`o.ApiKeys()` in `AddLeveeHost`) into the app's `[SignedIn(Caller.Client)]` principal.

- `IssueAsync(Levee.CredentialTarget! target, System.Guid id, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.DateTimeOffset? expiresAt, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.IssuedApiKey!>>!`: Issues a key at `target`, a scope key whole or a holder in one, as `IApiKeys.IssueAsync` limits one: from a platform write (`Platform = true`), the platform's own back office answered the key. A parent is no key's target (`LeveeErrors.InvalidInput`); a caller bound to a scope key is refused `LeveeErrors.AccessBeyondIssuer`.
- `IssueAsync(System.Guid id, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.DateTimeOffset? expiresAt, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.IssuedApiKey!>>!`: Issues a key in the operation's scope, limited to `access` (operations' access words), its id `id`, so a repeat of the write conflicts rather than issuing a second key. From a scope's write. Refused with `LeveeErrors.AccessUnknown` for a word no operation declares and `LeveeErrors.AccessBeyondIssuer` for one its caller doesn't hold (a member, by what its roles here grant; a key or a client, by its own access). A caller Levee knows no limit of (the platform's own, an operator) issues what the policy let it issue.
- `IssueForAsync(System.Guid id, string! holder, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.DateTimeOffset? expiresAt, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.IssuedApiKey!>>!`: Issues a key for `holder` (a source, an agent: `agent:42`, opaque to Levee), whose caller is then that holder in the operation's scope (`IHeldPrincipal`), as `IApiKeys.IssueAsync` issues and limits one otherwise. Only an operation reaching every holder (`Holders.Any`) or a call holding `holder` itself issues one, any other refused with `LeveeErrors.HolderElsewhere`.
- `ListAsync(Levee.CredentialTarget! target, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.ApiKey!>!>!`: The keys at `target`, exactly (a scope key's own, or one holder's there), never their secret: from a platform operation, never a [Cached] one.
- `ListAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.ApiKey!>!>!`: The scope's keys within the call's reach, as revoking holds it, never their secret or its hash. From an operation in the scope, never a [Cached] one.
- `RevokeAsync(Levee.CredentialTarget! target, System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Revokes the key `id` at `target`, exactly: from a platform write. False where there's no such key unrevoked.
- `RevokeAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Revokes the scope's key `id` at once: false when the scope has no such key unrevoked within the call's reach (a held call, its own holder's keys; an unheld one, the keys issued for no holder; every holder's, any). From a scope's write.

**`Levee.IBilledSends`**: Every send of a billed vendor action (`[ProviderAction(..., Billed = true)]`), as Levee.Http recorded it: each one committed before anything of it left, in a transaction of its own, so neither its operation's rollback nor a crash mid-send loses it. Read in the operation's own transaction and scope, so a tenant reads only its own sends.

- `ListAsync(System.DateTimeOffset from, System.DateTimeOffset to, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.BilledSend!>!>!`: The billed sends recorded from `from` up to `to`, oldest first.

**`Levee.ICallerAccount`**: The calling person's own account, ended in their own write: Levee.Identity's, answered where the Host activates its Host side, refused at its call in a process that doesn't.

- `EndAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Ends the account of the person sending the operation, in its own transaction, from its handler: their memberships of every partition and parent removed, their sign-in ended from the commit on, and the rest of the account erased after it. Only the person themselves, their own token validated by Levee and sending the write themselves; anyone else is refused with `LeveeErrors.AccountPersonOnly`. Leaving a partition or an organization with no holder of the top role (a partition this write ends aside) fails the operation with `LeveeErrors.LastOwner`, everything rolled back. A write it sends after is refused.
- `JudgeAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Refuses, changing nothing and holding no lock, everything `ICallerAccount.EndAsync` would refuse of who sends the operation and how the deployment stands: outside a handler or a write, anyone but the person themselves (`LeveeErrors.AccountPersonOnly`), a process without the identity provider's side, a schema, grants or sign-in store from before. Awaited first in the handler, so nothing no rollback reaches (a vendor's act) is done for a call the ending refuses. A refusal fails the operation as the ending's would, caught or not. It doesn't promise the ending: what only ending judges comes after it (`LeveeErrors.LastOwner`, `LeveeErrors.Contention`, the tenant's own refusals, the provider's proof that it reaches the app's database, and the account being there at all).

**`Levee.ICallerAddresses`**: The calling person's verified addresses, typed, from what the Host signs people in with (Levee.Identity's accounts, another provider's token, a test's book): asked from a handler, for the person sending it, never anyone named.

- `MineAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.VerifiedAddress!>!>!`: The verified addresses of the person sending the operation, each once (confirmed over vouched): from its handler, sent by a person (`IMemberPrincipal`), never in a `[Cached]` read or one sent from inside one, since what verifies an address commits in no partition a kept answer is dropped by.

**`Levee.IChangeSignals`**: Change notifications, the store's own: raised inside an operation and delivered when it commits, never if it rolls back; watched by a subscription in the scope it was opened in. A subscription that pushes what changed reads it again through the signal, so a signal carries a kind and a key, never a row. The listening connection is Levee's: an app opens none of its own (LEVEE018).

- `RaiseAsync(string! kind, string? key, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Raises `kind` in the operation's own scope, delivered when it commits. An unscoped operation's is heard only by unscoped watchers; a platform operation has no scope of its own, so it names one with the other overload.
- `RaiseAsync(string! kind, string? key, string! scope, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: As `IChangeSignals.RaiseAsync`, into `scope`: a platform operation's, changing one scope's rows.
- `WatchAsync(string! kind, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IAsyncEnumerable<Levee.ChangeSignal!>!>!`: The signals of `kind` in the subscription's own scope (every scope's, for a platform subscription), as they commit: called from a subscription's handler, scoped by what the dispatcher authorized it for. It returns once Levee is listening, so watch, then read what's there, then follow the signals, and nothing that commits between is missed. A signal whose `ChangeSignal.Key` is null means anything of the kind may have changed (the listening connection dropped and came back, say): read again.

**`Levee.IConsents`**: The third-party clients a person signed in has let act for them (Levee.Identity's consents): each held to one of their partitions and the access words they consented to. Listed and revoked by the person's own operations, unscoped; a revoked consent's tokens are refused at once, its refresh tokens with them.

- `MineAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.Consent!>!>!`: The calling person's consents, newest first. From their unscoped read, never a [Cached] one.
- `RevokeAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Revokes the calling person's consent `id`, and every token issued under it, at once: false when they hold no such consent. From their unscoped write; it's the identity store's, so it holds whether or not the write commits.

**`Levee.ICredentialHandover`**: Hands a sealed credential to an adapter marked `AdapterAttribute.TakesCredentials`, for what isn't an HTTP send (a CLI's environment, a socket's handshake): opened for the call it's handed to alone, the members it selects judged first, told to `ICredentialOpenings` as that adapter's, and ended as that call returns. The adapter is trusted with what it's handed, as a provider's handlers are with what's on the wire; nothing else of the app's is handed it (LEVEE152, LEVEE153). A credential that doesn't open answers `provider.credential_unreadable`, one whose key the ring can't reach `provider.credential_unavailable`, the call never made.

- `OpenAsync<TCredential, T>(object! adapter, Levee.Sealed<TCredential!>! credential, System.Collections.Generic.IReadOnlyList<System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>!>! members, System.Func<Levee.HandedCredential<TCredential!>!, System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<T>>!>! use, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<T>>!`
- `OpenAsync<TRoot, TCredential, T>(object! adapter, System.Guid key, System.Linq.Expressions.Expression<System.Func<TRoot!, Levee.Sealed<TCredential!>?>!>! column, System.Collections.Generic.IReadOnlyList<System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>!>! members, System.Func<Levee.HandedCredential<TCredential!>!, System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<T>>!>! use, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<T>>!`

**`Levee.ICredentialOpenings`**: Told of every sealed credential Levee opens or tries to (at a send, and as a vendor's delivery is accepted), after it's judged, and never awaited by what opened it: every hook in turn, in one DI scope per opening, within `LeveeOptions.CredentialOpeningTimeout` together. A hook that throws or overruns is logged, and the send stands; an opening told as a process stops may be lost.

- `OpenedAsync(Levee.CredentialOpening! opening, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`

**`Levee.IDelegatePrincipal`**: A third-party client acting for a member who consented to it: the member's subject, held to the one partition they chose (`IScopedPrincipal.ScopeKey`) and the access words they consented to (`IAccessLimitedPrincipal.Access`), and still to their membership there. `IDelegatePrincipal.Client` is the client's id, which the audit keeps beside the member.

- `Client { get; } -> string!`

**`Levee.IDiscardedAs<TDiscard>`**: The operation a job of this one sends, once, when Levee ends the job without its success: its attempts spent on a transient failure, a refusal that won't pass, or its deadline (`JobOptions.Deadline`). Declared on the job's operation, which writes; `TDiscard` is an internal write in the same scope kind (LEVEE123), made here from what the job's input says and how it ended, and sent as the job's caller in the job's scope.

- `Discarded(Levee.JobDiscarded! discarded) -> TDiscard`: The write that records the end, from this input and `discarded`: what it was, never a message.

**`Levee.IEventDrain`**: Where product events go: an object store, a vendor's API, a file. Delivered in batches, at least once: a batch that throws is delivered again, so a receiver dedupes on `ProductEvent.EventId`, or keys what it writes by the batch's `EventBatch.Id`. Not in commit order (see docs/events.md): an aggregate's own events are ordered by their versions. Its committed and observed batches are delivered independently, so it may be called for both at once. Levee knows nothing downstream (funnels, identity, consent): a drain only carries the facts.

- `DeliverAsync(Levee.EventBatch! batch, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`

**`Levee.IExternalEffects`**: An effect outside the platform done once per key the app decides on (a message over SMTP, an SDK's own call): a marker commits before it acts, in a transaction of its own, so a run after a crash, a rollback or a lost answer finds it and acts again only once a read says it never landed. `IExternalEffects.OnceAsync` from the handler of an operation declaring `Effects.External`; `IExternalEffects.PendingAsync` and `IExternalEffects.SettleAsync` are an operator's, from a `OperationAttribute.Platform` operation.

- `OnceAsync(string! effect, string! key, System.Func<System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!>! act, System.Func<System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<Levee.Landing<Levee.Unit>!>>!>? landed, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Runs `act` once for `key`: a marker of `effect` under the key commits before it runs, and ends landed once it succeeds. A run that finds the marker landed answers success and runs nothing; one that finds it in flight (another run holds it) answers `LeveeErrors.EffectInFlight`; one that finds an earlier run may have acted runs `landed`, acting again only when it answers `Landing.Absent`, and answers `LeveeErrors.EffectMayHaveActed` when it answers `Landing.Unknown` or there's none. A failure `act` answers leaves the marker pending, as it may have acted. `act` runs under a token cancelled at its lease, five minutes.
- `PendingAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.PendingEffect!>!>!`: Every marker still pending, every scope's, oldest first: from a platform operation.
- `SettleAsync(System.Guid marker, bool landed, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Settles a pending marker no run holds, as the operator found it at the vendor: landed, so the next run does nothing, or not, so it acts. Written in the operation's own transaction, from a platform operation declaring `Effects.Write`: audited, and rolled back with it. False when no pending marker free of a run has that id.

**`Levee.IFlagSource`**: The app's own flag service (Microsoft.FeatureManagement, OpenFeature, its own) answering whether a `FlagAttribute` is on for a partition. What it answers is the flag's answer everywhere: an operation `GatedAttribute` behind it is refused or admitted and listed by it, and `IFlags.IsOnAsync` reads it. Null leaves the flag to `Levee.Plans` where the app composes it (the platform's setting for the partition, else its plan's `PlanAttribute.Flags`), and off where it doesn't; one that throws fails the call or the listing that asked, never falls back. Registered where the app's composition registers its admissions, so every process that dispatches has it, and asked as a check is: it decides, and sends, writes or calls nothing for the call.

- `IsOnAsync(string! flag, string! partition, System.Threading.CancellationToken ct) -> System.Threading.Tasks.ValueTask<bool?>`: Whether `flag`, the name its `FlagAttribute` declares (`exports.csv`), is on for `partition`, the partition the call or the listing is in (its scope key before the first `:`, so every subscope's); null where it's not this source's to say.

**`Levee.IFlags`**: Whether a `FlagAttribute` is on for the operation's partition, as a `GatedAttribute` gate reads it: the app's `IFlagSource` where it answers, else `Levee.Plans`. Read from an operation in a partition, its handler or one of its admissions.

- `IsOnAsync<TFlag>(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`

**`Levee.IFlush`**: Sends the operation's pending writes to the store inside its open transaction, so a query or a set-based statement after them sees them, and a handler answering what the save writes (a root's new version) reads it. It never commits: the dispatcher commits once, and outside an operation this refuses. What a handler or an adapter calls instead of saving. A flush that fails fails the operation, however it's caught: every later flush, and the commit, throws the same failure, so nothing the operation wrote commits.

- `FlushAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`

**`Levee.IGuestPrincipal`**: A guest signed in by the identity provider before it verified who it is: held to a partition of its own, its subject (`IScopedPrincipal.ScopeKey`). The dispatcher refuses it any other partition and every scope at once (`LeveeErrors.GuestElsewhere`), whatever the access policy grants; verifying moves what it made to a member.

**`Levee.IHeldOperation`**: The platform's own operation acting for one holder inside its partition's scope (`WorkScope.Holder`), which its input names: sent by the platform alone (a `SystemPrincipal`, or a job it enqueued), any other caller refused `LeveeErrors.HolderElsewhere`, so it's declared `Internal = true` (LEVEE215). A client's call takes its holder from its caller (`IHeldPrincipal`), never its input; a person's consent for a holder (`Holders.Consent`) names the holder it acts for, which it doesn't hold.

- `HolderKey { get; } -> string?`: The holder, compared exactly as the database's holder column reads as text. Null or empty names none, whoever sends it: the call runs as its caller holds (an operation that names a holder only where it has one runs unheld elsewhere). A blank one is refused, and so is a consent (`Holders.Consent`) naming none.

**`Levee.IHeldPrincipal`**: A principal that is one holder inside its scope (an app's agent, a source), by its credentials: an `IScopedPrincipal` too, it runs only in its own scope's key, or in no one's, and there the database shows it its own held rows and every unheld one, never a sibling holder's (`WorkScope.Holder`). Never across every scope, at a parent's level, or in an operation reaching every holder (`Holders.Any`), whatever the policy grants.

- `Holder { get; } -> string!`: The holder, opaque to Levee (`agent:42`), compared exactly with the holder column's text; blank holds none.

**`Levee.IInboundDeliveries`**: A vendor's deliveries as Levee's inbox keeps them, read and replayed from an operation's handler, in its own transaction and scope: a tenant sees and replays only its own; the platform every scope's.

- `ListAsync(string! source, System.DateTimeOffset since, int take, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.InboundDeliveryView!>!>!`: The deliveries of `source` last received since `since`, oldest first, at most `take`.
- `ReplayAsync(System.Guid delivery, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.InboundReplay>!`: Processes a delivery that failed, was refused or was rejected again, from the handler of an operation that writes: a new budget of attempts, and what its writes committed and what it decided kept, so it resumes where it was.

**`Levee.IInboundFilter<TRecord>`**: A webhook source's check of a verified delivery before the inbox keeps it, implemented beside `IInboundSource`: a vendor whose webhooks are account-wide sends what isn't the app's too, and a delivery it declines is answered 2xx and keeps nothing, no row, no dedupe marker and no job. Bounded by `InboundOptions.FilterTimeout`; a check that doesn't decide in time, throws, or whose read fails keeps the delivery, as one without a filter would.

- `KeepsAsync(TRecord! record, Levee.InboundArrival! arrival, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Whether the inbox keeps this delivery, verified and read as `TRecord`: false declines it. What it reads it reads through `InboundArrival.ReadAsync` as the connection; nothing it runs writes, enqueues or sends to a vendor.

**`Levee.IInboundHook<TRecord>`**: What a vendor's delivery does in the platform, whichever way it came in: a webhook's source (`IInboundSource`) is one. A vendor with no webhook implements this alone, its connections polled (`InboundOptions.PollFrom`).

- `DeliverAsync(TRecord! record, Levee.InboundDelivery! delivery, Levee.InboundSender! send, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: What the delivery does in the platform, sent through `send` as its connection: run again until it succeeds, refuses, or its attempts are spent, so each write is a named step answered what it committed. A refusal ends the delivery, kept and replayable; a failure that may pass (`Error.Transient`) tries it again later.

**`Levee.IInboundPoll<TRecord>`**: A vendor's connection read on a schedule into the inbox its webhook feeds, as a backstop for a delivery the webhook dropped, or as the only way in for a vendor with none: each connection's events since its cursor, read as the connection, kept under the event keys a webhook's deliveries are (so what both bring is one delivery), and processed by the source's hook.

- `PollAsync(Levee.InboundPoll! poll, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.InboundPage<TRecord!>!>>!`: The connection's events since `InboundPoll.Cursor`, read through `InboundPoll.ReadAsync`, and the cursor the next poll starts from. A refusal (`Error.Transient` false: a credential the vendor refused, its Forbidden) backs the connection off; a failure that may pass is polled again next time. The page's events are kept all together with the cursor it names, or none are and the cursor stays.

**`Levee.IInboundSocket`**: A vendor's push socket (Slack's Socket Mode, Discord's gateway), held open by one node at a time for its source's term (`InboundOptions.HeldBy`): the app's port derives it, marked `[Port(RunsLong = true)]`, and its adapter connects, frames the vendor's envelopes into the inbox through `InboundSocket.AcceptAsync`, and reconnects until its token ends. Levee runs it as a long step, its credential through `ICredentialHandover`.

- `HoldAsync(Levee.InboundSocket! socket, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Holds the vendor's socket for `InboundSocket.Connection` until `ct` ends (its term's end, a holder taking over, its run cancelled): connected with the connection's credential, opened in this adapter's own call, each envelope handed to `InboundSocket.AcceptAsync`, reconnecting when the vendor ends the socket.

**`Levee.IInboundSource<TRecord>`**: A vendor's deliveries to the platform (an inbound text, a payment's event), declared once in a Projection: how one is verified, which event it is, and what it sends through the pipeline. Levee keeps each verified delivery before the vendor is answered, then processes it as the connection it came for, through `IInboundHook.DeliverAsync`, at least once.

- `EventId(Levee.InboundEnvelope! envelope) -> string?`: The vendor's id for the event, read from what its signature covers (a signed header, a member of the raw body), never the bound record: a delivery whose payload doesn't bind still has one. Null when there's none, which keeps the delivery unprocessed, unless the source identifies deliveries by their body (`InboundOptions.IdentifyByBody`).
- `Verify(Levee.InboundEnvelope! envelope, Levee.InboundMaterial! material, System.DateTimeOffset now) -> bool`: Whether the vendor signed `envelope` with the connection's `material`: a secret's signature compared in constant time, every key tried, its timestamp's skew bounded where the vendor signs one (`InboundSignatures`). Where accounts share material, also whether the account the envelope names is the connection's.

**`Levee.IInvitations`**: Invitations to the operation's partition, by address: Levee's one table, each naming an address (an email, a phone number) and the roles it grants, until it's accepted, declined, revoked or expires. Accepting is the invitee's own write, declared `Joins = Join.Invited`, by a person one of whose verified addresses it names (`IVerifiedAddresses`); who holds an address is never looked up as it's invited, so inviting one no one holds reads the same.

- `DeclineAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Declines the invitation `id` to one of the calling person's verified addresses: from an unscoped write a member sends. False when none of theirs is pending by that id.
- `InviteAsync(string! address, System.Collections.Generic.IReadOnlyCollection<Levee.MembershipRole!>! roles, System.DateTimeOffset expiresAt, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Invitation!>>!`: Invites `address` to the operation's partition holding `roles` (duplicates collapsed, at least one) until `expiresAt`: from a partition's write, or to the parent from a member's write at its level. An address already invited and not yet answered is invited again, the same invitation refreshed with these roles. Refused with `LeveeErrors.InvalidInput` for an address that's no email or phone number, and `LeveeErrors.AccessBeyondIssuer` for a role granting what its caller doesn't hold (a member, by what its roles here grant together; a credential, by its access; one bound to a scope key, at all). With a delivery declared, its operation is enqueued with it, as the platform (`InvitationSender.Subject`), its inviter named in its input.
- `InviteAsync(string! parent, string! address, System.Collections.Generic.IReadOnlyCollection<Levee.MembershipRole!>! roles, System.DateTimeOffset expiresAt, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Invitation!>>!`: Invites `address` to `parent` holding `roles` until `expiresAt`: from a platform write, never one sent from inside another operation, refused as `IInvitations.InviteAsync` refuses. A parent with no member yet is invited its first owner this way, by address, holding the top role: accepting it (`Joins = Join.Invited` at the parent's level) makes them its owner. Delivered through `DeliverToParents`, its inviter the platform's caller.
- `ListAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.Invitation!>!>!`: The partition's invitations, each with its state, from an operation in the partition, never a [Cached] one; at a parent's level the parent's, from a member's operation there.
- `ListAsync(string! parent, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.Invitation!>!>!`: `parent`'s invitations, each with its state: from a platform operation (`Platform = true`), read or write, whoever the access policy lets send it (staff, the platform's client, the system).
- `MineAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.PendingInvitation!>!>!`: The invitations pending for the calling person's verified addresses, across every partition and parent, each with its `PendingInvitation.Level`: from an unscoped read a member (`IMemberPrincipal`) sends, never a [Cached] one.
- `RevokeAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Revokes the partition's invitation `id`, or at a parent's level the parent's: false when it has none of that id still pending. From a write there.
- `RevokeAsync(string! parent, System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Revokes `parent`'s invitation `id`: false when it has none of that id still pending. From a platform write, never one sent from inside another operation.

**`Levee.IJobPrincipals`**: Who a job runs as: given the `JobPrincipal` stored with it (whoever enqueued it), the app's own principal, looked up as it is now. Without one, jobs run as the `JobPrincipal` itself.

- `RestoreAsync(Levee.JobPrincipal! job, System.Threading.CancellationToken ct) -> System.Threading.Tasks.ValueTask<Levee.Principal!>`

**`Levee.IJobs`**: Runs an operation later, as a job. Only from the handler of an operation that declares `Effects.Write`: the enqueue is authorized as the current caller, the job is inserted in the current transaction (it commits or rolls back with it), and it runs through the pipeline as a `JobPrincipal` for that caller. Jobs run at least once, so an operation whose repeat isn't safe (`Idempotency.None`) is refused, and so is one carrying a `SecretAttribute` input, at any depth, unless jobs seal their inputs (`AddLeveeJobs(sealSecrets: true)`).

- `CancelAsync(long jobId, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.JobCancelled>!`: Cancels the job or process `jobId` names (an `Enqueued.JobId`), with the write that's running: only from that write's handler, and only once it commits; a write that rolls back cancels nothing. Held to the jobs of the write's own scope, as each was authorized when it was enqueued or started; the platform's write reaches any, and is the only one that reaches a job of no one's scope or of the platform's. A job of another scope's answers as one that doesn't exist. A run holding a write of its own open (a job whose operation declares a discard, for its whole run; a process, for each write it sends) is cancelled once that write ends: the cancel waits for it.
- `EnqueueAsync(Levee.IOperation! operation, Levee.JobOptions? options, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Enqueued>>!`
- `StartAsync<TInput>(TInput input, Levee.JobOptions? options, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Enqueued>!`

**`Levee.IMemberPrincipal`**: A person signed in through the identity provider, whose scopes are their memberships: who belongs where is the scope's (`IMemberships`), never a claim the token carries. A partition's operation runs only for a member of that partition one of whose roles grants its access (`LeveeOptions.Membership`), which the database holds as the unit of work opens; the scope is the input's (`IScopedOperation`), as for any caller.

**`Levee.IMemberships`**: Who belongs to the operation's partition, or at a parent's level to its parent, with which roles: Levee's tables, read by the dispatcher and by row-level security, so a partition's operation admits only its members, its parent's included, with no admission of the app's. Changed in the operation's own transaction, so a membership commits or rolls back with the write that grants it.

- `EndAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Ends the operation's partition, a tenant closed (an account of one person's own): every member removed, the top role's last holder included, with Levee's other rows of it in every scope of it (its tenant roles, its route claims, its connections' grants, and each installed module's), from the partition's own write declaring it (`EndsPartition = true`), at its key alone, by a caller bound to no subscope and holding no holder, never one sent from inside another operation. The app's rows of it, in every table held to a scope, go in the same write: removed by its handler, or kept or removed as its migrations declare (`KeepAfterEnding`, `RemoveAtEnding`); one left undeclared fails the write. Refused with `LeveeErrors.PartitionHeld`, changing nothing, while the partition is under a parent. From its commit nothing in it is read or written (`LeveeErrors.PartitionEnded`), and its key never comes back.
- `EndParentAsync(string! parent, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Ends `parent`, an organization wound down: every member removed, the top role's last holder included, every client registered at it revoked and (Levee.Invitations installed) every pending invitation to it revoked, at once, from a platform write (`Platform = true`), never one sent from inside another operation. The app retires its own rows of it in the same write, so both commit or neither does. Refused with `LeveeErrors.ParentHeld`, changing nothing, while a partition under it would be left with no holder of the top role (its only ones the parent's), or a credential receipt for a client at it is still open. It ends what's there once: a later founding, owner's grant, invitation or client makes the parent again.
- `FoundParentAsync(string! parent, string! subject, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Makes `subject` the first member of `parent` (an organization), as the top role: from the platform's write that makes the parent's row (`Platform = true`), so its first owner commits with it. A parent with a member already fails the operation with `LeveeErrors.Taken`; a caller whose credential doesn't hold every word the top role grants, or is bound to a scope key, fails it with `LeveeErrors.AccessBeyondIssuer`, as a grant of that role does.
- `GrantAsync(string! parent, string! subject, System.Collections.Generic.IReadOnlyCollection<Levee.MembershipRole!>! roles, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Makes `subject` a member of `parent` holding `roles`, or replaces the roles they hold with them, the whole set, as `IMemberships.GrantAsync` does: from a platform write, never one sent from inside another operation. Leaving the parent with no holder of the top role, its last one's taken away included, fails the operation with `LeveeErrors.LastOwner`; a parent with none may be granted its top role. Refused with `LeveeErrors.AccessBeyondIssuer` for a role granting what the caller's credential doesn't hold.
- `GrantAsync(string! subject, System.Collections.Generic.IReadOnlyCollection<Levee.MembershipRole!>! roles, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Makes `subject` a member of the operation's partition holding `roles`, or replaces the roles they hold with them, the whole set (duplicates collapsed; none refused: revoking is how a member holds none): from a partition's write, or at a parent's level from a member's write there, of the parent. Leaving no holder of the top role fails the operation with `LeveeErrors.LastOwner`: in a partition, none of its own and none through its parent.
- `ListAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.PartitionMember!>!>!`: The partition's own members, each with their roles, from any operation in a partition (its parent's members aren't listed: they're the parent's); at a parent's level, the parent's, from a member's operation there.
- `ListAsync(string! parent, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.PartitionMember!>!>!`: `parent`'s members, each with their roles: from a platform operation (`Platform = true`), read or write, whoever the access policy lets send it (staff, the platform's client, the system).
- `MineAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.Membership!>!>!`: The calling member's own partitions and parents, each with their roles and its `Membership.Level`: from an unscoped read a member (`IMemberPrincipal`) sends, before it's in any partition (a workspace switcher). Never another subject's; a partition reached through a parent is the parent's, listed once.
- `ParentsAsync(string? after, int limit, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.ParentsPage!>!`: The membership directory: every parent with a member, a partition under it, or (Levee.Invitations composed) a pending, unexpired invitation, in the order of their keys past `after` (none: from the first), at most `limit` (1 to `ParentsPage.Most`) of them: from a platform operation (`Platform = true`), never kept. Levee's own alone: a parent with only a registered client, or an organization only the app's tables hold, isn't one, and what the app keeps of an organization (its name, its plan) is the app's to read beside it.
- `RevokeAsync(string! parent, string! subject, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Removes `subject` from `parent`: from a platform write, never one sent from inside another operation. False when they weren't a member; removing the last holder of the top role fails the operation with `LeveeErrors.LastOwner`.
- `RevokeAsync(string! subject, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Removes `subject` from the operation's partition, or at a parent's level from the parent: from a write there. False when they weren't a member; removing the last holder of the top role fails the operation with `LeveeErrors.LastOwner`.

**`Levee.IOperation`**

**`Levee.IOperationHandler<TOperation, TResult>`**

- `HandleAsync(TOperation operation, Levee.OperationContext! context, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`

**`Levee.IOperationOutcome`**: Told how every dispatched operation ended, after its unit of work committed or rolled back, in a DI scope of its own: so what it keeps of a refusal isn't rolled back with it. To keep something, it dispatches an operation of its own.

- `RecordAsync(Levee.OperationOutcome! outcome, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`

**`Levee.IOperation<TResult>`**: A capability of the platform. Declared with `OperationAttribute`; handled by exactly one handler.

**`Levee.IPageQueued<TCursor>`**: What a page of a walk answers (`ProcessContext.EachPageAsync`): how many jobs it queued, the cursor past its last root, and whether it was the last page. The page operation's result, a record of the app's, implements it with its own members (`record EstimatesQueued(int Queued, Guid Next, bool Done) : IPageQueued<Guid>`).

- `Done { get; } -> bool`: Whether this was the last page: one that read fewer roots than it asked for.
- `Next { get; } -> TCursor`: The cursor past the page's last root, which the next page reads from.
- `Queued { get; } -> int`: How many jobs the page enqueued: a duplicate `Unique` skipped isn't one.

**`Levee.IParentDelegatePrincipal`**: A third-party client acting for a member who consented to it at a parent (an organization): the member's subject, in every partition under `IParentDelegatePrincipal.ParentKey` and at its own level, held on every call, in that call's own unit of work, to their membership of that parent as it is then (a membership of the partition's own never stands in for it), to the partition's parent as it is then, to their roles there and to the access words they consented to (`IAccessLimitedPrincipal.Access`). Not an `IScopedPrincipal`: it names the partition in each call's input; not an `IParentScopedPrincipal`: it reads nothing by its credential alone. `IParentDelegatePrincipal.Client` is the client's id, which the audit keeps beside the member.

- `Client { get; } -> string!`
- `ParentKey { get; } -> string!`: The parent the member consented at, as the database's parent column reads as text (an organization's id).

**`Levee.IParentScopedOperation`**: An operation at a parent's level (`Level = ScopeLevel.Parent`) that names its parent (an organization): sent by a member of that parent (`IMemberPrincipal`), whose membership there the database pins as its unit of work opens, or by a caller held to that parent (`IParentScopedPrincipal`), a read only. A member's write at a parent's level writes its own rows (`EnableScopeParentWrites`) and its memberships and invitations (`IMemberships`, `IInvitations`), held to their roles there, and nothing kept under a scope's key (LEVEE124).

- `ParentKey { get; } -> string!`: The parent, as the database's parent column reads as text (an organization's id). Never null or blank.

**`Levee.IParentScopedPrincipal`**: A principal held to a parent by its credentials (a webhook authenticated for an organization's vendor connection): it may run an operation in a partition under that parent, which the database holds as the unit of work opens, refusing any other partition with `LeveeErrors.ParentElsewhere` before anything is read; and a read at the parent's level (`ScopeLevel.Parent`). It never runs across every scope, enqueues a job, starts a process or opens a subscription.

- `ParentKey { get; } -> string!`: The parent, as the database's parent column reads as text (an organization's id).

**`Levee.IPartitionClaims`**: Keys claimed across a parent's partitions, by work its caller hands one of them (`IParentScopedPrincipal`): an event's, so a delivery is written once whichever partition it's routed to, and a route's, so a conversation stays where it began. Claimed in the write's own transaction, so a claim commits or rolls back with what it guards.

- `ClaimAsync(Levee.ClaimKind kind, string! key, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.PartitionClaim!>!`: Claims `key` under the transaction's parent for its partition, in the write's own transaction: the partition's mapping row is held from the unit's pin to its commit, so a move waits for it. Only from the handler of a write a caller held to a parent sends, in a partition under that parent.
- `FindAsync(string! key, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<string?>!`: The partition holding `key`'s route claim under the caller's parent; null when none does. Only from a parent-level read.

**`Levee.IPlans`**: What the platform decided for a partition (its plan, its flags, its settings), kept by `Levee.Plans`, which the app composes by referencing it: read by the partition's operations in their own transaction, written by a platform write alone, Postgres refusing any other. Each call holds to its place, throwing otherwise.

- `IsOnAsync<TFlag>(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`
- `PlanAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<string?>!`: The operation's partition's plan, as its `PlanAttribute` names it: the one the platform set, else the `PlanAttribute.Default`; null where no plan is declared. From an operation in a partition.
- `SetFlagAsync(string! partition, string! flag, bool? on, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Turns `flag` on or off for `partition` whatever its plan says, or back to its plan's with null: from a platform write's handler. One no `FlagAttribute` declares is `LeveeErrors.InvalidInput`. Where the app's `IFlagSource` answers the flag, its answer stands: this holds where it answers null.
- `SetPlanAsync(string! partition, string! plan, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Puts `partition` on `plan` from a platform write's handler, committing with it; one no `PlanAttribute` declares is `LeveeErrors.InvalidInput`. Set after the partition is founded: a founding write takes a partition with none of the platform's rows.
- `SetSettingsAsync<TSettings>(string! partition, TSettings settings, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`
- `SettingsAsync<TSettings>(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<TSettings>!`

**`Levee.IProcess<TInput>`**: A process: long-running work an operation starts (an agent's turn that runs for minutes, a backfill between pauses), run as a job, outside any transaction. It reaches the app only by sending operations, as the caller that started it and in the scope it was started in, so each one commits on its own and nothing is held open while it waits. A run that's retried or snoozed starts again from the top, and resumes where it was through its steps (`ProcessContext.StepAsync`): each one done is answered from its record, not done again. Implemented in Application, its I/O through ports; started with `IJobs.StartAsync`.

- `RunAsync(TInput input, Levee.ProcessContext! context, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`

**`Levee.IReadVersionedOperation<TId>`**: A write derived from a root it only read (a summary, a recompute), held to the version it read that root at: the root (`IReadVersionedOperation.ReadRootId`) loaded at any other version refuses the call `LeveeErrors.Stale` before its handler acts on it, and as the call commits, after its last save, the root is locked for share and its version compared again: moved, gone, or not the operation's scope's, the call is refused `LeveeErrors.Stale` and nothing it wrote commits. So an older, slower recompute never lands over a newer one. A write of that root in the same call moves its version, so it's refused too: an edit is an `IVersionedOperation`, which one operation may be as well. `TId` keys one root, as an `IVersionedOperation`'s does; implemented explicitly, on an operation that writes (LEVEE114).

- `ReadInputs { get; } -> string?`: The fingerprint of the root's inputs as it was read (the adapter's `InputsOfAsync`, over the members its model names with `HasInputs`), or null: set, a root moved since `IReadVersionedOperation.ReadVersion` holds the write only if those inputs moved, so a write of the root that changes nothing it was derived from (a rename) doesn't make it stale.
- `ReadRootId { get; } -> TId`: The id of the one root the write was derived from.
- `ReadVersion { get; } -> uint`: The root's version as it was read: its `Version`.

**`Levee.IRegisteredClients`**: The OAuth clients registered in the operation's scope, or at the parent's level a member's write runs at: Levee's one table, each bound to the full scope key it was issued in (mode and all) or to that parent, limited to the access words it was issued, its secret kept as a SHA-256 hash and answered once. Issued and revoked in that write; the Host's identity provider takes a client's token request against its row, and every token it was issued against it as it's used, so a client revoked stops at once.

- `ChangeAccessAsync(Levee.CredentialTarget! target, System.Guid id, System.Collections.Generic.IReadOnlyCollection<string!>! add, System.Collections.Generic.IReadOnlyCollection<string!>! remove, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<bool>>!`: As `IRegisteredClients.ChangeAccessAsync`, for the client `id` at `target`, exactly: from a platform write.
- `ChangeAccessAsync(System.Guid id, System.Collections.Generic.IReadOnlyCollection<string!>! add, System.Collections.Generic.IReadOnlyCollection<string!>! remove, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<bool>>!`: Changes the access words of the scope's client `id`, its secret unchanged: `add` joins what it holds and `remove` leaves it, so two changes at once never undo each other. Only added words are held to the caller, as `IRegisteredClients.IssueAsync` holds a client's words; a word removed may be one the caller lacks, or no operation declares any more. A removal stops every token the client holds at once (its next one carries what's left); an addition arrives with its next token. Refused with `LeveeErrors.InvalidInput` when it names no word, names one both ways, or would leave the client none (revoke it instead). False where the scope has no such client unrevoked, as `IRegisteredClients.RevokeAsync` answers. From the write it was issued in's scope or parent.
- `HandOverAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Lets in the client `id`, issued by `IRegisteredClients.IssueForHandOverAsync`, now that its secret is where its server reads it. False when there's no such client awaiting its hand-over here (let in already, revoked, or another's). From the write it was issued in's scope or parent.
- `IssueAsync(Levee.CredentialTarget! target, System.Guid id, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.IssuedClient!>>!`: Registers a client at `target`, a scope key whole or a parent, let in as it's issued, as `IRegisteredClients.IssueAsync` limits one: from a platform write (`Platform = true`), the platform's own back office answered the secret. A holder is no client's target (`LeveeErrors.InvalidInput`).
- `IssueAsync(System.Guid id, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.IssuedClient!>>!`: Registers a client in the operation's scope, limited to `access` (operations' access words), its id `id`, so a repeat of the write conflicts rather than registering a second. From a scope's write. Refused with `LeveeErrors.AccessUnknown` for a word no operation declares and `LeveeErrors.AccessBeyondIssuer` for one its caller doesn't hold, as `IApiKeys.IssueAsync` is. The client is pending until its first token.
- `IssueForHandOverAsync(System.Guid id, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.IssuedClient!>>!`: As `IRegisteredClients.IssueAsync`, but the client is let in only once `IRegisteredClients.HandOverAsync` records its secret delivered (to a vault, a secrets manager): until then its token requests are refused, its secret right or not.
- `ListAsync(Levee.CredentialTarget! target, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.RegisteredClient!>!>!`: The clients at `target`, exactly, never their secret: from a platform operation, never a [Cached] one.
- `ListAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.RegisteredClient!>!>!`: The scope's clients, never their secret or its hash. From an operation in the scope, never a [Cached] one.
- `RevokeAsync(Levee.CredentialTarget! target, System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Revokes the client `id` at `target`, exactly: from a platform write. False where there's no such client unrevoked.
- `RevokeAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Revokes the scope's client `id` at once: no token is issued to it again, and none it holds is honored again. False when the scope has no such client unrevoked. From a scope's write.

**`Levee.IRepository<TAggregate>`**: A repository exists only for an aggregate root. It's a port: declared in Application, implemented by an adapter.

**`Levee.IResumableSubscriptionHandler<TSubscription, TItem>`**: A subscription whose stream a reader can resume where it was, past a position of a durable, ordered source of its changes (a feed, `HasFeed()`), rather than read what is again. Opt-in: a subscription handled by an `ISubscriptionHandler` is read whole each time it opens. Over HTTP each position goes to the reader sealed and bound to who opened the stream, where and with what input; one that doesn't hold, has expired or that the source no longer keeps opens the stream anew, the reader told to discard what it holds.

- `ResumeAsync(TSubscription subscription, string! after, Levee.SubscriptionContext! context, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IAsyncEnumerable<Levee.Resumable<TItem>>?>!`: Resumed past `after`, a position this handler yielded to this reader: watch, then null where the source no longer keeps it (its retention passed it, or what the reader may see changed: a view revision the position carries), and the stream opens anew; else the changes past it, each run followed by its position. A replay that finds a gap as it reads yields `Resumable.Reset`, and the stream opens anew from there.
- `SubscribeAsync(TSubscription subscription, Levee.SubscriptionContext! context, System.Threading.CancellationToken ct) -> System.Collections.Generic.IAsyncEnumerable<Levee.Resumable<TItem>>!`: Opened anew: watch, then what is, read in one read-only operation with the position it was read at, each item then `Resumable.At` that position (everything before the first position is what is, which a reader that breaks off before it reads again whole), then each change, each run of them followed by the position past it.

**`Levee.IScopedOperation`**: An operation that acts inside one scope (a tenant, a team: whatever the app isolates by). Its unit of work sees only that scope's rows. Every operation is scoped or declares `OperationAttribute.Platform` (LEVEE106).

- `ScopeKey { get; } -> string!`: Never null or blank: the dispatcher refuses an operation without its scope.

**`Levee.IScopedPrincipal`**: A principal bound to one scope by its credentials (an API key issued to a tenant): an operation declared `OperationAttribute.CallerScoped` runs in it, so the input needn't, and can't, name another.

- `ScopeKey { get; } -> string!`

**`Levee.ISessionPrincipal`**: A principal that names the sign-in it came from: the identity provider's session (OpenID Connect's `sid`), one for each time its person signed in, the same across its refreshes. What a principal mapper makes from the authenticated session, whichever provider signed it in; the record Levee's sign-in generates takes it as `string SessionId`, and implements this where the app declares it so. Levee holds to it what's begun in one sign-in and finished in the same, a person's consent for a holder (`Holders.Consent`) among them, which refuses a caller that names none.

- `SessionId { get; } -> string!`: The sign-in's id, opaque to Levee and compared exactly; blank names none.

**`Levee.IStaff`**: The platform's staff, granted by address or by email domain: Levee's one table, declared with `o.Staff()`, granted and revoked in the platform's write. With no staff yet, the first grant is sent by the platform's own server (its client registered by the Tool, `LeveeIdentitySetup.PlatformClientAsync`); the owner writes none. Levee.Identity matches a person to a grant as they sign in (an address they verified, or one in the domain), from then on by their subject, and tells the app's sign-in decision (`attempt.Staff`); a grant revoked ends a staff token it issued from its next call.

- `GrantAsync(string! address, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.StaffGrant!>>!`: Grants staff to the person who first signs in with `address` (an email or a phone number) verified, or answers the grant already live for it. From the platform's write. Refused with `LeveeErrors.InvalidInput` for an address that's neither.
- `GrantDomainAsync(string! domain, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.StaffGrant!>>!`: Grants staff to everyone who signs in with a verified email at `domain` (`example.com`), or answers the grant already live for it. From the platform's write. Refused with `LeveeErrors.InvalidInput` for what isn't a domain.
- `ListAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.StaffGrant!>!>!`: Every grant, live and revoked, each with whom it matched. From the platform's operation, never a [Cached] one.
- `RevokeAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Revokes the grant `id`: everyone it matched is staff by it no longer, from their next call. False when no grant by that id is live. From the platform's write.

**`Levee.IStaffDelegatePrincipal`**: A third-party client the platform's staff connected (an MCP client), acting for them: the staff's subject, held to the access words they selected (`IAccessLimitedPrincipal.Access`), holding no membership and no scope. `IStaffDelegatePrincipal.Client` is the client's id, which the audit keeps beside them. Levee holds it to the staff grant it was issued under and to the connection the staff made, read as each token is used.

- `Client { get; } -> string!`

**`Levee.IStartCheck`**: A check of the app's own, or a module's, made as a Host starts: a Host set up so that the code it composes can't work (a module composed without what it needs) refuses to start, saying what's wrong and the fix, as Levee's own checks do. Composed with its project in Application or Adapters, by its generated registration; elsewhere registered as any service (`services.AddScoped<IStartCheck, YourCheck>()`). Taken by constructor; run, after Levee's checks that gate the rest, by the start-check runner `AddLeveePostgres` installs, once, before any hosted service starts. A Tool runs none, nor does a Host that's built but never started.

- `ProblemsAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.StartProblem!>!>!`: What's wrong, each with its fix; none when the Host holds. Runs in a DI scope the app's checks share.

**`Levee.ISubscriptionHandler<TSubscription, TItem>`**: Streams a subscription's items, for as long as its caller reads them. It holds no transaction: to read data, dispatch an operation.

- `SubscribeAsync(TSubscription subscription, Levee.SubscriptionContext! context, System.Threading.CancellationToken ct) -> System.Collections.Generic.IAsyncEnumerable<TItem>!`

**`Levee.ISubscription<TItem>`**: A stream of `TItem`: what changed, as it happens. Declared like an operation and authorized and scoped once, as it opens; it only reads, holds no transaction, and is projected as server-sent events.

**`Levee.ITenantRoles`**: The roles a tenant defines for its own people: a name and the access words it grants, kept as data at its home, the operation's parent where its partition has one and the partition itself where it doesn't, and fixed there once defined. A role reaches its home's members and, at a parent, every partition under it; a member holds it by its id (`TenantRole`) beside the declared ones, and what it grants is read as each call opens, so an edit holds from the next. It grants only the words the app lets a tenant hand out (`MembershipRoles.Assignable`), and no caller defines, edits, deletes or assigns one granting a word it doesn't hold.

- `DefineAsync(string! name, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.TenantRole!>>!`: Defines a role named `name` granting `access`, homed at the owning level: from a partition's write while the partition has no parent (`LeveeErrors.RoleAtParent` while it has one), or at a parent's level from a member's write there. Refused for a name the home has already (`LeveeErrors.RoleTaken`), a word the app doesn't let a tenant hand out (`LeveeErrors.AccessUnassignable`), and a word the caller doesn't hold (`LeveeErrors.AccessBeyondIssuer`).
- `DeleteAsync(Levee.TenantRole! role, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<bool>>!`: Removes `role`, from a write at its home's level: false where none by that id is homed here. Refused while a member it reaches holds it or a pending invitation names it (`LeveeErrors.RoleHeld`), and where the caller doesn't hold a word it grants.
- `EditAsync(Levee.TenantRole! role, string! name, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Renames `role` and replaces the words it grants, the whole set, from a write at its home's level; every member holding it holds what it grants now from their next call, and what's issued next (a key, an invitation) is held to it. Refused as `ITenantRoles.DefineAsync` is, for a role not homed here (`LeveeErrors.RoleUnknown`), and where the caller doesn't hold a word it grants now.
- `ListAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.TenantRoleDefinition!>!>!`: The roles that may be assigned here, each with the words it grants (those the app still lets a tenant hand out): from an operation in a partition, those homed at the partition and at its parent; at a parent's level, from a member's operation there, the parent's.
- `ListAsync(string! parent, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.TenantRoleDefinition!>!>!`: The roles `parent` (an organization) defined, from a platform operation (`Platform = true`): what a platform grant or invitation naming it may assign.

**`Levee.IUsage`**: Where an adapter reports usage a vendor counts outside `Levee.Http` (a CLI's tokens, a socket's seconds of audio, a cost it computed): what happened, in a declared meter's unit. Whom it's for is Levee's: the operation, job, process step or long step running, as a vendor's send is metered, so an adapter never names a tenant. A report outside any of them is refused.

- `RecordAsync(string! meter, decimal quantity, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Reports `quantity` of `meter`, attributed to the call running here. A recorded meter's report commits before this answers: `store.unavailable` when its record couldn't be confirmed (it may have committed), or a step's caller's refusal where it's no longer let into its scope, and nothing is observed for it. Either may be discarded: Levee logs it, counts it (`levee.usage.unrecorded`) and, while the store fails, says so in readiness. Read it where the caller mustn't go on unrecorded, and never report it again: that's another report. A meter no class declares, a negative quantity, or a report outside any operation's handler, process step or long step is a bug, thrown.

**`Levee.IUsageRecords`**: The recorded meters' reports (`MeterAttribute.Recorded`), read in the operation's own transaction and scope (its handler, or an admission of it): a tenant reads its own, a platform operation every tenant's; a held call its holder's and those no holder's call made. A read of them keeps nothing, however `CachedAttribute`.

- `ListAsync(System.DateTimeOffset from, System.DateTimeOffset to, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.UsageRecord!>!>!`: The reports recorded from `from` up to `to`, oldest first.
- `TotalsAsync(System.DateTimeOffset from, System.DateTimeOffset to, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.UsageTotal!>!>!`: The reports from `from` up to `to` summed by scope, meter and unit: an invoice's lines. A total per day (or any window) is one call per window.
- `TotalsByHolderAsync(System.DateTimeOffset from, System.DateTimeOffset to, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.UsageTotal!>!>!`: The reports from `from` up to `to` summed by scope, holder, meter and unit: what each agent (or whatever the app's holders are) cost, those no holder's call made on a line of their own.

**`Levee.IVerifiedAddresses`**: The verified addresses (an email, a phone number) of a person: what an invitation is matched against and `ICallerAddresses` answers, only ever those confirmed on their account, or vouched for by a provider the app trusts to, never one given and not proved. Levee.Identity's, registered where the Host serves sign-in (`o.Identity` in `AddLeveeHost`); an app on another provider reads them from its caller (`AddLeveeVerifiedAddresses`), each vouched. Levee alone asks, for the calling person.

- `OfAsync(Levee.VerifiedAddressRequest! request, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.VerifiedAddress!>!>!`

**`Levee.IVersionedOperation`**: An edit made against the version of an aggregate its caller saw, its precondition: the root it names (`IVersionedOperation.RootId`) loaded at any other version refuses the edit as `LeveeErrors.Stale` before its handler acts on it, and is written only if it's still at that version. Implemented as `IVersionedOperation`, explicitly over positional parameters, as `IScopedOperation` is, on an operation that writes (LEVEE114).

- `ExpectedVersion { get; } -> uint`: The root's version as the caller read it: a view's `Version`.

**`Levee.IVersionedOperation<TId>`**: An `IVersionedOperation` that names the root it edits by that root's own id: the type of its key, which keys that one root alone (a typed id in Kernel, when two roots share a key type). Start refuses an id that keys no root, or more than one.

- `RootId { get; } -> TId`: The id of the one root the edit changes.

**`Levee.IWebhooks`**: A tenant's webhooks: its endpoints, each subscribed to events the catalog publishes, sent each one a committed write of its scope carries. Which endpoints get which event is fixed as the write commits, in its own transaction, so a write that rolls back sends nothing and a subscription changed later doesn't change who gets it; Levee's job sends each after the commit, signed as Standard Webhooks by the endpoint's secret, retried, logged and replayable. Levee.Webhooks' where the app composes it.

- `DeliveriesAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.WebhookDelivery!>!>!`: What was recorded for the scope's endpoint `id`, the latest first, each with its attempts and how the last ended. From an operation in the scope, never a [Cached] one.
- `ListAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.WebhookEndpoint!>!>!`: The scope's endpoints, each with what it's subscribed to and whether it's off. From an operation in the scope, never a [Cached] one.
- `ReplayAsync(System.Guid delivery, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Sends the scope's delivery `delivery` again: what was recorded at its write, under the same `webhook-id`, with its attempts renewed. False when the scope has none by that id. From a scope's write.
- `RotateSecretAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.WebhookSecretIssued?>!`: A new signing secret for the scope's endpoint `id`, answered this once: every send is signed by it from now on, and by the one before it too for `Overlap`, while the tenant moves to it. Null when the scope has no such endpoint subscribed. From a scope's write.
- `SendAsync(System.Guid delivery, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Sends `delivery` to its endpoint: from the handler of the delivery operation `o.Webhooks(w => w.Deliver(...))` declares, run by Levee's webhooks job for that delivery, and nowhere else. Its answer is the endpoint's, which Levee records as the attempt's whatever the handler then returns.
- `SubscribeAsync(System.Guid id, string! url, System.Collections.Generic.IReadOnlyCollection<string!>! events, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.WebhookSubscribed!>>!`: Subscribes `url` to `events` (names the catalog publishes: a write operation's event, or a declared `[ProductEvent]`) in the operation's scope, as `id`, answering its signing secret this once. From a scope's write; its input's URL marked `[property: Secret]`. Refused with `LeveeErrors.ProviderEndpointRefused` for a URL the platform doesn't send to, `LeveeErrors.WebhookEventUnknown` for a name the catalog doesn't publish to a tenant, and `LeveeErrors.Conflict` for an id the scope already has, so a repeat of the write never issues a second secret.
- `TurnOnAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Turns the scope's endpoint `id` back on after Levee turned it off for failing: what was recorded for it meanwhile is sent. False when the scope has no such endpoint off. From a scope's write.
- `UnsubscribeAsync(System.Guid id, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Unsubscribes the scope's endpoint `id`: no write from now on is delivered to it, and what was already recorded for it is still sent, and can be replayed. False when the scope has no such endpoint subscribed. From a scope's write.

**`Levee.Idempotency`**

- `Conflicts = 2 -> Levee.Idempotency`: Repeating it is refused as a conflict (a natural key already taken).
- `Idempotent = 1 -> Levee.Idempotency`: Repeating it leaves the same state.
- `None = 3 -> Levee.Idempotency`
- `Safe = 0 -> Levee.Idempotency`: No effects: retry freely.

**`Levee.IdentitySender`**: Who Levee.Identity sends the app's operations as (a code's delivery, a guest's work kept, the app's sign-in decision): the platform, named so the access policy grants it sign-in's operations alone.

- `const Subject = "levee.identity" -> string!`: The subject of the `SystemPrincipal` each of sign-in's sends is made as.

**`Levee.InboundArrival`**: A verified delivery as a source's filter sees it, before anything of it is kept: the connection its route named, bound as it would be processed, its envelope, and its one way to read, as the connection.

- `Binding { get; } -> Levee.InboundBinding!`: Where the connection's deliveries are processed: what a lookup the filter keeps of its own is keyed by.
- `Connection { get; } -> string!`: The connection, as the route named it (`{connection}`).
- `Envelope { get; } -> Levee.InboundEnvelope!`: The delivery as the vendor sent it, verified.
- `Partition { get; } -> string?`: The partition the connection's root is bound to, as `InboundDelivery.Partition`; null for a connection bound otherwise.
- `ReadAsync<TResult>(Levee.IOperation<TResult>! read, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`
- `Root { get; } -> string?`: The name of the root the connection is, as `InboundDelivery.Root`; null for a source's only unnamed root.

**`Levee.InboundBinding`**: Where a connection's deliveries are processed, decided as each is accepted and required again as it's processed: a connection reassigned or moved since isn't processed as whoever holds it now.

- `static InScope(string! namespace, string! scope) -> Levee.InboundBinding!`: Processed in `scope`, as the caller its principal is.
- `Namespace { get; } -> string!`: The connection's deliveries for as long as one owner holds it: the same through a rotated secret, new once it's reassigned, so an event id its last owner's vendor account used is another delivery under the new one.
- `Parent { get; } -> string?`: The parent its writes run under (an organization's connection, its texts routed to a project); null otherwise.
- `static Platform(string! namespace) -> Levee.InboundBinding!`: A vendor account the platform itself holds (its CMS, its own payments account): processed as the system (`SystemPrincipal`), in no tenant's scope and at no parent's level, so it sends only operations that are `Platform` or `Unscoped`, until its hook hands it to one partition (`InboundSender.HandToAsync`).
- `Scope { get; } -> string?`: The scope its writes run in; null when they run in partitions of `InboundBinding.Parent`, in a partition's scopes, or at the platform's level.
- `static UnderParent(string! namespace, string! parent) -> Levee.InboundBinding!`: Processed in partitions of `parent`, as a caller held to it (`IParentScopedPrincipal`).

**`Levee.InboundCadence`**: How often a source's connections are polled: every so often, or by a child's age (a sent item's status, often while it's young and less as it ages, then not at all).

- `static ByAge(params System.Collections.Generic.IReadOnlyList<(System.TimeSpan Until, System.TimeSpan Every)>! steps) -> Levee.InboundCadence!`: By the child's age (`InboundOptions.PolledPer`'s `age`): each step polls every `Every` until the child is `Until` old, the steps in order of age; past the last, it isn't polled.
- `static Every(System.TimeSpan every) -> Levee.InboundCadence!`: Every `every`, whatever the age.

**`Levee.InboundConnection`**: A connection as the app keeps it, from one lookup: who its deliveries run as, where, and what verifies them. Made where the app composes (`InboundOptions.Connect`), which alone makes a principal.

- `Binding { get; init; } -> Levee.InboundBinding!`
- `Caller { get; init; } -> Levee.Principal!`
- `InboundConnection(Levee.Principal! Caller, Levee.InboundBinding! Binding, Levee.InboundMaterial! Material) -> void`
- `Material { get; init; } -> Levee.InboundMaterial!`

**`Levee.InboundDelivery`**: The delivery being processed: which, from where, and which attempt this is, from 1.

- `Attempt { get; init; } -> int`
- `Connection { get; init; } -> string!`
- `EventId { get; init; } -> string!`
- `Id { get; init; } -> System.Guid`
- `InboundDelivery(System.Guid Id, string! Source, string! Connection, string! EventId, int Attempt, System.DateTimeOffset ReceivedAt) -> void`
- `Partition { get; init; } -> string?`: The partition its connection's root is bound to (a table `EnableScopePartitionIsolation` isolates): the hook sends into whichever of its scopes it means, `WorkScope.Partitioned(delivery.Partition, "live")`, and no other partition. Null for a connection bound otherwise.
- `ReceivedAt { get; init; } -> System.DateTimeOffset`
- `Root { get; init; } -> string?`: The name of the root its connection is, where the source connects from several (`root:`); null for a source's only root.
- `Source { get; init; } -> string!`

**`Levee.InboundDeliveryView`**: A delivery, as the inbox keeps it, without its payload: `InboundDeliveryView.Replayable` when `IInboundDeliveries.ReplayAsync` would process it again (it didn't process, and its payload is still kept).

- `Attempts { get; init; } -> int`
- `Code { get; init; } -> string?`
- `Connection { get; init; } -> string!`
- `EventId { get; init; } -> string!`
- `Id { get; init; } -> System.Guid`
- `InboundDeliveryView(System.Guid Id, string! Source, string! Connection, string! EventId, Levee.InboundState State, string? Code, int Attempts, System.DateTimeOffset ReceivedAt, System.DateTimeOffset LastReceivedAt, System.DateTimeOffset? SettledAt, bool Replayable) -> void`
- `LastReceivedAt { get; init; } -> System.DateTimeOffset`
- `ReceivedAt { get; init; } -> System.DateTimeOffset`
- `Reopened { get; init; } -> int`: How many times a later copy of it took its place after its record didn't read, each processed afresh.
- `Replayable { get; init; } -> bool`
- `SettledAt { get; init; } -> System.DateTimeOffset?`
- `Source { get; init; } -> string!`
- `State { get; init; } -> Levee.InboundState`

**`Levee.InboundEnvelope`**: A delivery as the vendor sent it: its raw body, its headers, how and where it was sent.

- `Body { get; } -> System.ReadOnlyMemory<byte>`: The body's bytes, exactly as received: what a signature is verified over.
- `Header(string! name) -> string?`: A header's value, its several values joined by commas; null when it wasn't sent.
- `InboundEnvelope(System.ReadOnlyMemory<byte> body, string! method, System.Uri! url, System.Func<string!, string?>! header) -> void`
- `Method { get; } -> string!`
- `Url { get; } -> System.Uri!`: The address it was sent to, as the vendor named it (some sign it).

**`Levee.InboundKeyText`**: How a webhook key's text, as the vendor issued it, is the key's bytes.

- `Base64 = 1 -> Levee.InboundKeyText`: Base64: a key the vendor issues encoded (an Ed25519 public key).
- `Hex = 3 -> Levee.InboundKeyText`: Hex: a key the vendor issues as hex digits (Discord's application public key).
- `StandardWebhooks = 2 -> Levee.InboundKeyText`: A Standard Webhooks secret: `whsec_`, then base64, as `InboundSignatures.StandardWebhooks` takes it.
- `Utf8 = 0 -> Levee.InboundKeyText`: The text's UTF-8 bytes: an HMAC secret the vendor signs with as it's written.

**`Levee.InboundMaterial`**: What a connection's deliveries are verified with: its signing secrets, more than one while one is rotated out.

- `Account { get; init; } -> string?`: The vendor's account the connection is, where one key signs several accounts' deliveries (one vendor account's key across every organization's profile): `IInboundSource.Verify` compares it with the account the signed envelope names. Null where the connection's keys are its own.
- `InboundMaterial(params System.Collections.Generic.IReadOnlyList<byte[]!>! keys) -> void`
- `Keys { get; } -> System.Collections.Generic.IReadOnlyList<byte[]!>!`

**`Levee.InboundOptions`**: A source's settings, where the app composes.

- `Connect { get; set; } -> System.Func<System.IServiceProvider!, string!, System.Threading.CancellationToken, System.Threading.Tasks.ValueTask<Levee.InboundConnection?>>?`: The connection a delivery names in its route, read once from where the app keeps it: null when there's none (the vendor is answered 401, or the delivery isn't processed); a throw when it can't be read now (503, or tried again).
- `ConnectFrom<TRoot, TKey>(System.Linq.Expressions.Expression<System.Func<TRoot!, Levee.Sealed<TKey!>?>!>![]! keys, System.Linq.Expressions.Expression<System.Func<TKey!, string?>!>! secret, Levee.InboundKeyText text = Levee.InboundKeyText.Utf8, System.Linq.Expressions.Expression<System.Func<TRoot!, bool>!>? where = null, System.Linq.Expressions.Expression<System.Func<TRoot!, string?>!>? account = null) -> void`
- `ConnectFrom<TRoot, TKey>(string! root, System.Linq.Expressions.Expression<System.Func<TRoot!, Levee.Sealed<TKey!>?>!>![]! keys, System.Linq.Expressions.Expression<System.Func<TKey!, string?>!>! secret, Levee.InboundKeyText text = Levee.InboundKeyText.Utf8, System.Linq.Expressions.Expression<System.Func<TRoot!, bool>!>? where = null, System.Linq.Expressions.Expression<System.Func<TRoot!, string?>!>? account = null) -> void`
- `FilterTimeout { get; set; } -> System.TimeSpan`: How long a source's filter (`IInboundFilter`) has to decide, from a millisecond to 5 seconds: past it, the delivery is kept as if the filter had kept it, and its lookup goes on detached, still only reading.
- `HeldBy<TPort>(System.TimeSpan term, string! queue) -> void`
- `HoldFrom<TRoot>(System.Linq.Expressions.Expression<System.Func<TRoot!, bool>!>? where = null) -> void`
- `IdentifyByBody { get; set; } -> bool`: Deliveries are told apart by their body's hash, for a vendor that names no event: two identical events are one delivery, and the same event encoded twice is two.
- `InboundOptions() -> void`
- `MaxAttempts { get; set; } -> int`: How many times a delivery is processed before it's kept as failed: a failure that may pass spends one.
- `MaxBytes { get; set; } -> int`: The largest body taken: over it, 413 as it's read.
- `Naming { get; set; } -> System.Text.Json.Serialization.JsonKnownNamingPolicy`: How the vendor names members on the wire, where its record's `[JsonPropertyName]` doesn't say; camelCase when unset.
- `PollFrom<TRoot>(System.Linq.Expressions.Expression<System.Func<TRoot!, bool>!>? where = null) -> void`
- `PollFrom<TRoot>(string! root, System.Linq.Expressions.Expression<System.Func<TRoot!, bool>!>? where) -> void`
- `PolledBy<TPoll>(Levee.InboundCadence! cadence) -> void`
- `PolledBy<TPoll>(System.TimeSpan every) -> void`
- `PolledPer<TRoot, TChild>(System.Linq.Expressions.Expression<System.Func<TChild!, object?>!>! rootKey, System.Linq.Expressions.Expression<System.Func<TChild!, string?>!>! name, System.Linq.Expressions.Expression<System.Func<TChild!, bool>!>? where = null, System.Linq.Expressions.Expression<System.Func<TChild!, System.DateTimeOffset>!>? age = null) -> void`
- `Queue { get; set; } -> string!`: The queue its processing runs on; some process works it.
- `ReplayFor { get; set; } -> System.TimeSpan`: How long a delivery that didn't process keeps its payload, to be replayed.
- `Retain { get; set; } -> System.TimeSpan`: How long a delivery's key is kept after it was last received, so the vendor's retries are its duplicates: the app's choice, at least the vendor's retry window.

**`Levee.InboundPage<TRecord>`**: A page of a connection's events, oldest first, and the cursor the next poll starts from (null: from the start again).

- `Cursor { get; init; } -> string?`
- `Events { get; } -> System.Collections.Generic.IReadOnlyList<Levee.InboundPolled<TRecord!>!>!`
- `InboundPage(System.Collections.Generic.IReadOnlyList<Levee.InboundPolled<TRecord!>!>! Events, string? Cursor) -> void`

**`Levee.InboundPoll`**: One poll of one connection: which, where the last page ended, and its one way to the vendor, a read as the connection.

- `Child { get; } -> string?`: The child of the connection being polled (`PolledPer`): the vendor's name for it (a number, a mailbox, a channel, a sent item), its cursor its own; null for a connection polled whole.
- `Connection { get; } -> System.Guid`: The root's key: the connection being polled.
- `Cursor { get; } -> string?`: Where the last page accepted ended, as its `InboundPage.Cursor` named it; null before the first.
- `Partition { get; } -> string?`: The partition the connection's root is bound to, as `InboundDelivery.Partition`: a read names whichever of its scopes it's billed in. Null for a connection bound otherwise.
- `ReadAsync<TResult>(Levee.IOperation<TResult>! read, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`
- `Root { get; } -> string?`: The name of the root the connection is, where the source connects from several (`root:`); null for a source's only root.

**`Levee.InboundPolled<TRecord>`**: An event a poll found: the vendor's id for it, the one its webhook's delivery of it is named by, and its record. The id is the connection's across its children (`PolledPer`): a vendor that numbers each child's events apart is named by the child and its id, each escaped, on the poll and the webhook alike.

- `EventId { get; } -> string!`
- `InboundPolled(string! EventId, TRecord! Record) -> void`
- `Record { get; } -> TRecord!`

**`Levee.InboundReplay`**: What a replay did.

- `Expired = 4 -> Levee.InboundReplay`: Its payload is gone, past the source's `InboundOptions.ReplayFor`.
- `NotFound = 1 -> Levee.InboundReplay`: No delivery of that id this operation may reach.
- `Processed = 3 -> Levee.InboundReplay`: Processed already.
- `Replayed = 0 -> Levee.InboundReplay`: Given a job again: it processes from where it was.
- `Unfinished = 2 -> Levee.InboundReplay`: Still processing: nothing to replay.

**`Levee.InboundSender`**: A delivery's sends: as its connection, bound to where it was accepted, each write a step answered what it committed.

- `DecideAsync<TResult>(string! step, Levee.IOperation<TResult>! read, System.Func<TResult, bool>? decides, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`
- `HandToAsync(string! partition, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Hands a delivery bound to the platform to `partition`, the one the app's routing chose: recorded on the delivery the first time, so every later attempt and a replay hand it to the same, and from here everything it sends runs in that partition's own key or one of its subscopes, as each operation's input names it (`WorkScope.Partitioned(partition, "live")`), and nothing it enqueues or starts runs. A delivery that already wrote at the platform's level, or was handed to another partition, is refused `LeveeErrors.InboundHandedElsewhere`, and ends refused.
- `ReadAsync<TResult>(Levee.IOperation<TResult>! read, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`
- `WriteAsync<TResult>(string! step, Levee.IOperation<TResult>! write, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`

**`Levee.InboundSignatureText`**: How the vendor writes a signature in its header: `InboundSignatures.Ed25519` reads only that.

- `Base64 = 0 -> Levee.InboundSignatureText`
- `Hex = 1 -> Levee.InboundSignatureText`

**`Levee.InboundSignatures`**: Building blocks for a source's `IInboundSource.Verify`. A secret's signature, which an attacker must not learn byte by byte, is compared in constant time (`InboundSignatures.Equal`). Every key is tried, none returning early, so no early return says which one verified; Ed25519's arithmetic, over a public key, a public signature and the message, isn't constant time.

- `static Ed25519(Levee.InboundEnvelope! envelope, Levee.InboundMaterial! material, System.DateTimeOffset now, string! signatureHeader, Levee.InboundSignatureText signatureText, string! timestampHeader, string! separator, System.TimeSpan? tolerance = null) -> bool`: A vendor that signs with Ed25519 over its timestamp and the raw body, `{timestamp}{separator}{body}`, the timestamp in seconds since the epoch in `timestampHeader`, the signature in `signatureHeader` written as `signatureText`: Telnyx's `telnyx-signature-ed25519` (base64) and `telnyx-timestamp`, separated by `|`; Discord's `X-Signature-Ed25519` (hex) and `X-Signature-Timestamp`, by nothing. The keys are the vendor's public keys (32 bytes each); any of them verifies it, so a key rotates with both valid.
- `static Ed25519(System.ReadOnlySpan<byte> publicKey, System.ReadOnlySpan<byte> signature, params System.ReadOnlySpan<System.ReadOnlyMemory<byte>> message) -> bool`: Whether `signature` is `publicKey`'s Ed25519 signature (RFC 8032) of `message`'s parts, in order: false for a key or signature that isn't one, as for a forgery.
- `static Equal(System.ReadOnlySpan<byte> expected, System.ReadOnlySpan<byte> actual) -> bool`: Whether two signatures are equal, compared in constant time.
- `static Equal(string! expected, string? actual) -> bool`: Whether two signatures are equal, compared in constant time.
- `static Fresh(string? seconds, System.DateTimeOffset now, System.TimeSpan tolerance) -> bool`: Whether a timestamp the vendor signed, in seconds since the epoch, is within `tolerance` of `now`: a replay of an old delivery isn't taken.
- `static HmacSha256(byte[]! key, params System.ReadOnlySpan<System.ReadOnlyMemory<byte>> parts) -> byte[]!`: HMAC-SHA256 of `parts`, in order, under `key`.
- `static StandardWebhooks(Levee.InboundEnvelope! envelope, Levee.InboundMaterial! material, System.DateTimeOffset now, System.TimeSpan? tolerance = null) -> bool`: Standard Webhooks (standardwebhooks.com, Svix's scheme): `webhook-id`, `webhook-timestamp` and `webhook-signature`, each signature `v1,` and the base64 HMAC-SHA256 of `id.timestamp.body`; any of several signatures, under any of the connection's keys, verifies it, so a secret rotates with both valid. The keys are the secrets' bytes (a `whsec_` secret base64-decoded).
- `static StandardWebhooksId(Levee.InboundEnvelope! envelope) -> string?`: The Standard Webhooks event id: `webhook-id`, which its signature covers.

**`Levee.InboundSocket`**: One holder's term on a connection's socket, as its adapter is handed it: which connection, where a resume starts, and the one way an envelope reaches the inbox, acknowledged only once it's kept.

- `AcceptAsync(string! eventId, System.ReadOnlyMemory<byte> body, string? cursor, System.Func<System.Threading.CancellationToken, System.Threading.Tasks.Task!>? acknowledge, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: An envelope the vendor pushed, named by the vendor's id for its event, its body the source's record as the vendor wrote it, with `cursor` where a resume would start after it, when the vendor has one. Kept before `acknowledge` runs, which runs only once it's kept or was kept already: false, nothing acknowledged, once the hold has ended (another holder took over, its term ended, its connection changed, an envelope couldn't be kept: no event id, or a body over `InboundOptions.MaxBytes`), when the adapter returns. One at a time: a second waits for the first's acknowledgement.
- `Connection { get; } -> System.Guid`: The root's key: the connection held, whose credential the adapter opens (`handover.OpenAsync(this, socket.Connection, ...)`).
- `Cursor { get; } -> string?`: The cursor last kept with an envelope under any holder of the connection (a sequence, a session to resume): where a resume starts; null before the first. The adapter's own, never a credential.

**`Levee.InboundState`**: Where a delivery is.

- `Failed = 2 -> Levee.InboundState`: Its attempts were spent on failures that may pass.
- `Pending = 0 -> Levee.InboundState`: Kept, and processing.
- `Processed = 1 -> Levee.InboundState`: Its hook succeeded.
- `Refused = 3 -> Levee.InboundState`: Its hook refused it, or its connection no longer binds as it did.
- `Rejected = 4 -> Levee.InboundState`: Its payload didn't read as its source's record, or named no event.

**`Levee.Invitation`**: An invitation of the partition, as its members see it, and the roles accepting it grants.

- `Address { get; init; } -> string!`
- `EndedAt { get; init; } -> System.DateTimeOffset?`
- `ExpiresAt { get; init; } -> System.DateTimeOffset`
- `Id { get; init; } -> System.Guid`
- `Invitation(System.Guid Id, string! Address, System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>! Roles, string! InvitedBy, System.DateTimeOffset InvitedAt, System.DateTimeOffset ExpiresAt, Levee.InvitationState State, System.DateTimeOffset? EndedAt) -> void`
- `InvitedAt { get; init; } -> System.DateTimeOffset`
- `InvitedBy { get; init; } -> string!`
- `Roles { get; init; } -> System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>!`
- `State { get; init; } -> Levee.InvitationState`

**`Levee.InvitationDelivery`**: An invitation to deliver, as the app's declared operation is made from it: to `InvitationDelivery.Address`, to join `InvitationDelivery.Partition` holding `InvitationDelivery.Roles`, until `InvitationDelivery.Expires`, invited by `InvitationDelivery.InvitedBy` (their subject). `InvitationDelivery.Id` is the invitation's, the same for each refresh of it. It's sent as the platform (`InvitationSender.Subject`), so it goes whatever becomes of its inviter.

- `Address { get; init; } -> string!`
- `Expires { get; init; } -> System.DateTimeOffset`
- `Id { get; init; } -> System.Guid`
- `InvitationDelivery(System.Guid Id, string! Address, string! Partition, System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>! Roles, System.DateTimeOffset Expires, string! InvitedBy) -> void`
- `InvitedBy { get; init; } -> string!`
- `Level { get; init; } -> Levee.ScopeLevel`: `ScopeLevel.Parent` for an invitation to a parent, delivered through `DeliverToParents`, its `InvitationDelivery.Partition` the parent's key.
- `Partition { get; init; } -> string!`
- `RoleNames { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`: Each of `InvitationDelivery.Roles` by name, in the order it shows them: a declared one's as declared, a tenant's as it was named when invited, so an email never shows an id.
- `Roles { get; init; } -> System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>!`

**`Levee.InvitationSender`**: Who an invitation's email is sent as: the platform, named so the access policy grants it the delivery alone.

- `const Subject = "levee.invitations" -> string!`: The subject of the `SystemPrincipal` each delivery is enqueued as, and of the job it runs as.

**`Levee.InvitationState`**: Where an invitation is: pending until it's answered, revoked, or past its expiry.

- `Accepted = 1 -> Levee.InvitationState`
- `Declined = 2 -> Levee.InvitationState`
- `Expired = 4 -> Levee.InvitationState`
- `Pending = 0 -> Levee.InvitationState`
- `Revoked = 3 -> Levee.InvitationState`

**`Levee.IssuedApiKey`**: A key as it's issued: `IssuedApiKey.Key` is answered this once, and kept nowhere but its hash.

- `Id { get; init; } -> System.Guid`: The key's id, the one the issuing write gave.
- `IssuedApiKey(System.Guid Id, string! Prefix, string! Key) -> void`
- `Key { get; init; } -> string!`: The key itself, the caller's to keep.
- `Prefix { get; init; } -> string!`: Its public id, what the audit names a caller with it by.

**`Levee.IssuedClient`**: A client as it's issued: `IssuedClient.Secret` is answered this once, and kept nowhere but its hash.

- `ClientId { get; init; } -> string!`: Its OAuth `client_id`, what it asks for a token with and the audit names it by.
- `Id { get; init; } -> System.Guid`: The client's id, the one the issuing write gave.
- `IssuedClient(System.Guid Id, string! ClientId, string! Secret) -> void`
- `Secret { get; init; } -> string!`: Its `client_secret`, the caller's to hand to the server it's for.

**`Levee.JobCancelled`**: What `IJobs.CancelAsync` found, as it will be once the write commits.

- `None = 0 -> Levee.JobCancelled`: No job of this scope's still to run has that id: it ended, it's gone, or it's another scope's.
- `Running = 2 -> Levee.JobCancelled`: It's running: its run's cancellation token is signalled, on whichever node runs it. A run that ends on it is cancelled, or discarded if that was its last attempt; one that finishes anyway (its work done before it heard) completes.
- `Waiting = 1 -> Levee.JobCancelled`: It was waiting to run, for the first time or again after an attempt that failed (a process, after a snooze): it doesn't run again.

**`Levee.JobDiscarded`**: How a job ended without its success, as Levee recorded it once: why, the last failure's code and kind (codes only, never a message, which is whatever a handler wrote), how many attempts ran its operation, and whether a billed send of the job's may have reached its vendor (one with no outcome, or one handed to the wire, its credential not refused).

- `Attempts { get; init; } -> int`
- `End { get; init; } -> Levee.JobEnd`
- `ErrorCode { get; init; } -> string!`
- `ErrorKind { get; init; } -> Levee.ErrorKind`
- `JobDiscarded(Levee.JobEnd End, string! ErrorCode, Levee.ErrorKind ErrorKind, int Attempts, bool MayHaveReached) -> void`
- `MayHaveReached { get; init; } -> bool`

**`Levee.JobEnd`**: Why a job ended without its success.

- `Abandoned = 3 -> Levee.JobEnd`: Oxbow ended it with no Levee worker deciding (cancelled through its client, its crash margin spent): sent best-effort.
- `AttemptsSpent = 0 -> Levee.JobEnd`: Its last attempt failed transiently with none left, or a run found it past its attempts (its runs crashed).
- `DeadlinePassed = 2 -> Levee.JobEnd`: Its deadline passed, before a run or before a send to a vendor (`job.deadline_passed`).
- `Refused = 1 -> Levee.JobEnd`: It failed with a refusal another attempt can't change (a validation, a conflict, the caller's access).

**`Levee.JobOptions`**: When and where a job runs. `Unique` skips the insert while an equal job is still to run: the same operation and input, enqueued by the same caller in the same scope, since who it runs as is part of what's stored.

- `Deadline { get; init; } -> System.DateTimeOffset?`: The latest time Levee hands a send of the job's to a vendor: past it the job isn't run, and an action that changes the vendor isn't sent (`job.deadline_passed`). An operation's job only; a process takes none. Not part of what `Unique` compares: an equal job still to run keeps its own.
- `JobOptions(System.DateTimeOffset? RunAt = null, string? Queue = null, int? MaxAttempts = null, bool Unique = false) -> void`
- `MaxAttempts { get; init; } -> int?`
- `static readonly MaxTimeout -> System.TimeSpan`: The longest `JobOptions.Timeout`: what a timer takes, a little under fifty days.
- `Queue { get; init; } -> string?`
- `RunAt { get; init; } -> System.DateTimeOffset?`
- `Timeout { get; init; } -> System.TimeSpan?`: How long one run of the job may take before its cancellation token is signalled, in place of Oxbow's `JobTimeout` (a minute by default) for every job of the node: a process that computes for minutes takes its own. Finite, from a millisecond to `JobOptions.MaxTimeout`. A run that ignores the token and returns still completes; one that ends on it spends an attempt. A dead run that never heartbeat is rescued once both this and Oxbow's `RescueStuckJobsAfter` have passed. Not part of what `Unique` compares.
- `Unique { get; init; } -> bool`

**`Levee.JobPrincipal`**: A job, running for whoever enqueued it: `Principal.Subject` is theirs, so the audit names them, and `JobPrincipal.System` says whether that was the platform itself. The enqueue was authorized as them; the access policy decides again what the job may do now.

- `Access { get; init; } -> System.Collections.Generic.IReadOnlySet<string!>?`: The access words whoever enqueued it was limited to (an API key, a registered client), null when nothing limited them: its run is held to them, and restored as a principal without them, or with more, it doesn't run.
- `Guest { get; init; } -> bool`: Whether whoever enqueued it was a guest (`IGuestPrincipal`): its run is held to the guest's own partition, as the guest was, whoever the guest has become since.
- `Holder { get; init; } -> string!`: The holder its work is held to inside `JobPrincipal.Scope` (`IHeldPrincipal`): an operation's job, its enqueuer's; a process, the one it was started holding. Blank for none, as every job queued before 0.17 is. Restored as a principal holding any other, it doesn't run.
- `JobPrincipal(string! Subject, bool System, string? Scope = null) -> void`
- `override Kind { get; } -> Levee.SubjectKind`
- `Member { get; init; } -> bool`: Whether whoever enqueued it was a member (`IMemberPrincipal`): restored as the app's member principal, its run is held to their membership as it is now; restored as anything else, it doesn't run.
- `Scope { get; init; } -> string?`: The scope of the principal that enqueued it, when it carried one: a caller-scoped operation runs there.
- `System { get; init; } -> bool`: Whether that was the platform itself.

**`Levee.Join`**: How a person joins the partition of a write they aren't yet a member of (`OperationAttribute.Joins`).

- `Found = 1 -> Levee.Join`: The caller becomes the partition's first member, as the top role: refused `LeveeErrors.Taken` where the partition has a member, or any write was audited in it.
- `Invited = 2 -> Levee.Join`: The caller accepts an invitation to the partition sent to one of their verified addresses (`IInvitations`), becoming a member with its roles: refused `LeveeErrors.Uninvited` where no pending invitation names them.
- `None = 0 -> Levee.Join`: No join: a member of the partition runs it, as their roles there grant.

**`Levee.JsonLinesEventDrain`**: The reference drain: each batch a file of its own in `directory`, named by its `EventBatch.Id`, one event per line, its members snake_cased (`event_id`). A retried batch overwrites its file, whole, as an object store's drain overwrites its object: for development and tests, or a shipper that collects the directory.

- `DeliverAsync(Levee.EventBatch! batch, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`
- `JsonLinesEventDrain(string! directory) -> void`

**`Levee.Landing`**

- `static Of<T>(T value) -> Levee.Landing<T>!`

**`Levee.Landing<T>`**: What a read of the outside found of an effect sent before under its key: it landed, with what it made (`Landing.Of`); the vendor never acted on it (`Landing.Absent`), which a read says only where the vendor documents it as authoritative; or it can't tell (`Landing.Unknown`), which leaves it to a discard or an operator.

- `static Absent { get; } -> Levee.Landing<T>!`: The vendor never acted on it: sent again.
- `static Unknown { get; } -> Levee.Landing<T>!`: The read can't tell: nothing is sent again.

**`Levee.LeveeAdaptsAttribute`**: Generated: one per port an adapter in the assembly implements, with the adapter's name if it has one, and its lifetime.

- `LeveeAdaptsAttribute(System.Type! port, string? name, Levee.AdapterLifetime lifetime) -> void`
- `Lifetime { get; } -> Levee.AdapterLifetime`
- `Name { get; } -> string?`
- `Port { get; } -> System.Type!`

**`Levee.LeveeAnsweredAttribute`**: Generated in a test project: one per status a test answers on a vendor's wire (`AddLeveeVendorWire`).

- `LeveeAnsweredAttribute(string! provider, int status) -> void`
- `Provider { get; } -> string!`
- `Status { get; } -> int`

**`Levee.LeveeAssertedAttribute`**: Generated in a test project: one per code a test asserts an operation fails with (`Outcomes.Failed` on its send's result), the operation by its name and its type's full name.

- `Code { get; } -> string!`
- `LeveeAssertedAttribute(string! operation, string! type, string! code) -> void`
- `Operation { get; } -> string!`
- `Type { get; } -> string!`

**`Levee.LeveeClaims`**: The claims Levee's identity provider issues and its generated mapping reads: Levee's vocabulary, never the app's.

- `const Access = "levee_access" -> string!`: An access word a client's or a key's credential was issued, one claim each: what the dispatcher holds it to.
- `const Caller = "levee_caller" -> string!`: Which `Caller` it was issued to: `person`, `staff`, `client`, `parent_client`, `platform`, `guest`, `delegate`, `staff_delegate` or `parent_delegate`.
- `const Client = "levee_client" -> string!`: A delegate's client: the id of the third-party client acting for the member, or for the staff who connected it.
- `const Holder = "levee_holder" -> string!`: The holder a key was issued for (a source, an agent), its caller then that holder inside its scope; none for a key of the scope's own.
- `static Of(Levee.Caller caller) -> string!`: `Caller` as the claim writes it.
- `const Parent = "levee_parent" -> string!`: A parent's client's parent, the one it was registered at; a parent's delegate's, the one its member consented at (an organization's id).
- `const Scope = "levee_scope" -> string!`: A client's scope key, the one it was registered for; a guest's, its own partition.
- `const SessionId = "sid" -> string!`: The provider's sign-in a person's, staff's or guest's token came from (OpenID Connect's `sid`): the same across its refreshes, another for each sign-in; a device's approval is a session of its own.
- `const Subject = "sub" -> string!`: Who the token was issued to, an opaque id: a user's or a client's.

**`Levee.LeveeComposedModuleAttribute`**: Generated: a Levee module the composition root composes, by name and schema version, and the ports it provides, which the CLI reads from its build.

- `LeveeComposedModuleAttribute(string! name, int schema, params System.Type![]! provides) -> void`

**`Levee.LeveeContractAttribute`**: Generated: one per operation the assembly declares, its contract as the wire holds it (each member's name, type, nullability and default, at every depth, and whether a key's retry is answered what was kept), for `dotnet levee catalog` to read from the build without running it. The generator alone knows what the source declares; metadata loses a reference's nullability.

- `Contract { get; } -> string!`: The contract as the catalog's JSON: the input, the result, and every type they reach.
- `LeveeContractAttribute(System.Type! operation, string! contract) -> void`
- `Operation { get; } -> System.Type!`

**`Levee.LeveeCredentialAttribute`**: Generated: one per `CredentialAttribute` record of the assembly, whose printing Levee's generator wrote with its secrets left out, so a project that seals it from another assembly knows it prints so (LEVEE125).

- `LeveeCredentialAttribute(System.Type! type) -> void`
- `Type { get; } -> System.Type!`

**`Levee.LeveeErrors`**: The codes Levee fails with itself. Any operation may fail with these, besides those it declares.

- `const AccessBeyondIssuer = "access.beyond_issuer" -> string!`: A key would get an access word its issuer lacks (what a member's roles grant, a key's own access): nothing was issued.
- `const AccessNotGranted = "access.not_granted" -> string!`: The caller's credential (an API key, a registered client) lacks the operation's access word: nothing was read. Asked once the access policy grants the call, so it holds whatever the policy grants; a call the policy refuses is its refusal. A credential's call asking for what only a person's own session reaches (their consents, `IConsents`) is refused it too, its write rolled back.
- `const AccessReserved = "access.reserved" -> string!`: A key or a client would get an access word of Levee's own operations' (under `levee.`), which no credential is issued, whoever asks: nothing was issued.
- `const AccessUnassignable = "access.unassignable" -> string!`: A role a tenant defines would grant an access word the app doesn't let a tenant hand out (`Assignable`), or none: nothing was written.
- `const AccessUnknown = "access.unknown" -> string!`: A key would get an access word no operation declares, or none: nothing was issued.
- `const AccountEnded = "account.ended" -> string!`: A membership asked for a subject whose account was ended (`ICallerAccount.EndAsync`): a grant, an acceptance, a founding or the Tool's, whichever waited on the ending. Nothing was changed; the subject never comes back.
- `const AccountPersonOnly = "account.person_only" -> string!`: An account's ending (`ICallerAccount.EndAsync`, or `JudgeAsync` before it) asked for by a caller that isn't a person ending their own, signed in with their own token and sending the write themselves: a third-party client acting for them, staff, a guest, a key or a server's client, a job or a process run for them, a write sent from inside another, an assistant's or an MCP call. Nothing was changed.
- `static All { get; } -> System.Collections.Generic.IReadOnlySet<string!>!`
- `const AnswersOnce = "operation.answers_once" -> string!`: An operation that answers once, subscribed to: send it.
- `const AntiforgeryInvalid = "antiforgery.invalid" -> string!`: A request other than a GET without its page's antiforgery token, or with a stale one (a sign-in since): reload the page.
- `const ApprovalRequired = "approval.required" -> string!`: The operation is destructive, and no person approved this very call (its operation, its whole input, its caller): nothing was done. The message carries the receipt a person approves it by, where the app composes an approval.
- `const CallerChanged = "live.caller_changed" -> string!`: A live page's stream ended: the browser's caller changed (signed out, or in as another). The page loads again as whoever is signed in.
- `const CallerUnconfirmed = "caller.unconfirmed" -> string!`: A stream's caller couldn't be rechecked (an identity lookup failed or timed out): open it again.
- `const CallerUnscoped = "scope.caller" -> string!`: A caller-scoped operation's caller carries no scope.
- `const Cancelled = "operation.cancelled" -> string!`: The caller cancelled before the end: rolled back. What `IOperationOutcome` is told.
- `const Conflict = "conflict" -> string!`: A duplicate the store refused: what a repeated `Idempotency.Conflicts` write gets.
- `const ConstraintViolation = "store.constraint" -> string!`: A check, foreign key or trigger refused the change: repeating it can't help.
- `const Contention = "store.contention" -> string!`: Transactions collided (a serialization failure, a deadlock, a lock waited on past its bound): try again.
- `const CredentialExpired = "stream.credential_expired" -> string!`: The access token a stream opened with expired, and nothing it was issued under ended: open it again with a fresh one, from the last position it handed where it resumes.
- `const DeviceDenied = "device.denied" -> string!`: The person denied the device's sign-in: it isn't signed in.
- `const DeviceExpired = "device.expired" -> string!`: The sign-in code expired unanswered: start the sign-in again.
- `const EffectInFlight = "effect.in_flight" -> string!`: Another run holds the effect's key: try again.
- `const EffectMayHaveActed = "effect.may_have_acted" -> string!`: May have acted, unseen: a discard or an operator settles it.
- `const FlagOff = "flag.off" -> string!`: The operation is behind a flag (`GatedAttribute`) that's off for the partition it runs in: its plan doesn't turn it on, or the platform turned it off there.
- `const GuestElsewhere = "scope.guest" -> string!`: An `IGuestPrincipal`'s work beyond its own partition and what's in no one's: nothing was read, whatever the access policy grants.
- `const GuestKeyMissing = "guest.key_missing" -> string!`: The request that would start a guest carries no key of its form's (`<GuestKey />`, or an `HxForm`'s), or no antiforgery cookie to tie it to its browser: nothing was made, since a resubmission couldn't be told from a second visitor.
- `const GuestRefused = "guest.refused" -> string!`: The provider refused the visitor a guest: the app's sign-in decision, or its attestation, said no.
- `const GuestUnavailable = "guest.unavailable" -> string!`: The provider couldn't make the visitor a guest just now (out of reach, failing, or its decision unanswered), or the guest an earlier try made is back in the browser with its token's refresh unanswered: try again. A start that just reserved its guest's credential and may be sent again (never a try sent again already, nor one sent before a sign-out), answered by `LeveeResults.Failure`, is a 307 instead, sending the form again once with its query marked `levee_reserved`.
- `const GuestsTooMany = "guest.too_many" -> string!`: The visitor's address started its hour's guests already (the provider's `GuestsPerAddressPerHour`): try again after `Error.RetryAfter`. 429 over HTTP: the visitor's own rate, not the provider down.
- `const HolderElsewhere = "scope.holder" -> string!`: A holder where none may be: a caller held to one (`IHeldPrincipal`) outside its own scope's key or reaching every holder (`Holders.Any`), an input naming one (`IHeldOperation`) sent by anyone but the platform, or named outside a partition; or a stream's caller now holding another. Nothing was read.
- `const IdempotencyMismatch = "idempotency.mismatch" -> string!`: The key was sent before with other input: a key names one request.
- `const IdempotencyReplayed = "idempotency.replayed" -> string!`: The key's request was done already, its result not kept: it carries a secret, shown once.
- `const InboundAttemptsSpent = "inbound.attempts_spent" -> string!`: A vendor's delivery whose attempts were spent on failures that may pass: kept, and replayable.
- `const InboundBindingChanged = "inbound.binding_changed" -> string!`: A delivery whose connection is gone or rebound since it was accepted (reassigned, moved scope): never processed as its holder now.
- `const InboundFilterBusy = "inbound.filter_busy" -> string!`: A read a source's filter sent past the lookups its source's filters may have running at once: the delivery is kept without the filter's decision.
- `const InboundHandedElsewhere = "inbound.handed_elsewhere" -> string!`: A platform-bound delivery handed to a partition after writing at the platform's level, or to another than an earlier attempt: it goes to one partition, once, so it ends refused.
- `const InboundUndecided = "inbound.undecided" -> string!`: A delivery found what decides its next step undecided (no project takes the conversation): tried later, nothing recorded.
- `const InboundUnreadable = "inbound.unreadable" -> string!`: A delivery whose payload isn't its source's record, or names no event: kept, not processed.
- `const Internal = "internal" -> string!`: The operation threw: a bug, logged under the error's trace.
- `const InvalidIdempotencyKey = "idempotency.invalid_key" -> string!`: A key that isn't one (empty, over 255 characters, a control character), or any from an anonymous caller: a key is a signed-in caller's.
- `const InvalidInput = "input.invalid" -> string!`: Input malformed, mistyped or missing a member, or refused by its validation; the error's fields say where.
- `const InvalidValue = "store.invalid_value" -> string!`: A value its column's type refuses (not of the type, as a scope key not the policy's uuid; out of range; too long). SQL's other data exceptions are the query's bug.
- `const InvitationAnotherAddress = "invitation.another_address" -> string!`: An acceptance that names its invitation (`IAcceptsInvitation`, the id its email linked to) found it pending to an address the person doesn't hold: they're signed in as another account. Its message names the invited address masked; nothing was read or joined.
- `const JobDeadlinePassed = "job.deadline_passed" -> string!`: The job's `JobOptions.Deadline` passed: not run, and none of it that changes a vendor sent. Repeating it can't help.
- `const LastOwner = "scope.last_owner" -> string!`: It would leave no holder of the top role (the first `LeveeOptions.Membership` declares), in a partition or at a parent's level: a change that takes it from its last holder, revoking them included, or a lesser role granted where no one holds it yet. Nothing was written.
- `const NotAMember = "scope.member" -> string!`: An `IMemberPrincipal`'s work for a partition it isn't a member of as the unit of work opened: nothing was read.
- `const NotImplemented = "not_implemented" -> string!`: A generated handler not written yet.
- `const ParentElsewhere = "scope.parent" -> string!`: An `IParentScopedPrincipal`'s work for a partition not under its parent as the unit of work opened, or where no parent holds it: nothing was read. Or a call counted by its parent's quota (`QuotaBy.Parent`) where it runs under none: nothing was counted, and its handler didn't run.
- `const ParentHeld = "scope.parent_held" -> string!`: A parent's ending (`IMemberships.EndParentAsync`) refused while something Levee can't end with it still holds it: a partition under it whose only holder of the top role is the parent's, or a credential receipt still open for a client at it. Nothing was changed.
- `const PartitionEnded = "scope.ended" -> string!`: The partition was ended (`IMemberships.EndAsync`): nothing in it is read or written from then on, in any scope of it, by any caller; and the write that ended it grants, invites and issues nothing after. Its key never comes back. A job or a process of it ends with it, never attempted again.
- `const PartitionHeld = "scope.partition_held" -> string!`: A partition's ending (`IMemberships.EndAsync`) refused while something Levee can't end with it still holds it: the partition is under a parent, or a module keeping rows of it refuses (a credential receipt still open). Nothing was changed.
- `const ProviderConsentDiscontinued = "provider.consent_discontinued" -> string!`: A pending consent confirmed as continuing a consent (`ConfirmContinuingAsync`) that isn't the one standing: the connection disconnected or its grant retired, never consented to, or another consent standing. Nothing was confirmed, and the pending consent still waits: confirm it without the continuation, its poll cursors starting afresh, or reject it.
- `const ProviderConsentRequired = "provider.consent_required" -> string!`: The connection's OAuth grant can't be sent with: never consented to, disconnected, or spent (the vendor refused its refresh token, or a refresh may have reached it with no answer that could be kept). Nothing was sent, and nothing helps until the user consents again.
- `const ProviderConsentSuperseded = "provider.consent_superseded" -> string!`: A consent overtaken: its code delivered before (a callback twice), or the connection's consent changed while it, or a send under the one before, was under way. Nothing was exchanged or sent under the other; what stands is the other's.
- `const ProviderConsentUnknown = "provider.consent_unknown" -> string!`: No attempt of the caller's, begun in this scope for this provider, waits for that consent's callback: never begun, finished already, ended, begun again since, disconnected, or another's. Nothing was spent; the user begins again.
- `const ProviderCredentialRefused = "provider.credential_refused" -> string!`: A vendor refused the call's credential (revoked, disabled, refused again once had afresh): nothing helps until the platform fixes the connection's credential.
- `const ProviderCredentialUnavailable = "provider.credential_unavailable" -> string!`: The key ring's store (or its KMS) didn't answer for the sealed credential's key: nothing was sent; try again once it answers.
- `const ProviderCredentialUnreadable = "provider.credential_unreadable" -> string!`: The sealed credential doesn't open under its own row (copied, altered, its key gone from the ring), or lacks or can't carry a member the send needs: nothing was sent; nothing helps until the tenant enters it again.
- `const ProviderDestinationRefused = "provider.destination_refused" -> string!`: A tenant's endpoint resolved, as the send connected, to an address a tenant may not reach (loopback, private, link-local, cloud metadata): nothing was sent; nothing helps until it points elsewhere.
- `const ProviderEndpointRefused = "provider.endpoint_refused" -> string!`: A tenant's endpoint URL (`TenantEndpoint.Of(url)`) the platform won't send to (not https, user info or a fragment, an IP literal a tenant may not reach): the tenant gives another.
- `const ProviderRateLimited = "provider.rate_limited" -> string!`: A vendor's rate limit (429): try again after `Error.RetryAfter`, when it said.
- `const ProviderRequestTooLarge = "provider.request_too_large" -> string!`: A document's body (`ProviderContent`) larger than its provider holds for a call (`ProviderOptions.MaxRequestBytes`): nothing was recorded or sent, and repeating it can't help.
- `const ProviderUnavailable = "provider.unavailable" -> string!`: A vendor unreachable, never had the request whole (408), failed (5xx) or too slow: try again, after `Error.RetryAfter` when it said. Every vendor action is safe to send again, by nature or by its key.
- `const ProviderUnexpectedResponse = "provider.unexpected_response" -> string!`: A vendor answered outside its contract (a status its action doesn't read, a body not its record): repeating can't help.
- `const QuotaExceeded = "quota.exceeded" -> string!`: The operation's `QuotaAttribute` is spent this window: try again after `Error.RetryAfter`. 429 over HTTP: the caller's own rate, not the platform down.
- `const ReceiptUnavailable = "credential.receipt_unavailable" -> string!`: No receipt here that the caller may redeem: unknown, another's, redeemed, cancelled, lapsed, or its delegate's consent withdrawn, alike. Nothing was made.
- `const RoleAtParent = "role.at_parent" -> string!`: A role defined from a partition's write where the partition is under a parent, whose roles are defined at its level: nothing was written.
- `const RoleHeld = "role.held" -> string!`: A role a tenant defined removed while a member it reaches holds it, or a pending invitation there names it: nothing was written.
- `const RoleRefused = "scope.role" -> string!`: None of the member's roles grants the access (`LeveeOptions.Membership`): nothing was read.
- `const RoleTaken = "role.taken" -> string!`: A role a tenant defines named as another role its home has already: nothing was written.
- `const RoleUnknown = "role.unknown" -> string!`: A role a tenant defined (`TenantRole`) asked for where it isn't one: not homed at the partition or its parent, or at the parent's level not the parent's, or deleted; or an invitation accepted that names such a role, which stays pending. Nothing was written.
- `const ScopeMissing = "scope.missing" -> string!`: An input-scoped operation's scope key is missing or blank.
- `const ScopeUndeclared = "scope.undeclared" -> string!`: No scope declared, or several: the contract is wrong (LEVEE106).
- `const ScopeViolation = "scope.violation" -> string!`: A write outside the unit of work's scope.
- `const SessionUnavailable = "session.unavailable" -> string!`: The session's token expired and the provider couldn't refresh it just now (out of reach, failing, or a guest's merge undecided): the session is kept until its own end, and the next request asks again.
- `const SignInAddressInvalid = "sign_in.address_invalid" -> string!`: The address a first-party sign-in is asked to send a code to is neither an email nor a phone number (`+` and 8 to 15 digits), or its kind of code isn't one the provider sends: nothing was sent.
- `const SignInCodeExpired = "sign_in.code_expired" -> string!`: No code is live for this browser's challenge: it expired, was used, its tries are spent, or none was asked for in this browser. Fix: send a new code (`SendSignInCodeAsync`); no wait makes this one work again.
- `const SignInCodeWrong = "sign_in.code_wrong" -> string!`: The code isn't the one live for this browser's challenge (mistyped, or a newer send replaced it): try it again (a few tries a challenge), or send a new one.
- `const SignInElsewhere = "sign_in.elsewhere" -> string!`: The address signs in at the provider (routed to an external login): send the browser to the web's sign-in, which goes there. Nothing was sent or spent.
- `const SignInGuestMoved = "sign_in.guest_moved" -> string!`: The browser's guest went to the person an earlier sign-in on this browser proved: sign in as them, or sign out. No one was signed in over it.
- `const SignInGuestRefused = "sign_in.guest_refused" -> string!`: The app's `Guests(...)` operation refused to move the guest's work to the person: no one was signed in, and the guest is kept.
- `const SignInRefused = "sign_in.refused" -> string!`: The provider refused the sign-in: the app's sign-in decision said no, the account can't sign in (locked out, or the address isn't one it signs in by), or the web isn't a first-party client. No one was signed in; a guest the browser held by its claim alone, given back as the code was asked for, is the browser's again, its cookie and the page's token with it.
- `const SignInSessionChanged = "sign_in.session_changed" -> string!`: The browser's session changed since its code was sent (signed out, or another guest or person since): no one was signed in here. Send a new code from where the browser is now: a change seen only as the session was written finds the verification spent already, the tokens it issued asked to be revoked.
- `const SignInSignedIn = "sign_in.signed_in" -> string!`: Someone is signed in on this browser already: sign them out first. Nothing was redeemed.
- `const SignInTooMany = "sign_in.too_many" -> string!`: The visitor's address asked for its hour's challenges: try again after `Error.RetryAfter`. 429 over HTTP: the visitor's own rate. (A code whose tries are spent is `LeveeErrors.SignInCodeExpired`: a new code, not a wait.)
- `const SignInUnavailable = "sign_in.unavailable" -> string!`: The provider couldn't be asked, or couldn't answer just now (its decision unanswered, a guest's move unsettled): try again.
- `const SignInUninvited = "sign_in.uninvited" -> string!`: Sign-in is invite-only (`o.SignIn.InviteOnly()`) and the address just proved has no account, and no pending invitation names it: no account was made. Sign in with the address the invitation was sent to.
- `const SignInVerificationInvalid = "sign_in.verification_invalid" -> string!`: The verification is spent, expired, another browser's or another client's: verify the address again. Nothing was signed in.
- `const StaffConnectionQueued = "staff.connection_queued" -> string!`: A client staff connected asked for work that runs later (a job): nothing was queued. A staff connection is held to its consent and its grant as each call is made, and queued work would run where neither is read.
- `const StaffOnly = "access.staff_only" -> string!`: A module of Levee's own declares the operation the platform's staff's alone, and the caller isn't staff, nor did the app open the operation to it (`o.BeyondStaff<TOperation>()`): nothing was read.
- `const Stale = "store.stale" -> string!`: An update or delete found no row: changed first (a concurrency token), or hidden from the scope by row-level security. Nothing was written; repeating it as is can't help.
- `const StoreUnavailable = "store.unavailable" -> string!`: The store unreachable, or timed out: try again.
- `const Streams = "operation.streams" -> string!`: A subscription, sent: subscribe to it.
- `const Taken = "scope.taken" -> string!`: A founding write (`Joins = Join.Found`) for a partition with a member or an audited write: nothing was read or written.
- `const Unauthenticated = "unauthenticated" -> string!`: No credentials, or ones the platform doesn't accept.
- `const UndeclaredWrite = "effects.undeclared" -> string!`: A write in a read-only unit of work: the contract or the handler is wrong.
- `const Uninvited = "scope.uninvited" -> string!`: An acceptance (`Joins = Join.Invited`) no pending invitation to the person's verified addresses matches (none, expired, revoked, declined, accepted): nothing was read.
- `const UnknownOperation = "operation.unknown" -> string!`: No such operation in the catalog, or none a client may call.
- `const Unreachable = "platform.unreachable" -> string!`: A client couldn't reach the platform, or what answered wasn't it (a proxy's error page): try again.
- `const ViewChanged = "stream.view_changed" -> string!`: A resumable stream's caller now sees another view of it than it opened with (another role where it reads): open it again, which reads what is whole, the reader told to discard what it holds.
- `const WebhookEventUnknown = "webhooks.event_unknown" -> string!`: An endpoint subscribed to an event name the catalog doesn't publish to a tenant: no write operation's event, nor an event the app declares (`[ProductEvent]`). Nothing was subscribed.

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

**`Levee.LeveeInboundServiceCollectionExtensions`**

- `static AddLeveeInbound<TSource, TRecord>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, string! name, System.Action<Levee.InboundOptions!>! configure) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`

**`Levee.LeveeJson`**: The wire format. Strict on what's sent (unknown members and missing required parameters are refused), and, on what's answered, tolerant of a member a caller doesn't know yet.

- `static Options { get; } -> System.Text.Json.JsonSerializerOptions!`: The contract wire: strict (unknown members refused, nullability and required parameters respected, every member written, numbers as numbers), enums by name, and a value's own JSON its value object's. Nothing configures it: every schema Levee shows is this wire's, so a setting changed would make each of them a promise the wire breaks. What's answered is read with `LeveeJson.Answers`, this wire but for a member its reader doesn't know.

**`Levee.LeveeMapsAttribute`**: Generated: one per status a vendor action reads its answer by (`HttpStatusCode.UnprocessableEntity => ...`), for a test project to answer each on the vendor's wire (LEVEE127) and `dotnet levee catalog` to read from the build.

- `Action { get; } -> string!`
- `LeveeMapsAttribute(string! provider, string! action, int status) -> void`
- `Provider { get; } -> string!`
- `Status { get; } -> int`

**`Levee.LeveeMeters`**: Registered by the generated composition for each `MeterAttribute`; refused by hand (LEVEE020).

- `static Declare(Microsoft.Extensions.DependencyInjection.IServiceCollection! services, string! name, string! unit, bool recorded, string! declarer) -> void`

**`Levee.LeveeModule`**: A module of Levee's own: a package of Levee's (its schema, its services, its options) composed into an app by one reference, as an app's own module is. Only Levee's packages derive one: they ship in lockstep with it and reach what it keeps internal, so no contract has to hold across releases. An app never names one: the composition root's generated `LeveeComposition.Modules` lists those it composes.

**`Levee.LeveeModuleAttribute`**: Declares the Levee module a package holds, read by the generator in each composition root that references the package: its type, its name, its schema's version (0 for none), and the ports of Levee's core it provides, as constants the build reads without running its code. Written by Levee's own packages; an app's is the generator's (LEVEE020).

- `LeveeModuleAttribute(System.Type! module, string! name, int schema = 0) -> void`
- `Provides { get; set; } -> System.Type![]!`: The ports of Levee's core the module provides (`Provides = [typeof(IInvitations)]`): what core and the generator ask for where something needs one composed, never its name.

**`Levee.LeveeModuleHostAttribute`**: Declares the Host side of the Levee module named `module`: what only a Host serves (its endpoints, its authentication, its middleware), referenced by a Host, which activates it with the package's `Add…` and maps it with its `Map…` (LEVEE196), its module composed (LEVEE198); a Tool may reference it too, for the module's owner verbs, and nothing else may (LEVEE002). Written by Levee's own packages.

- `LeveeModuleHostAttribute(string! module) -> void`

**`Levee.LeveeModuleOptions`**: The options a Levee module is configured with in code, where the app composes its operations (`AddLeveeOperations(configuration, o => o.<Module>(...))`): one instance per type, kept on `LeveeOptions` and read by the module as it registers. Derived by Levee's own modules alone.

**`Levee.LeveeOptions`**

- `AppVersion { get; set; } -> string?`: The release writing the audit and product events: the entry assembly's informational version by default, so a fact says which build made it, during a rolling deploy too.
- `BeyondStaff<TOperation>() -> Levee.LeveeOptions!`
- `CredentialLeads(Levee.CredentialLeads! leads) -> Levee.LeveeOptions!`: The leads the credentials the app hands out are written with (an API key's, a registered client's, a third party's client's), each kind's current lead issued and its retired ones still read, declared once (`levee new`'s `<App>Credentials.Leads`). The database lists the same, which the owner writes after migrating, `LeveeSchema.CredentialLeads`: its Tool from that declaration, or a migration where the app's migrations write them instead. A Host whose leads differ doesn't start, nor one that reads a kind it declares none for (API keys, clients registered at `connect/register`); a credential issued with none is refused at the call.
- `CredentialOpeningTimeout { get; set; } -> System.TimeSpan`: How long the `ICredentialOpenings`, together, have to be told of an opening. Nothing that opened it waits: past it, they're cancelled, logged, and left running.
- `IdempotencyKeyLifetime { get; set; } -> System.TimeSpan`: How long a write's idempotency key holds, counted from just before its commit (what runs at COMMIT, a deferred constraint, runs inside it): a retry within it gets the first result back; one after it runs as a new request. A process's step's key isn't held to it: it's kept while the process's job's row is in Oxbow's table, in any state.
- `LeveeOptions() -> void`
- `Membership(System.Action<Levee.MembershipRoles!>! roles) -> Levee.LeveeOptions!`: Declares, once, the roles a partition's members (`IMemberPrincipal`) hold and the access words each grants: a member runs a partition's operation only where one of their roles grants its access. The first role is the top one, which no change leaves a partition without.
- `OutcomeTimeout { get; set; } -> System.TimeSpan`: How long the `IOperationOutcome` recorders, together, have to record how an operation ended: built, recording and disposed. The caller waits for them, after the commit too, so past it they're cancelled, logged, and left running, unawaited.
- `Paths { get; } -> Levee.LeveePaths!`: Where the Host maps what Levee serves over HTTP: its operations and its health.
- `RefuseUndeclaredErrors { get; set; } -> bool`: A handler failing with a code its operation doesn't declare is a bug, answered `internal`, rather than only logged. For tests, where every path an assertion takes is checked against the contract; production keeps the code.
- `SubscriptionKeepAlive { get; set; } -> System.TimeSpan`: How often a projection streaming a subscription writes something, so an idle proxy doesn't close it.
- `SubscriptionRecheck { get; set; } -> System.TimeSpan`: How often a projection checks again that a subscription's caller may still read it (a revoked key, a lost membership), ending the stream when not: a subscription is authorized as it opens, and may outlive that.
- `SubscriptionResume { get; set; } -> System.TimeSpan`: How long a position a resumable subscription's stream hands its reader holds (`IResumableSubscriptionHandler`): one older opens the stream anew, the reader told to discard what it holds. A source that keeps its changes for less says so itself, as its replay can't reach a position.

**`Levee.LeveeOwnerPlan`**: What the owner's deploy step grants for the modules an app composes, read from the very registration its Hosts compose with: each drain's role, by the login its declaration names (`d.Login`). A login merely present in the settings grants nothing.

- `DrainLogins { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`: Each login a composed module's options name for a drain's role, once, in order.
- `static Of(Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.LeveeOwnerPlan!`: The plan of the app's registration in `services`: the Tool calls the Composition's registration on a collection of its own (`new ServiceCollection().Add<YourApp>(configuration, environment)`), as a Host does, and reads it here; nothing is built or started.

**`Levee.LeveePaths`**: Where a Host maps what Levee serves over HTTP, each a path of its own under the Host's mount (its request's path base, a proxy's `X-Forwarded-Prefix`), read by the call that maps it.

- `Live { get; set; } -> string!`: Whether the process answers (`MapLeveeHealth`): an orchestrator's liveness probe.
- `Operations { get; set; } -> string!`: The operations (`MapLeveeOperations`): the catalog at the path, each operation beneath it. A client's `LeveeClientOptions.Prefix` names the same.
- `Ready { get; set; } -> string!`: Whether the Host is ready for traffic (`MapLeveeHealth`): an orchestrator's readiness probe, a load balancer's check.

**`Levee.LeveeProcessAttribute`**: Generated: one per process the assembly runs (an `IProcess`), what its job keeps as the catalog shows it: its input, read strictly on every run, and each step's recorded result, read tolerantly, for `dotnet levee catalog` to publish and `diff` to hold across a deploy that a run outlives.

- `Contract { get; } -> string!`: What it keeps as the catalog's JSON: its input, its steps by name, and every type they reach.
- `Input { get; } -> System.Type!`
- `LeveeProcessAttribute(System.Type! input, string! contract) -> void`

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

**`Levee.LeveeSentAttribute`**: Generated in a test project: one per operation a test sends through the dispatcher, by its name and its type's full name, so a catalog credits only the operation it serves, not another app's of the same name.

- `LeveeSentAttribute(string! operation, string! type) -> void`
- `Operation { get; } -> string!`
- `Type { get; } -> string!`

**`Levee.LeveeServesAttribute`**: Generated on a composition root (the Composition project, or a Host that composes itself): the operations its catalog holds, which a host built on it serves. What `dotnet levee catalog` publishes, where a reference alone would also count a Contracts project the host only calls.

- `LeveeServesAttribute(params System.Type![]! operations) -> void`
- `Operations { get; } -> System.Collections.Generic.IReadOnlyList<System.Type!>!`

**`Levee.LeveeServiceCollectionExtensions`**

- `static AddLevee(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Levee.OperationCatalog! catalog, System.Action<Levee.LeveeOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`: The pipeline over `catalog`. Called by the generated `AddLeveeOperations`, which also registers every handler; the app adds its `IAccessPolicy` and a unit of work (`AddLeveePostgres`).
- `static AddLeveeComposition(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Levee.OperationCatalog! catalog, System.Action<Levee.LeveeOptions!>? configure, Microsoft.Extensions.Configuration.IConfiguration? configuration, System.Collections.Generic.IReadOnlyList<Levee.LeveeModule!>! modules) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`: As `LeveeServiceCollectionExtensions.AddLevee`, with the Levee modules the root composes, each registered once after the app's options: the generated `AddLeveeOperations`'s, never the app's (LEVEE020).
- `static AddLeveePart(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Collections.Generic.IEnumerable<Levee.OperationDescriptor!>! operations) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`: More operations in the catalog: a test's own, on top of the app's composition. The catalog is the sum of every part; a name in two parts fails when it's first resolved.
- `static AddLeveePart(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Collections.Generic.IEnumerable<Levee.OperationDescriptor!>! operations, System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string!, string!>>! words) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`: More operations in the catalog, and the access words' lines their project declares (`AccessWordAttribute`), judged with every other part's: a word described in two parts fails when the catalog is first resolved.

**`Levee.LeveeSettingsAttribute`**: Generated: one per settings record in the assembly, with the keys of its secrets, which no committed file may set (LEVEE037).

- `LeveeSettingsAttribute(string! section, params string![]! secrets) -> void`
- `Secrets { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `Section { get; } -> string!`

**`Levee.LeveeStaffCredential`**: Makes the generated mapping's (`LeveeSignIn.Principal`) staff and staff delegates of the credential Levee's own authentication validated for the very result being mapped, never of claims. Called by that mapping alone; a call written by hand is refused at build (LEVEE020).

- `static Validated(System.Security.Claims.ClaimsPrincipal! user, System.Func<string!, string?, Levee.Principal?>? staff, System.Func<string!, string!, System.Collections.Generic.IReadOnlySet<string!>!, Levee.Principal!>? delegated, out Levee.Principal? principal) -> bool`: Whether the mapping of `user` is decided here: where a Levee entry point maps one credential its own authentication validated, `user` must be the copy of that credential the entry point handed out, and staff or a staff delegate is made of it alone (`staff` of its subject and sign-in, `delegated` of its subject, client and words, a delegate bound to its connection); any other user there is no one. Elsewhere, claims that name staff or a staff delegate are no one. Not decided (false): the claims of `user` make the caller.

**`Levee.LeveeTakesAttribute`**: Generated: one per type of the assembly taking a port a module of Levee's own provides (`port`), by its name, for the composition root to refuse where it composes no module providing it (LEVEE235).

- `LeveeTakesAttribute(System.Type! port, string! type) -> void`

**`Levee.LeveeTelemetry`**: What an app's exporter subscribes to: Levee's spans and metrics, through .NET's own `ActivitySource` and `Meter`, so no OpenTelemetry package is Levee's to depend on. With OpenTelemetry's SDK: `tracing.AddSource(LeveeTelemetry.ActivitySourceName)` and `metrics.AddMeter(LeveeTelemetry.MeterName)`.

- `const ActivitySourceName = "Levee" -> string!`: The name of `Dispatcher.Source`: a span for every operation sent, subscription opened and stream rechecked.
- `const MeterName = "Levee" -> string!`: The name of Levee's meter: `levee.operation.duration`, in seconds, by operation, how it came and how it ended; a quota's takes, a kept read's writes and billed sends, each counted by names the app declares.

**`Levee.ListingContext`**: Who a listing is for, and where its admissions read (`IAdmission.ListsAsync`). A listing has no input, so its scope is the place its request names, which only a member names (`GET /ops?scope=`, `?parent=`), else the caller's own: an `IScopedPrincipal`'s key, an `IParentScopedPrincipal`'s parent, otherwise none (`WorkScope.Unscoped`, what every scope shares). It's no operation: what reads only within one (`IBilledSends`) refuses here.

- `ListingContext(Levee.Principal! principal, Levee.WorkScope! scope) -> void`
- `Principal { get; } -> Levee.Principal!`
- `Scope { get; } -> Levee.WorkScope!`

**`Levee.Membership`**: A partition the caller is a member of, and the roles they hold there; or at `ScopeLevel.Parent` a parent, `Partition` its key.

- `Level { get; init; } -> Levee.ScopeLevel`: Whether it's a partition's membership or a parent's, which reaches every partition under it.
- `Membership(string! Partition, System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>! Roles) -> void`
- `Partition { get; init; } -> string!`
- `Roles { get; init; } -> System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>!`

**`Levee.MembershipRole`**: A role a member holds in a partition, or at a parent's level: one `LeveeOptions.Membership` declares, a `DeclaredRole`, by its name, written as its name where a role is asked for (`GrantAsync(subject, ["owner"], ct)`); or one a tenant defined (`ITenantRoles`), a `TenantRole`, by its id.

- `virtual EqualityContract { get; } -> System.Type!`
- `MembershipRole(Levee.MembershipRole! original) -> void`
- `virtual PrintMembers(System.Text.StringBuilder! builder) -> bool`
- `static implicit operator Levee.MembershipRole!(string! declared) -> Levee.MembershipRole!`

**`Levee.MembershipRoles`**: The roles a partition's members hold, each with the access words it grants, declared once (`LeveeOptions.Membership`). The first declared is the top role: no change leaves a partition without a holder.

- `Assignable(params string![]! access) -> Levee.MembershipRoles!`: Lets a role a tenant defines (`ITenantRoles`) grant each of `access`, operations' access words: a tenant's role grants none but these, and one taken off stops granting through every role at once.
- `MembershipRoles() -> void`
- `Role(string! role, params string![]! access) -> Levee.MembershipRoles!`: Declares `role`, granting each of `access` (operations' access words).

**`Levee.MeterAttribute`**: A meter an adapter records usage on (`IUsage`): its name, the unit its quantities are in, and whether each report is recorded durably. Declared on the adapter-side class that records it (an Adapter or Infrastructure project's), where the vendor's units are known: the names are a bounded set the catalog lists and a metric is dimensioned by (LEVEE145).

- `MeterAttribute(string! name, string! unit) -> void`
- `Name { get; } -> string!`
- `Recorded { get; set; } -> bool`: Each report is a row committed in a transaction of its own beside the operation's (`IUsageRecords`), so neither its rollback nor a crash after it takes back what the vendor already counted. Unset, a report is observed alone: a `usage` product event and the `levee.usage` metric, nothing written.
- `Unit { get; } -> string!`

**`Levee.OAuthConsentCallback`**: The vendor's answer at a consent's callback, as the mapping that checked it hands it on (`MapLeveeConsent`): the attempt, by its `OAuthConsentCallback.State` in its `OAuthConsentCallback.Scope`, and the code. The callback's operation carries it whole to `AuthorizationCode<TClient>.FinishAsync`, made by the mapping alone (LEVEE252).

- `Code { get; init; } -> string!`: The authorization code, spent once by Levee.
- `Holder { get; init; } -> string?`: The holder the consent was begun for (`Holders.Consent`): the finish's `IHeldOperation.HolderKey`; null for any other consent. Left out of its JSON where null, as a Host before it reads it.
- `OAuthConsentCallback(string! Scope, string! State, string! Code) -> void`
- `Scope { get; init; } -> string!`: The scope the attempt was begun in: the callback's operation's scope key.
- `State { get; init; } -> string!`: The attempt's `state`, as the vendor sent it back.

**`Levee.OAuthConsentRequest`**: What beginning a user's consent at a vendor answers (`AuthorizationCode<TClient>.BeginAsync`): where the browser goes, the `OAuthConsentRequest.State` it comes back with, the scope the callback's operation is sent in, and when the attempt ends. The attempt and its PKCE verifier stay in Levee's store; the begin `MapLeveeConsent` maps binds the browser to it.

- `Authorize { get; init; } -> System.Uri!`: The vendor's authorization request, made by Levee: its client, redirect URI, scope, state and PKCE challenge.
- `Callback { get; init; } -> System.Uri!`: The redirect URI the vendor sends the browser back to, as the request names it: the callback `MapLeveeConsent` maps, which the begin holds it to.
- `Holder { get; init; } -> string?`: The holder a person's consent was begun for (`Holders.Consent`), which its finish is sent for; null for any other consent. Left out of its JSON where null, as a client before it reads it.
- `OAuthConsentRequest(System.Uri! Authorize, string! State, System.Uri! Callback, string! Scope, System.DateTimeOffset Until) -> void`
- `Scope { get; init; } -> string!`: The scope the attempt was begun in, which its finish is sent in.
- `State { get; init; } -> string!`: The attempt's `state`, which the vendor sends back to the callback.
- `Until { get; init; } -> System.DateTimeOffset`: When the attempt ends, finished or not.

**`Levee.OAuthGrant`**: A user's consent at a vendor (OAuth 2.0's authorization code, and the refresh token it's exchanged for), kept by Levee for the connection it's on: a value of the app's connection aggregate, made once as the connection is with `OAuthGrant.New`, its column a UUID and its tokens sealed in Levee's own store, never on the row. An adapter consents to it, sends with it and disconnects it in the operation that loaded the connection. A connection made again, or given another `OAuthGrant.New`, starts with no consent.

- `static New() -> Levee.OAuthGrant!`: A grant no one has consented to yet, for a connection being made.

**`Levee.OperationAttribute`**

- `Access { get; } -> string!`
- `CallerScoped { get; set; } -> bool`: Runs in its caller's scope: the principal's (`IScopedPrincipal`), not one its input names. For a caller whose credentials carry the tenant. One of this, `IScopedOperation`, `OperationAttribute.Platform` or `OperationAttribute.Unscoped` (LEVEE106).
- `Destructive { get; set; } -> bool`: What it does can't be taken back (a deletion, a revocation, a replay): every call of it from outside (a person's, a client's, an agent's, over any surface) runs only once a person has approved that very call, its whole input and its caller, through the approval the app composes; refused `LeveeErrors.ApprovalRequired` otherwise. A write's alone, never a read's or a subscription's.
- `Effects { get; set; } -> Levee.Effects`: Only reads, unless declared: an undeclared write fails at the database.
- `EndsPartition { get; set; } -> bool`: Its write may end its partition, `IMemberships.EndAsync`, the one call that does: its unit of work holds the partition from every other write as it opens, so nothing commits into it between the ending and its commit. A partition's write, its input's or its caller's, that joins no one (LEVEE293).
- `Errors { get; set; } -> string![]!`: The codes its handler fails with, lowercase and dotted (`notes.too_long`): its contract, shown to every client. Levee's own (`LeveeErrors`) needn't be. A literal code the handler doesn't declare fails the build (LEVEE110).
- `Holders { get; set; } -> Levee.Holders`: `Holders.Any`: its unit of work reaches every holder's rows in its scope (`EnableScopeHolderIsolation`), declared, never the default, and refused to a caller that holds one. `Holders.Own`: its holder's and the unheld rows alone. `Holders.Consent`: a signed-in caller holding none consents for the holder its `IHeldOperation` input names, and does nothing else of the holder's.
- `Idempotency { get; set; } -> Levee.Idempotency`
- `Internal { get; set; } -> bool`: The platform's own: in the catalog and through the pipeline (authorized, scoped, audited) like any other, but never projected to a client (HTTP, MCP): no client can call it. `dotnet levee catalog`, which reads the catalog offline, lists it, marked internal. For what runs before there's a caller (sign-in) or for the platform alone.
- `Joins { get; set; } -> Levee.Join`: A person (`IMemberPrincipal`) who isn't yet a member of its partition joins it as its unit of work opens, before its handler runs: `Join.Found` as the top role of a partition no one holds, `Join.Invited` with the role an invitation to one of their verified addresses names. A partition's write, or for an invitation a write at the parent its input names (LEVEE129).
- `Level { get; set; } -> Levee.ScopeLevel`: `ScopeLevel.Parent`: runs at a parent's level, its caller's (`IParentScopedPrincipal`) or the one its input names (`IParentScopedOperation`), reading the parent's own rows and none of a partition's: never a subscription or `[Cached]`, and a write only where its input names the parent, a member's write of its own rows and memberships (LEVEE124); its scope's one declaration, in place of the four above (LEVEE106).
- `Name { get; } -> string!`
- `OperationAttribute(string! name, string! access) -> void`
- `Platform { get; set; } -> bool`: Acts across every scope: its unit of work sees every tenant's rows. An operator's, declared, never the default (LEVEE106): what touches no one's rows is `OperationAttribute.Unscoped`.
- `SignsIn { get; set; } -> bool`: Establishes who its caller is: a sign-in, sent from the Host as a principal made there, with the credential it checks in its input (a `SecretAttribute` member). Any other operation carrying a secret, sent that way, fails the build (LEVEE045): a link's token is the app's authentication's to turn into a principal, never a handler's to compare.
- `Summary { get; set; } -> string!`
- `Unscoped { get; set; } -> bool`: In no one's scope: its unit of work sees no tenant's rows, only what every scope shares (`LeveeSchema.Shared`). For what anyone may call that reads nothing of a tenant's: a health check, a public lookup.

**`Levee.OperationCatalog`**: Every operation the app offers. The dispatcher, the projections and the jobs all read this one list.

- `All { get; } -> System.Collections.Generic.IReadOnlyList<Levee.OperationDescriptor!>!`
- `Find(System.Type! inputType) -> Levee.OperationDescriptor?`
- `Find(string! name) -> Levee.OperationDescriptor?`
- `OperationCatalog(System.Collections.Generic.IEnumerable<Levee.OperationDescriptor!>! operations, System.Collections.Generic.IEnumerable<string!>? refusals = null, System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string!, string!>>? words = null) -> void`
- `OperationCatalog(System.Collections.Generic.IEnumerable<Levee.OperationDescriptor!>! operations, System.Collections.Generic.IEnumerable<string!>? refusals) -> void`
- `Refusals { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`: What any operation may be refused with before it runs: the access policy's and admissions' declared codes.

**`Levee.OperationCatalogPart`**: Operations a composition contributes to the catalog: the app's, then a test's own on top.

- `OperationCatalogPart(System.Collections.Generic.IReadOnlyList<Levee.OperationDescriptor!>! operations, System.Collections.Generic.IReadOnlyList<string!>? refusals = null) -> void`
- `Operations { get; } -> System.Collections.Generic.IReadOnlyList<Levee.OperationDescriptor!>!`
- `Refusals { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`

**`Levee.OperationContext`**

- `Access { get; } -> System.Collections.Generic.IReadOnlySet<string!>?`: The access words the caller may use here, as the unit of work found them opening, for a page hiding what it can't do: a member's (`IMemberPrincipal`) what their roles here grant together, of those some operation declares, held to what their credential was issued (a delegate's consent, a job's enqueuer's); any other caller's its credential's words. Null where nothing limits the caller: the access policy alone decides. It only tells: each call is still the policy's and the admissions'. A read that reads it isn't kept, nor any read it's part of, so no cached answer hands it to another caller.
- `Deadline { get; } -> System.DateTimeOffset?`: The latest time a send of its job's is handed to a vendor (`JobOptions.Deadline`), carried to what its handler sends; null outside a job that set one.
- `Descriptor { get; } -> Levee.OperationDescriptor!`
- `NewId() -> System.Guid`: A UUIDv7 at the operation's time, later than every one this operation made before it: ids minted in one operation share its one time, so a 42-bit counter in the version's sequence bits (RFC 9562's method 1, extended into the random bits) keeps them in creation order, and every one carries the operation's own time.
- `Now { get; } -> System.DateTimeOffset`: The operation's one time, at the store's precision (microseconds), so what's written reads back equal.
- `OperationContext(Levee.Principal! principal, Levee.OperationDescriptor! descriptor, Levee.WorkScope! scope, System.DateTimeOffset now) -> void`
- `Principal { get; } -> Levee.Principal!`
- `PrincipalAs<TPrincipal>() -> TPrincipal!`
- `Roles { get; } -> System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>!`: The roles the caller holds here, when it's a member (`IMemberPrincipal`), as the unit of work found them opening: in a partition its own there and those its parent's membership gives, together, any of them granting what it may do; at a parent's level its roles at the parent. Empty for every other caller and scope.
- `Scope { get; } -> Levee.WorkScope!`
- `Track<TEvent>(TEvent! productEvent) -> void`

**`Levee.OperationDescriptor`**: One operation's contract: what the pipeline enforces and every projection shows. Built by the generator.

- `Access { get; } -> string!`
- `Audited { get; } -> bool`
- `CallerScoped { get; } -> bool`: Runs in its caller's scope, the principal's, not its input's.
- `ConsentingForHolder() -> Levee.OperationDescriptor!`: It declares `Holders.Consent`, as the generator read it from the contract. Generated, never written by hand (LEVEE020).
- `static Create<TOperation, TResult>(string! name, string! summary, string! access, Levee.Effects effects, Levee.Idempotency idempotency, bool platform, bool internal = false, System.Collections.Generic.IReadOnlyList<System.Attribute!>? metadata = null, System.Collections.Generic.IReadOnlyList<string!>? errors = null, bool callerScoped = false, bool unscoped = false, bool resultNullable = false, Levee.ScopeLevel level = Levee.ScopeLevel.Partition) -> Levee.OperationDescriptor!`
- `static CreateJoining<TOperation, TResult>(string! name, string! summary, string! access, Levee.Effects effects, Levee.Idempotency idempotency, Levee.Join joins, bool internal = false, System.Collections.Generic.IReadOnlyList<System.Attribute!>? metadata = null, System.Collections.Generic.IReadOnlyList<string!>? errors = null, bool resultNullable = false, Levee.ScopeLevel level = Levee.ScopeLevel.Partition) -> Levee.OperationDescriptor!`
- `static CreateSubscription<TSubscription, TItem>(string! name, string! summary, string! access, bool platform, bool internal = false, System.Collections.Generic.IReadOnlyList<System.Attribute!>? metadata = null, bool callerScoped = false, bool unscoped = false, bool resultNullable = false) -> Levee.OperationDescriptor!`
- `Declares(string! code) -> bool`
- `Destructive { get; } -> bool`: A call from outside runs only once a person approved it (`OperationAttribute.Destructive`).
- `DestructiveCall() -> Levee.OperationDescriptor!`: It declares `OperationAttribute.Destructive`, as the generator read it from the contract. Generated, never written by hand (LEVEE020).
- `Effects { get; } -> Levee.Effects`
- `EndingPartition() -> Levee.OperationDescriptor!`: It declares `OperationAttribute.EndsPartition`, as the generator read it from the contract. Generated, never written by hand (LEVEE020).
- `EndsPartition { get; } -> bool`: Its write ends its partition (`OperationAttribute.EndsPartition`): `IMemberships.EndAsync` is called from it alone.
- `Errors { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`: The codes its handler fails with, as declared; Levee's own (`LeveeErrors`) come on top.
- `Get<TMetadata>() -> TMetadata?`
- `Holders { get; } -> Levee.Holders`: Whose held rows it reaches, as its contract declares (`OperationAttribute.Holders`).
- `HoldingResult(string! nulls) -> Levee.OperationDescriptor!`: Where its result takes null below its own place, as the generator read it from the contract (`!<?>`: a list whose items take null), which no type holds at run time. Generated, never written by hand (LEVEE020).
- `Idempotency { get; } -> Levee.Idempotency`
- `InputType { get; } -> System.Type!`
- `Internal { get; } -> bool`: The platform's own: never projected to a client.
- `Joins { get; } -> Levee.Join`: How a person who isn't yet a member joins its partition as its unit of work opens; `Join.None` for most.
- `Level { get; } -> Levee.ScopeLevel`: The level its scope is at: `ScopeLevel.Parent` runs at its caller's parent's.
- `Metadata { get; } -> System.Collections.Generic.IReadOnlyList<System.Attribute!>!`: The app's `OperationMetadataAttribute` attributes on the operation.
- `Module { get; } -> string?`: The module of Levee's own that contributes it (`LeveeModuleOperationAttribute`), or null for the app's own: what makes it the platform's staff's alone (`OperationDescriptor.StaffOnly`).
- `Name { get; } -> string!`
- `OfModule(string! module) -> Levee.OperationDescriptor!`: It's the module's, as the generator read it from the contract. Generated, never written by hand (LEVEE020).
- `Platform { get; } -> bool`: Acts across every scope, as its contract declares.
- `ReachingEveryHolder() -> Levee.OperationDescriptor!`: It declares `Holders.Any`, as the generator read it from the contract. Generated, never written by hand (LEVEE020).
- `ReadOnly { get; } -> bool`: Runs in a read-only transaction: a write fails at the database.
- `ResultNullable { get; } -> bool`: Whether its result (a subscription's item) may be null, as its contract declares it: a type alone loses that for a reference.
- `ResultType { get; } -> System.Type!`
- `StaffOnly { get; } -> bool`: A module's operation is the platform's staff's alone, unless the app opens it (`o.BeyondStaff<TOperation>()`).
- `Streams { get; } -> bool`: A subscription: it answers with a stream (`ISubscription`), not once.
- `Summary { get; } -> string!`
- `Unscoped { get; } -> bool`: Runs in no one's scope: no tenant's rows, only what every scope shares.

**`Levee.OperationFailedException`**: An operation that failed where no result can carry it: a subscription whose handler threw mid-stream, or a drain refusing one event (an error that isn't transient rejects that event; a transient one retries the batch).

- `Error { get; } -> Levee.Error!`
- `OperationFailedException(Levee.Error! error) -> void`: A failure with no exception behind it: a failed result rethrown where only an exception is heard (a drain's delivery, `throw new OperationFailedException(sent.Error)`), or one told from elsewhere (a stream's last event, over the wire).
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

**`Levee.ParentClientAdmitter`**: Who Levee asks a parent's client's admission as (Levee.Identity's `AdmitsParentClients`): held to that client's parent, so it reads at that parent's level and nowhere else, as any caller held to a parent does. Made by Levee alone, so the access policy grants it by its type; recorded as the system acting.

- `override Kind { get; } -> Levee.SubjectKind`
- `Parent { get; } -> string!`: The parent whose client is asking for a token.

**`Levee.ParentListing`**: A parent in the membership directory (`IMemberships.ParentsAsync`), as Levee holds it.

- `Members { get; init; } -> int`: How many members it has.
- `Owners { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`: Some of the holders of the top role, the first by subject, at most 10: a sample, never the whole list.
- `Parent { get; init; } -> string!`: Its key, as the declared parent column spells it.
- `ParentListing(string! Parent, int Members, System.Collections.Generic.IReadOnlyList<string!>! Owners, int Partitions) -> void`
- `Partitions { get; init; } -> int`: How many partitions are under it.
- `PendingInvitations { get; init; } -> int?`: Its pending invitations, unexpired; null where Levee.Invitations isn't composed.

**`Levee.ParentNamer`**: Who Levee reads a parent's name as, for the consent page and Connected apps (Levee.Identity's `t.ParentNames`): held to that one parent, it runs the app's declared naming read at that parent's level and nothing else, a read of the parent's own rows, no partition's, no write. Made by Levee alone, for a parent the member reading the page belongs to, so the access policy grants it by its type; recorded as the system acting.

- `override Kind { get; } -> Levee.SubjectKind`
- `Parent { get; } -> string!`: The parent whose name is read.

**`Levee.ParentsPage`**: A page of the membership directory, and the key to list past for the next; null for the last.

- `const Most = 100 -> int`: The most parents a page lists.
- `Next { get; init; } -> string?`
- `Parents { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.ParentListing!>!`
- `ParentsPage(System.Collections.Generic.IReadOnlyList<Levee.ParentListing!>! Parents, string? Next) -> void`

**`Levee.PartitionClaim`**: What a claim found.

- `Acquired { get; init; } -> bool`: Whether this transaction made the claim: false when it was held already, by `Partition`.
- `Partition { get; init; } -> string!`: The partition holding it: this one when `Acquired`.
- `PartitionClaim(bool Acquired, string! Partition) -> void`

**`Levee.PartitionMember`**: A member of a partition, or of a parent, and the roles they hold there.

- `PartitionMember(string! Subject, System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>! Roles) -> void`
- `Roles { get; init; } -> System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>!`
- `Subject { get; init; } -> string!`

**`Levee.PendingConsent`**: A consent exchanged and waiting for the app's decision (`AuthorizationCode<TClient>.FinishPendingAsync`): its tokens are kept beside the consent that stands, which goes on being sent until the app confirms this one in its own write (`ConfirmAsync`), and nothing is sent under this one but its reads of who consented, each once (`ProviderCredential.Pending`). Rejected (`RejectAsync`), superseded by a newer consent, disconnected, or left past its attempt's lifetime, it's forgotten. Good in the operation that finished it alone.

- `Connection { get; } -> System.Guid`: The key of the connection's row it's for: the app's own id for it, as the row's one-UUID key column holds it.
- `Generation { get; } -> Levee.ConsentGeneration`: The generation it becomes once confirmed: `ConfirmAsync` answers it too.
- `Scopes { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`: The scopes the vendor said it granted (its token answer's `scope`), in its order; none where it named none.

**`Levee.PendingEffect`**: A pending marker: an effect that may have acted, and nothing has said whether.

- `Effect { get; init; } -> string!`: What it does: the app's name for it, or `<provider> <action>` for an `Acts.Once` action.
- `Key { get; init; } -> string!`: The key it was done under.
- `Marker { get; init; } -> System.Guid`: Its id, which `IExternalEffects.SettleAsync` settles.
- `PendingEffect(System.Guid Marker, string? Scope, string! Effect, string! Key, System.DateTimeOffset Since) -> void`
- `Scope { get; init; } -> string?`: The scope it was made in: a tenant's key, `""` for an unscoped operation's, null for a platform's.
- `Since { get; init; } -> System.DateTimeOffset`: When it was first made.

**`Levee.PendingInvitation`**: An invitation pending for the caller, as the invitee sees it: `Partition` the parent's key at `ScopeLevel.Parent`.

- `ExpiresAt { get; init; } -> System.DateTimeOffset`
- `Id { get; init; } -> System.Guid`
- `Level { get; init; } -> Levee.ScopeLevel`: Whether it's to a partition or to a parent, which is accepted at the parent's level.
- `Partition { get; init; } -> string!`
- `PendingInvitation(System.Guid Id, string! Partition, System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>! Roles, System.DateTimeOffset ExpiresAt) -> void`
- `Roles { get; init; } -> System.Collections.Generic.IReadOnlySet<Levee.MembershipRole!>!`

**`Levee.PersonalAttribute`**: Personal data (a name, an address, an email): the handler and the result see it, but the audit and `IOperationOutcome` keep `[personal]` in its place, since an append-only record can never forget it. Property-only, like `SecretAttribute`: `[property: Personal]` on a positional record.

- `PersonalAttribute() -> void`

**`Levee.PlanAttribute`**: A plan a partition is on (`free`, `pro`): the flags it turns on and, by `PlanLimitAttribute`, the quota limits it allows. A public sealed record in Contracts, named by its argument (LEVEE240); one plan is the `PlanAttribute.Default` every partition the platform set none for is on. Which plan a partition is on is the platform's to set (`IPlans.SetPlanAsync`), kept by `Levee.Plans`.

- `Default { get; set; } -> bool`: The plan of every partition the platform set none for: exactly one, where any plan is declared.
- `Flags { get; set; } -> System.Type![]!`: The `FlagAttribute` records it turns on, by type; a partition's own setting of a flag comes first.
- `Name { get; } -> string!`
- `PlanAttribute(string! name) -> void`

**`Levee.PlanLimitAttribute`**: A quota's limit on a `PlanAttribute` record: in place of the `QuotaAttribute.Limit` it declares, up or down, for each partition on the plan. Only for a quota counted `QuotaBy.Scope`, which a partition's plan decides; each scope keeps its own count, as it does without one.

- `Limit { get; } -> int`
- `PlanLimitAttribute(string! quota, int limit) -> void`
- `Quota { get; } -> string!`

**`Levee.PortAttribute`**: What the application needs from outside it: data, a vendor, a store. Declared in Application, where handlers depend on it and nothing else does I/O; implemented in an Adapter project by an `AdapterAttribute` class, bound by the Host's generated composition. A repository (`IRepository`) is a port without the attribute.

- `Default { get; set; } -> string?`: The adapter that serves this port when `PortAttribute.SelectedBy` isn't set: for an optional port, its null object (`"none"`), so a deployment that doesn't use it needn't say so.
- `Many { get; set; } -> bool`: A set, not a choice: every adapter serves it, and the application takes them all (`IEnumerable<TPort>`): integrations, channels, modules. Whatever routes among them is the application's.
- `OfferedBy { get; set; } -> string?`: For a set (`PortAttribute.Many`) of named adapters: the setting listing those this deployment offers (`Texting:Offered` = `sandbox, acme`, or an array), so one it doesn't offer is neither registered nor asked for its settings, and `IAdapters` names only those offered. Unset, it offers none. A name the set doesn't have refuses the Host's start. Without it, every adapter of the set is offered everywhere.
- `PortAttribute() -> void`
- `RunsLong { get; set; } -> bool`: Its calls run for minutes outside the platform (a CLI it runs, a build, a model's loop), so it's called only from a process's long step (`ProcessContext.LongStepAsync`), outside any transaction, never from an operation's handler (LEVEE142). Its adapter is the step's own: resolved for the step and disposed as it ends.
- `SelectedBy { get; set; } -> string?`: The setting whose value names the adapter that serves this port (`Providers:ShippingRates` = `s3`), so which source answers is configuration, never code. Without it, the port has exactly one adapter.

**`Levee.PortSelection`**: Called by the generated composition for every port bound by a setting. The setting is read as the port is first resolved, so a process that never uses a port (a Tool reusing the app's composition) needn't set it; a Host checks every one as it starts.

- `static Bind<TPort>(Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Microsoft.Extensions.Configuration.IConfiguration? configuration, string! setting, string! port, System.Collections.Generic.IReadOnlyDictionary<string!, Levee.AdapterLifetime>! adapters, string? fallback) -> void`
- `static Chooses(Microsoft.Extensions.Configuration.IConfiguration? configuration, string! setting, string! adapter, string? fallback) -> bool`: Whether `setting` (or `fallback`, when it isn't set) names `adapter`: unlike `PortSelection.Wants`, an unset setting chooses none, so an adapter's settings aren't asked for until the port's own setting, refused first, says which.
- `static Offer<TPort>(Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Microsoft.Extensions.Configuration.IConfiguration? configuration, string! setting, string! port, System.Collections.Generic.IReadOnlyCollection<string!>! adapters) -> System.Collections.Generic.IReadOnlyCollection<string!>!`
- `static Offers(Microsoft.Extensions.Configuration.IConfiguration? configuration, string! setting, string! adapter) -> bool`: Whether `setting` offers `adapter` of a set (`PortAttribute.OfferedBy`): none where it's unset, so a deployment offers only what it says. With no configuration at all, every one may be, as `PortSelection.Wants` registers them.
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
- `EachPageAsync<TCursor, TPage>(string! name, TCursor start, System.Func<TCursor, Levee.IOperation<TPage>!>! page, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<int>>!`
- `HeartbeatAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Tells the queue this run is alive, for a step that computes for minutes without sending: once a run has heartbeat, it's rescued only after Oxbow's `RescueStuckJobsAfter` passes without one. A step heartbeats as it starts, and never again on its own; a long step (`ProcessContext.LongStepAsync`) heartbeats as it runs. It doesn't extend the run's timeout (`JobOptions.Timeout`). Throttled: call it as often as is convenient.
- `LongStepAsync<TPort, T>(string! name, System.Func<TPort!, System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<T>>!>! run, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<T>>!`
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
- `Entry { get; init; } -> string?`: What dispatched it: `http`, `mcp`, `assistant` (Levee.Assistant's tools in a Host), `job`, `process`, `operation` (another's handler), `subscription` (a stream's handler), `check` (an access policy or admission), or `app` (the app's own code).
- `ErrorCode { get; init; } -> string?`: The error's code, when it didn't end `ok`: one the catalog declares.
- `ErrorKind { get; init; } -> string?`: The error's kind, lowercase, when it didn't end `ok`.
- `Event { get; init; } -> string!`: What it's called downstream: the operation's catalog name, or the name its `ProductEventAttribute` gives it; a declared event's name; a usage report's meter.
- `EventId { get; init; } -> string!`: The dedupe key: a committed operation's audit id, its `n`th declared event's `{id}:{n}`; a new one for an observed fact.
- `Holder { get; init; } -> string?`: The holder it ran as inside its scope (`IHeldPrincipal`), opaque as the scope is: the app's own key (`agent:42`). Null where it held none, had no scope yet, reached every holder's rows, or was written before 0.17.0.
- `Http { get; init; } -> Levee.ProductEventHttp?`: For an operation sent over Levee's own HTTP endpoints: the route template (never its path), method and status it was answered with, and what the caller says sent it. A request that never reached the dispatcher is no product event, only telemetry.
- `Input { get; init; } -> System.Text.Json.JsonElement?`: The operation's input, redacted.
- `Is<T>() -> bool`
- `Kind { get; init; } -> string!`: `operation`, `custom` (an event the app declared), `subscription.open`, `subscription.close`, `provider.attempt` (a vendor's send, `ProductEvent.Provider`), `usage` (an adapter's report, `ProductEvent.Usage`), or `events.dropped`.
- `Operation { get; init; } -> string?`: The operation that ran (its catalog name), or that a declared event was tracked in.
- `Outcome { get; init; } -> string?`: `ok`, `refused` (the platform said no), `failed` (a bug, or something unavailable: the store, a vendor) or `cancelled`.
- `Parent { get; init; } -> string?`: The parent (an organization) a member's write at its level committed under, as the database pinned it and spells it; null for every other event, an observed call's included: an input's spelling of a parent isn't one its caller was held to.
- `ProductEvent() -> void`
- `Properties { get; init; } -> System.Text.Json.JsonElement?`: A declared event's own members, redacted; the count of an `events.dropped`.
- `Provider { get; init; } -> Levee.ProductEventProvider?`: For a `provider.attempt`: a vendor's send, observed as each attempt ends, under the operation whose handler made it; or one a kept read saved. Null for every other kind.
- `Result { get; init; } -> System.Text.Json.JsonElement?`: What it answered, redacted: a committed write's, or a read's.
- `Scope { get; init; } -> string?`: The scope it ran in; null at platform scope, in no scope, at a parent's level, or before it had one.
- `Source { get; init; } -> string!`: `committed` (read from the audit: complete) or `observed` (buffered in the process: best effort).
- `Subject { get; init; } -> string?`: The principal's subject: a surrogate id, never a person's name or address.
- `SubjectKind { get; init; } -> string?`: `user`, `anonymous`, `system` or `operator`, as the principal declares (`Principal.Kind`).
- `TraceId { get; init; } -> string?`
- `Ui { get; init; } -> Levee.ProductEventUi?`: For an operation a web sent through `Levee.Client`: the page and the element it came from, as the web says. Asserted by the client, so analytics alone: nothing authorizes, scopes or decides by it. Null when no web sent it, or what was sent wasn't well-formed.
- `Usage { get; init; } -> Levee.ProductEventUsage?`: For a `usage`: what an adapter reported of a declared meter (`IUsage`), under the call it was reported in. Null for every other kind.

**`Levee.ProductEventAggregate`**: An aggregate a committed write saved: its table, its id, and its version as the write found it (null when the write added it) and left it (null when it removed it). Events aren't delivered in the order they committed: one aggregate's are put in order by these, each write's `ProductEventAggregate.VersionFrom` the `ProductEventAggregate.VersionTo` of the one before it.

- `Id { get; init; } -> string!`: The root's key, as stored.
- `ProductEventAggregate(string! Schema, string! Table, string! Id, long? VersionFrom, long? VersionTo) -> void`
- `Schema { get; init; } -> string!`: The schema of the root's table.
- `Table { get; init; } -> string!`: The root's table.
- `VersionFrom { get; init; } -> long?`: Its version as the write found it; null when the write added it.
- `VersionTo { get; init; } -> long?`: Its version as the write left it; null when the write removed it.

**`Levee.ProductEventAttribute`**: On an operation: the name its events go by downstream (`[ProductEvent("Invoice Created")]`), or none at all (`[ProductEvent(Ignore = true)]`, for a poll or a history read). An internal read is none unless it's marked: the platform sends it itself (`[ProductEvent]` makes it an event). On a record in Contracts: an event of the app's own, tracked from a handler with `OperationContext.Track`, named by its argument or its type. Either way it's in the catalog, so `dotnet levee diff` holds a change to it as it holds an operation's (LEVEE119).

- `Ignore { get; set; } -> bool`: On an operation: it's no product event, observed or committed.
- `Name { get; } -> string?`
- `ProductEventAttribute() -> void`
- `ProductEventAttribute(string! name) -> void`

**`Levee.ProductEventHttp`**: An operation's request: its route template (`/ops/{name}`, never the path a caller sent), method and status.

- `Method { get; init; } -> string!`: The request's method.
- `Origin { get; init; } -> string?`: What the caller says sent it, `assistant` where a Levee.Assistant tool did, or null. Asserted by the client, so it's analytics alone: nothing authorizes, scopes or decides by it.
- `ProductEventHttp(string! Route, string! Method, int Status) -> void`
- `Route { get; init; } -> string!`: The route template that answered.
- `Status { get; init; } -> int`: The status it was answered with.

**`Levee.ProductEventOutcome`**: How the call a product event records ended.

- `Cancelled = 3 -> Levee.ProductEventOutcome`
- `Failed = 2 -> Levee.ProductEventOutcome`
- `Ok = 0 -> Levee.ProductEventOutcome`
- `Refused = 1 -> Levee.ProductEventOutcome`

**`Levee.ProductEventProvider`**: A vendor's send, as a `provider.attempt` event records it: one attempt of it, or a send a kept read answered without making (`saved`).

- `Action { get; init; } -> string!`: The action, as `[ProviderAction]` names it.
- `Attempt { get; init; } -> int?`: Which attempt of its call it was, from 1; null for one saved.
- `Call { get; init; } -> string?`: The call's id, every attempt's: a billed send's own id, as its record and the vendor's logs name it. Null for one saved.
- `Connection { get; init; } -> string?`: The connection its credential names; null for the provider's own.
- `Name { get; init; } -> string!`: The provider, as `[Provider]` names it.
- `Origin { get; init; } -> string?`: A tenant's endpoint's origin (its scheme, host and port), never its path; null for a provider's own address.
- `Outcome { get; init; } -> string!`: The class of the status the attempt was answered with (`2xx`, `4xx`, `5xx`), Levee's code for how it failed unanswered (`provider.unavailable`), or `saved`.
- `ProductEventProvider(string! Name, string! Action, string! Outcome) -> void`
- `SavedFrom { get; init; } -> string?`: For one saved, the billed send whose answer the kept read holds: that send's `ProductEventProvider.Call`.
- `Status { get; init; } -> int?`: The status it was answered with, when it was.

**`Levee.ProductEventSource`**: Where a product event was read from.

- `Committed = 0 -> Levee.ProductEventSource`: The audit: written in the write's own transaction, complete and replayable.
- `Observed = 1 -> Levee.ProductEventSource`: The process: buffered, best effort.

**`Levee.ProductEventUi`**: The web, the page and the element an operation was sent from, as the web that sent it says: the same facts in every app, each a value a report groups by, never what the user sent. Asserted by the client, which may say anything, so it's analytics alone: nothing authorizes, scopes or decides by it, and what isn't well-formed is dropped, never the call's failure.

- `ProductEventUi(string! Route, string? TriggerId, string? TriggerName, string? Web) -> void`
- `Route { get; init; } -> string!`: The route template of the web's page (`/orders/{id}`), never its path or query, which carry what the user sent.
- `TriggerId { get; init; } -> string?`: The `id` of the element that sent the request (htmx's `HX-Trigger`), when it has one.
- `TriggerName { get; init; } -> string?`: The `name` of the element that sent the request (htmx's `HX-Trigger-Name`), when it has one.
- `Web { get; init; } -> string?`: The web that sent it, by its application name (`IHostEnvironment.ApplicationName`, its assembly's unless it's set: `Acme.Admin`), so an app's webs are told apart.

**`Levee.ProductEventUsage`**: A `usage` event's report: how much of which meter, in its unit.

- `Meter { get; init; } -> string!`: The meter, as `MeterAttribute` names it.
- `ProductEventUsage(string! Meter, string! Unit, decimal Quantity) -> void`
- `Quantity { get; init; } -> decimal`: How much was reported.
- `Record { get; init; } -> System.Guid?`: A recorded meter's report's id, as `IUsageRecords` reads it back; null for a meter observed alone.
- `Unit { get; init; } -> string!`: Its unit, as declared.

**`Levee.ProductEventsRejectedException`**: Thrown by a drain that will never take some of a batch's events (a payload its receiver refuses, whatever it's sent): those are recorded (`levee_event_rejected`), counted (`levee.events.rejected`) and skipped, and the rest is sent again. A drain need not throw it for a refusal it's handed (an `OperationFailedException` whose error isn't `Error.Transient`, an operation the policy refused): the batch is sent an event at a time, and the event refused is rejected for it. Anything else a drain throws is transient: the batch is sent again, with backoff, until it's taken, and nothing is skipped for it unless the drain caps its attempts (`DrainOptions.Attempts`).

- `EventIds { get; } -> System.Collections.Generic.IReadOnlyCollection<string!>!`: The `ProductEvent.EventId`s it will never take.
- `ProductEventsRejectedException(System.Collections.Generic.IReadOnlyCollection<string!>! eventIds, string! reason) -> void`

**`Levee.QuotaAttribute`**: How many calls of an operation (and of every operation naming the same quota) one subject, one scope, or one value of a member of its input may make in a window: `QuotaAttribute.Limit` per `QuotaAttribute.WindowSeconds`, in fixed windows. A write's call is counted in its own transaction, after its admissions and its idempotency key's claim, so a repeat its key answers isn't counted and a rollback gives the call back; a read's is counted apart, before its kept answer or its handler, and stays counted. Past it, the call is refused `LeveeErrors.QuotaExceeded`, with the time until the window ends.

- `By { get; set; } -> Levee.QuotaBy`: What a count is kept for: each subject, each scope, each value of `QuotaAttribute.Member`, each parent, or the platform.
- `Limit { get; set; } -> int`: How many calls a window allows, at least 1.
- `Member { get; set; } -> string?`: The input's property a `QuotaBy.Member` quota counts by, written `nameof(...)`: a non-nullable `string`, `Guid`, `int`, `long`, or a value object written as one of them. Values are the same when Levee writes them the same, so a normalized value is its value object's to make (an address lower-cased by its parse).
- `Name { get; } -> string!`: Lowercase and dotted (`lookups`, `invitations.sent`): operations naming one quota share its count, and declare it alike.
- `QuotaAttribute(string! name) -> void`
- `WhenUncounted { get; set; } -> Levee.Uncounted`: What a read does when its count can't be taken (the count is apart from its transaction): refused, unless declared `Uncounted.Allow`.
- `WindowSeconds { get; set; } -> int`: How long a window is, from 1 second to 31 days; windows start on the epoch's multiples of it, by the database's clock.

**`Levee.QuotaBy`**: What a `QuotaAttribute` counts by.

- `Member = 2 -> Levee.QuotaBy`: Each value of the input's `QuotaAttribute.Member`'s count, whoever calls: within the scope the operation runs in, or across the platform for one that runs in none. Kept under a keyed digest of the value, never the value.
- `Parent = 3 -> Levee.QuotaBy`: Each parent's count (an organization's), whoever calls in any partition under it, in any subscope, or at its level: the parent the database pins the call's transaction to, never one the caller names.
- `Platform = 4 -> Levee.QuotaBy`: One count across the platform, whoever calls, in any scope or none.
- `Scope = 1 -> Levee.QuotaBy`: Each scope's count, whoever calls in it.
- `Subject = 0 -> Levee.QuotaBy`: Each caller's own count (`Principal.Subject`), wherever it calls.

**`Levee.RefusesAttribute`**: On an `IAccessPolicy` or `IAdmission`: the codes it refuses with. They apply to every operation, so the catalog lists them once (`OperationCatalog.Refusals`), and a literal code it doesn't declare fails the build (LEVEE111).

- `Codes { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `RefusesAttribute(params string![]! codes) -> void`

**`Levee.RegisteredClient`**: A client of the scope, as listed: never its secret. `RegisteredClient.ActivatedAt` is its first token request that was authenticated, admitted and recorded; null while it's pending.

- `Access { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `ActivatedAt { get; init; } -> System.DateTimeOffset?`
- `ClientId { get; init; } -> string!`
- `HandedOverAt { get; init; } -> System.DateTimeOffset?`: When it was let in: as it was issued, or by its hand-over write (`IRegisteredClients.HandOverAsync`); null while it awaits that. Distinct from `RegisteredClient.ActivatedAt`, its first token.
- `Id { get; init; } -> System.Guid`
- `IssuedAt { get; init; } -> System.DateTimeOffset`
- `IssuedBy { get; init; } -> string!`
- `RegisteredClient(System.Guid Id, string! ClientId, System.Collections.Generic.IReadOnlyList<string!>! Access, string! IssuedBy, System.DateTimeOffset IssuedAt, System.DateTimeOffset? ActivatedAt, System.DateTimeOffset? RevokedAt) -> void`
- `RevokedAt { get; init; } -> System.DateTimeOffset?`
- `State { get; } -> Levee.RegisteredClientState`: Awaiting its hand-over, if it was issued for one; pending until its first token; active from then; revoked once it is.

**`Levee.RegisteredClientState`**: Where a registered client is in its life.

- `Active = 1 -> Levee.RegisteredClientState`: It has taken a token with its secret.
- `AwaitingHandOver = 3 -> Levee.RegisteredClientState`: Issued for a hand-over that hasn't been written yet: no token is issued to it.
- `Pending = 0 -> Levee.RegisteredClientState`: Issued, and no token taken with it yet.
- `Revoked = 2 -> Levee.RegisteredClientState`: Revoked: no token is issued to it, and none it holds is honored.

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

**`Levee.Resumable`**: Where a resumable subscription's stream is, beside its items: `yield return Resumable.At(position);`.

- `static At(string! position) -> Levee.ResumePoint`: The position past everything yielded before it: a reader resuming from it is sent what comes after. At most `Resumable.MostPosition` characters; past a longer one, a reader that breaks off reads whole again.
- `const MostPosition = 1024 -> int`: The longest position a reader is handed: what it sends back as it resumes fits a header and a URL.
- `static Reset { get; } -> Levee.ResumePoint`: In a replay alone: the reader's position can't be brought forward, so the stream opens anew.

**`Levee.ResumableKind`**

- `At = 1 -> Levee.ResumableKind`
- `Item = 0 -> Levee.ResumableKind`
- `Reset = 2 -> Levee.ResumableKind`

**`Levee.Resumable<TItem>`**: What a resumable subscription's handler yields: an item (yielded as it is), the position past what it yielded so far (`Resumable.At`), or, in a replay, that what the reader holds can't be brought forward (`Resumable.Reset`).

- `Item { get; } -> TItem`: The item, for `ResumableKind.Item`.
- `Kind { get; } -> Levee.ResumableKind`
- `Position { get; } -> string?`: The source's position, for `ResumableKind.At`: the handler's own text, which only it reads.
- `Resumable() -> void`
- `static implicit operator Levee.Resumable<TItem>(Levee.ResumePoint point) -> Levee.Resumable<TItem>`
- `static implicit operator Levee.Resumable<TItem>(TItem item) -> Levee.Resumable<TItem>`

**`Levee.ResumePoint`**: A position, or a reset (`Resumable.Reset`), as a resumable handler yields it.

- `Position { get; } -> string?`: The position; null for a reset.
- `ResumePoint() -> void`

**`Levee.RetiredAttribute`**: A member's wire name its record no longer carries, kept from coming back as another shape (as protobuf reserves a field): what was written with it (a job queued, an answer a key or a step kept, a client not yet upgraded) outlives the release that removed it. `dotnet levee diff` refuses a member removed without it, and LEVEE104 a member written under it again.

- `Name { get; } -> string!`
- `RetiredAttribute(string! name) -> void`

**`Levee.SchemeName`**: The name of a tenant's own sign-in provider, supplied as the app runs: `<partition>.<provider>`, the partition its row is in and that row's own id. Sign-in reads the provider, its sealed client secret and its trust in that partition alone, so the tenant's own writes keep its row in a table isolated as each of the tenant's is, and a name naming another partition reads nothing of this one's.

- `static Of(string! partition, System.Guid provider) -> string!`: The scheme's name of `provider`'s row in `partition`: a partition of lower-case letters, digits, `-` and `_`, starting with a letter or a digit, at most 64, since the name is a segment of its callback's path.
- `static PartitionOf(string! scheme) -> string?`: The partition `scheme` says, or null where it isn't a name `SchemeName.Of` makes.
- `static ProviderOf(string! scheme) -> System.Guid?`: The provider row's id `scheme` says, or null where it isn't a name `SchemeName.Of` makes.

**`Levee.ScopeLevel`**: The level an operation's scope is at: its declaration's (a partition's, its input's or its caller's; none; every scope), or its caller's parent's.

- `Parent = 1 -> Levee.ScopeLevel`: A parent, its caller's (`IParentScopedPrincipal.ParentKey`) or its input's (`IParentScopedOperation.ParentKey`), with no partition: a read of the parent's own rows (`EnableScopeParentIsolation`) and what every scope shares, and of no partition's; or a member's write of the parent's memberships.
- `Partition = 0 -> Levee.ScopeLevel`: The scope its declaration names: `IScopedOperation`, `CallerScoped`, `Unscoped` or `Platform`.

**`Levee.Sealed`**: Seals a credential an entity keeps: `Key = Sealed.Of(new AcmeKey(account, key))`.

- `static Of<TCredential>(TCredential! credential) -> Levee.Sealed<TCredential!>!`

**`Levee.Sealed<TCredential>`**: A vendor credential an entity keeps, sealed at rest: encrypted as the unit of work saves it, under the app's Data Protection key ring, bound to the row and column it's saved in, so a copy in another row doesn't open. Nothing of the app's reads it: an adapter sends it, as a `ProviderCredential` made from it, in the operation that loaded it, and the send names the row it came from.

**`Levee.SearchPage<T>`**: A page of a record search: the first rows the query's filters keep, best first (rank, then the highest key). `SearchPage.Truncated` says rows the filters keep may have been left out: the page is short of its take, on an empty page too, and candidates were left past the most a search ranks; the reader narrows the search (another word, a longer one) rather than loosens it. A full page is never truncated, and is the sign more may match.

- `Rows { get; init; } -> System.Collections.Generic.IReadOnlyList<T>!`
- `SearchPage(System.Collections.Generic.IReadOnlyList<T>! Rows, bool Truncated) -> void`
- `Truncated { get; init; } -> bool`

**`Levee.SecretAttribute`**: Shown once. On an input, of any type (a value object written by its own converter included): read by the handler as it was sent, write-only in every schema, replaced in the audit, outcomes and product events, its marker in a key's kept hash, keyed by the seal in a process step's (an unsealed process refuses to send it from a step), and in a job's stored input only sealed; a read found by one isn't cached (LEVEE121). On a result: answered by the write that makes it (an issued key) and never again, so a keyed retry of that write isn't replayed and a read never answers one (LEVEE116). Personal data that's shown every time is `PersonalAttribute`. Property-only, so on a positional record it must be `[property: Secret]`: a bare `[Secret]` there would land on the constructor parameter and protect nothing.

- `SecretAttribute() -> void`

**`Levee.SendIdAttribute`**: Marks a parameter as a send id: what names one send the app means at a vendor, made once by the operation that decides to send and carried as it was made to the action that keys on it, so every run of that send carries the same one. On the port method's parameter, the keyed action's, and every method's between (LEVEE130).

- `SendIdAttribute() -> void`

**`Levee.Setting`**: Generated: one parameter of a settings record, as its registration binds it.

- `Setting(string! name, System.Type! type, bool required, bool secret, object? fallback = null) -> void`

**`Levee.SettingsAttribute`**: A record of settings, its parameters its schema: each read from `Section:Parameter`, required unless nullable or defaulted, converted to its type, and a `SecretAttribute` one never printed. The project's generated registration binds it and registers it as itself, so whatever needs it takes the record by constructor; every record is checked as a Host starts, every problem named at once.

- `Adapter { get; set; } -> System.Type?`: The adapter of this project that needs it, where a port's setting chooses among several or a set's offers some: the record is bound and checked only where that adapter is the one chosen, or offered (`PortAttribute.OfferedBy`), so a deployment that doesn't use the vendor needn't set its key.
- `KeyOf { get; set; } -> System.Type?`: The provider (its typed client, marked `[Provider]`) whose key this record is: read only by that provider's registration (`AddLeveeKey`, `AddLeveeClientCredentials`) and put on its sends that reach the vendor, never taken by constructor (LEVEE270). Where Development answers every send of the provider itself, it's neither bound nor asked for. It may share its section with the provider's other settings, its keys its own.
- `Section { get; } -> string!`
- `SettingsAttribute(string! section) -> void`

**`Levee.SettingsBinding`**: Called by the generated registration of every assembly that declares a `SettingsAttribute` record.

- `static Add(Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Microsoft.Extensions.Configuration.IConfiguration? configuration, params Levee.SettingsRecord![]! records) -> void`: Registers each record as itself, bound from `configuration` as it's first resolved. A Tool's own are checked here, since it has no start of a Host's to wait for.

**`Levee.SettingsRecord`**: Generated: a settings record, its members, and how it's made from their values. Not `chosen`, it's the settings of an adapter its port's setting didn't choose: nothing here needs it, so it's neither bound nor checked.

- `KeyOf { init; }`: The provider whose key it is (`SettingsAttribute.KeyOf`): bound only where that provider's sends may reach its vendor.
- `SettingsRecord(System.Type! type, string! section, System.Collections.Generic.IReadOnlyList<Levee.Setting!>! members, System.Func<object?[]!, object!>! make, bool chosen = true) -> void`

**`Levee.SharedRecordAttribute`**: A contract's record (or a choice of them) that operations of other Contracts projects may carry too: an address every module's contracts write alike, declared once, so the catalog and each generated client have one type for it. Declared in a Contracts project the others reference, and judged there (LEVEE104) whether or not an operation carries it; every record it carries is marked too. Unmarked, a record is its own project's operations' alone.

- `SharedRecordAttribute() -> void`

**`Levee.SignInAs`**: What the app's sign-in decision answers for an attempt to sign into one of its clients (Levee.Identity's `o.SignIn.Decides`): refused, or the kind of caller the tokens it issues name. A person's attempt is admitted as a `SignInAs.Person` or `SignInAs.Staff`, a guest's only as a `SignInAs.Guest`; any other answer refuses it.

- `Guest = 3 -> Levee.SignInAs`: A guest, still held to its own partition (`Caller.Guest`).
- `Person = 1 -> Levee.SignInAs`: A person, held to their memberships (`Caller.Person`).
- `Refused = 0 -> Levee.SignInAs`: Not into this client: the default, so an answer the handler never set refuses.
- `Staff = 2 -> Levee.SignInAs`: The platform's own staff (`Caller.Staff`), granted by the access policy, holding no membership.

**`Levee.SignInCodeVerdict`**: What the app answers for a code its vendor made and checks (Levee.Identity's `o.SignIn.EmailCodes(send, check)`, `SmsCodes(send, check)`). Where the vendor couldn't be asked, answer its failure instead: no verdict, so no guess is counted against the account.

- `Expired = 2 -> Levee.SignInCodeVerdict`: No code of the vendor's is live for the reference (expired, used, or out of the vendor's own tries): no one's guess to count.
- `Right = 1 -> Levee.SignInCodeVerdict`: The code the vendor sent for exactly the reference asked about.
- `Wrong = 0 -> Levee.SignInCodeVerdict`: Not the code: counted towards the lockout of the account holding the address. The default, so an answer the handler never set refuses.

**`Levee.SignedInAttribute`**: On an app's principal record: which caller Levee's identity provider signs in it stands for, so the mapping from a token's claims to it is generated (`LeveeSignIn.Principal`, in `Levee.Generated`, where the records are), never written by hand. One record per kind, in Composition or the Host (LEVEE044).

- `Caller { get; } -> Levee.Caller`
- `SignedInAttribute(Levee.Caller caller) -> void`

**`Levee.StaffGrant`**: A grant of staff: to one target, `To` an address or a domain as `Target` says, who granted it and when, when it was revoked, and the subjects it matched.

- `GrantedAt { get; init; } -> System.DateTimeOffset`
- `GrantedBy { get; init; } -> string!`
- `Id { get; init; } -> System.Guid`
- `RevokedAt { get; init; } -> System.DateTimeOffset?`
- `StaffGrant(System.Guid Id, Levee.StaffTarget Target, string! To, string! GrantedBy, System.DateTimeOffset GrantedAt, System.DateTimeOffset? RevokedAt, System.Collections.Generic.IReadOnlyList<string!>! Subjects) -> void`
- `Subjects { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `Target { get; init; } -> Levee.StaffTarget`
- `To { get; init; } -> string!`

**`Levee.StaffTarget`**: What a staff grant is to: one, never both.

- `Address = 0 -> Levee.StaffTarget`: An address, canonical (an email upper-cased, a phone its `+` and digits): the first person to sign in with it verified.
- `Domain = 1 -> Levee.StaffTarget`: An email domain, upper-cased: each person who signs in with a verified email there.

**`Levee.StartProblem`**: A problem an `IStartCheck` found, said as Levee says its own: what's wrong, then `Fix:` and what to write. Both are required, so a refusal without its fix can't be made.

- `StartProblem(string! wrong, string! fix) -> void`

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

**`Levee.TenantEndpoint`**: Where a tenant has the platform send (its webhook's URL, its own service serving the app's contract): a value on the app's connection aggregate, saved by the unit of work, its origin kept in the clear and its path and query sealed under the row it's saved on, since a catch-hook's URL is itself a credential and no app can tell which ones are. An adapter sends to it, in the operation that loaded the connection; no handler passes a URL, so a send goes only where the connection points. Every sealed credential on the same row is held to its origin: a changed endpoint leaves them unopenable.

- `static Of(string! url) -> Levee.Result<Levee.TenantEndpoint!>`: `url` as a tenant's endpoint, judged by its syntax alone (no lookup): https, a host, no user info or fragment, an IP literal in no range a tenant may not reach (loopback, private, link-local, CGNAT, reserved, multicast, unspecified, unique-local, IPv6 forms of IPv4). Its host is judged again by every address it resolves to as each connection is made. Refused `LeveeErrors.ProviderEndpointRefused`, the URL never quoted.
- `Origin { get; } -> string!`: The scheme, host and port it's sent to (`https://hooks.example.com`): what records, logs and spans name, never its path.

**`Levee.TenantRole`**: A role a tenant defined (`ITenantRoles`), by its id: what it grants is the data's, read as each call opens, so an edit holds from the next.

- `Id { get; } -> System.Guid`: Its id, as `ITenantRoles.DefineAsync` answered it.
- `TenantRole(System.Guid id) -> void`

**`Levee.TenantRoleDefinition`**: A role a tenant defined, its name and the access words it grants.

- `Access { get; init; } -> System.Collections.Generic.IReadOnlySet<string!>!`
- `Level { get; init; } -> Levee.ScopeLevel`: Where it's homed: the partition, or its parent (`ScopeLevel.Parent`), reaching every partition under it.
- `Name { get; init; } -> string!`
- `Role { get; init; } -> Levee.TenantRole!`
- `TenantRoleDefinition(Levee.TenantRole! Role, string! Name, System.Collections.Generic.IReadOnlySet<string!>! Access) -> void`

**`Levee.TenantSettingsAttribute`**: Settings the platform decides for each partition (its seats, how long it keeps its history), kept per partition, read in the operation's own transaction (`IPlans.SettingsAsync`) and set by a platform write (`IPlans.SetSettingsAsync`). A public sealed record in Contracts, every member defaulted: what a partition the platform set nothing for reads. Not a deployment's settings (`SettingsAttribute`), read from configuration, nor what a tenant decides for itself, which is its own aggregate.

- `Name { get; } -> string!`
- `TenantSettingsAttribute(string! name) -> void`

**`Levee.Uncounted`**: What a read whose `QuotaAttribute` count can't be taken does.

- `Allow = 1 -> Levee.Uncounted`: Let through, uncounted, and logged.
- `Refuse = 0 -> Levee.Uncounted`: Refused, `LeveeErrors.StoreUnavailable`: no call goes uncounted.

**`Levee.Unit`**

- `Unit() -> void`
- `static readonly Value -> Levee.Unit`

**`Levee.UnitAttribute`**: What a number is counted in (`USD`, `month`, `percent`), published with the catalog and in every JSON schema (`x-levee-unit`) so a warehouse reads the value by it, and held by `dotnet levee diff` as its type is: the same number in another unit means something else. On a contract record's numeric member or list of numbers, `[property: Unit("USD")]`, counting its items; or on a value object written as a number, `[Unit("USD")]`, counting it wherever it's carried. The vocabulary is the app's.

- `Name { get; } -> string!`
- `UnitAttribute(string! name) -> void`

**`Levee.UsageRecord`**: One recorded report.

- `At { get; init; } -> System.DateTimeOffset`: When it was recorded: the time of the transaction that wrote it.
- `Entry { get; init; } -> string!`: What dispatched that call, as `ProductEvent.Entry` names it: `http`, `job`, `process`, ...
- `Holder { get; init; } -> string?`: The holder its call held (`IHeldPrincipal`), as `ProductEvent.Holder` names it: null where the call held none or reached every holder's rows.
- `Id { get; init; } -> System.Guid`: The report's id, which its `usage` product event carries.
- `Meter { get; init; } -> string!`: The meter, as `MeterAttribute` names it.
- `Operation { get; init; } -> string!`: The operation it was reported under: its handler's, or a process's (its input's type) for a step's.
- `Quantity { get; init; } -> decimal`: How much.
- `Scope { get; init; } -> string?`: The scope it was recorded in: a tenant's key, `""` for an unscoped operation's, null for a platform operation's.
- `Subject { get; init; } -> string!`: Who that operation or process ran for (`Principal.Subject`).
- `SubjectKind { get; init; } -> string!`: What kind of principal that was, as `ProductEvent.SubjectKind` names it: `user`, `system`, ...
- `Unit { get; init; } -> string!`: Its unit, as the meter declared it when it was recorded.
- `UsageRecord(System.Guid Id, System.DateTimeOffset At, string? Scope, string? Holder, string! Meter, string! Unit, decimal Quantity, string! Operation, string! Entry, string! Subject, string! SubjectKind) -> void`

**`Levee.UsageTotal`**: A meter's reports in one scope and unit (and holder, where summed by it), summed.

- `Holder { get; init; } -> string?`: The holder, as `UsageRecord.Holder` names it, from `IUsageRecords.TotalsByHolderAsync`: null on the line of reports no holder's call made. Always null from `IUsageRecords.TotalsAsync`.
- `Meter { get; init; } -> string!`: The meter.
- `Quantity { get; init; } -> decimal`: Their sum, exact.
- `Records { get; init; } -> long`: How many reports it sums.
- `Scope { get; init; } -> string?`: The scope, as `UsageRecord.Scope` names it.
- `Unit { get; init; } -> string!`: The unit its reports were recorded in.
- `UsageTotal(string? Scope, string? Holder, string! Meter, string! Unit, decimal Quantity, long Records) -> void`

**`Levee.ValueObjectAttribute`**: A value object written on the wire as a primitive by a converter of its own (a typed id as a string, a zip code, a date of birth): what every schema shows for it, since no schema can read the converter. A contract type written by its own converter declares one (LEVEE104).

- `Format { get; set; } -> string?`: The JSON Schema format the value takes, as `uuid`, `date`, `email`.
- `Pattern { get; set; } -> string?`: The pattern the value matches, as a JSON Schema regular expression: `^[0-9]{5}$`.
- `ValueObjectAttribute(System.Type! wire) -> void`
- `Wire { get; } -> System.Type!`

**`Levee.VerifiedAddress`**: One of a person's verified addresses: `VerifiedAddress.Address` in the form sign-in keeps it (an email lower-cased, a phone number its `+` and digits), and how it's held (`VerifiedAddress.Verification`). Its `VerifiedAddress.Kind` is its form's: an address with an `@` is an email, any other a phone number.

- `Address { get; init; } -> string!`
- `Kind { get; } -> Levee.AddressKind`: An email where the address has an `@`, a phone number where it doesn't.
- `Verification { get; init; } -> Levee.AddressVerification`
- `VerifiedAddress(string! Address, Levee.AddressVerification Verification) -> void`

**`Levee.VerifiedAddressRequest`**: Whose verified addresses Levee asks for: the calling person's, made by Levee alone.

- `Principal { get; } -> Levee.Principal!`: The person as the Host made them from their credential: what a provider's claims verified, carried on its record.
- `Subject { get; } -> string!`: The person's subject, the token's `sub`.

**`Levee.VerifiedAddressesServiceCollectionExtensions`**

- `static AddLeveeVerifiedAddresses<TPrincipal>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Func<TPrincipal!, System.Collections.Generic.IEnumerable<string?>!>! addresses) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`

**`Levee.VocabularyAttribute`**: The terms that describe this assembly's contract members, by wire name: a static class of `const string`s, each named as a member is (its name camel cased, or its `[JsonPropertyName]`) and saying what every member written under that name is. A member with no `[Description]` of its own is described by its term in `catalog.json` and in every schema; one whose own says otherwise is refused (LEVEE122), so a wire name means one thing across the contract.

- `Required { get; set; } -> bool`: Every contract member's wire name is a term: one with none is refused (LEVEE122), so the vocabulary stays closed.
- `Terms { get; } -> System.Type!`
- `VocabularyAttribute(System.Type! terms) -> void`

**`Levee.WebhookDelivery`**: An event recorded for an endpoint: its name, its `WebhookDelivery.Message` (the `webhook-id` it's sent under, the product event's id), when its write committed, and how its sending stands.

- `Attempts { get; init; } -> int`
- `Event { get; init; } -> string!`
- `Id { get; init; } -> System.Guid`
- `LastOutcome { get; init; } -> string?`
- `Message { get; init; } -> string!`
- `NextAttemptAt { get; init; } -> System.DateTimeOffset?`
- `RecordedAt { get; init; } -> System.DateTimeOffset`
- `SentAt { get; init; } -> System.DateTimeOffset?`
- `State { get; init; } -> Levee.WebhookDeliveryState`
- `WebhookDelivery(System.Guid Id, string! Event, string! Message, System.DateTimeOffset RecordedAt, Levee.WebhookDeliveryState State, int Attempts, System.DateTimeOffset? NextAttemptAt, string? LastOutcome, System.DateTimeOffset? SentAt) -> void`

**`Levee.WebhookDeliveryState`**: Where a delivery stands: to be sent (again), sent (its endpoint answered 2xx), failed after its attempts, or a state this release doesn't know, written by a newer one sharing the database while both run.

- `Failed = 2 -> Levee.WebhookDeliveryState`
- `Pending = 0 -> Levee.WebhookDeliveryState`
- `Sent = 1 -> Levee.WebhookDeliveryState`
- `Unknown = 3 -> Levee.WebhookDeliveryState`

**`Levee.WebhookEndpoint`**: One of the scope's endpoints: where it's sent (its origin, never its path), the events it's subscribed to, and, when Levee turned it off for failing, when and why.

- `Events { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `Id { get; init; } -> System.Guid`
- `OffAt { get; init; } -> System.DateTimeOffset?`
- `OffReason { get; init; } -> string?`
- `Origin { get; init; } -> string!`
- `SubscribedAt { get; init; } -> System.DateTimeOffset`
- `WebhookEndpoint(System.Guid Id, string! Origin, System.Collections.Generic.IReadOnlyList<string!>! Events, System.DateTimeOffset SubscribedAt, System.DateTimeOffset? OffAt, string? OffReason) -> void`

**`Levee.WebhookSecretIssued`**: An endpoint's new signing secret, answered this once.

- `Secret { get; init; } -> string!`
- `WebhookSecretIssued(string! Secret) -> void`

**`Levee.WebhookSender`**: Who each delivery is sent as: the platform, named so the access policy grants it the delivery operation alone.

- `const Subject = "levee.webhooks" -> string!`: The subject of the `SystemPrincipal` each delivery operation is sent as.

**`Levee.WebhookSubscribed`**: An endpoint as it's subscribed: `WebhookSubscribed.Secret` (`whsec_` and base64) is answered this once.

- `Id { get; init; } -> System.Guid`
- `Secret { get; init; } -> string!`
- `WebhookSubscribed(System.Guid Id, string! Secret) -> void`

**`Levee.WorkScope`**: What a unit of work may see and do. A null `WorkScope.Key` is platform scope, or no scope at all when `WorkScope.Unscoped`. A key may have two parts, `partition:subscope` (a tenant and its mode): a table isolated by partition (`EnableScopePartitionIsolation`) is shared by every subscope of one partition, and read here as `WorkScope.Partition` and `WorkScope.Subscope`, never parsed by hand. A partition may be under a parent (a project under its organization), which the database reads from the app's own table (`EnableScopeParents`), never the key.

- `Holder { get; init; } -> string?`: The holder inside the scope it runs for (an app's agent, a source), opaque to Levee and never part of `WorkScope.Key`: its caller's (`IHeldPrincipal`) or, for the platform's own work, its input's (`IHeldOperation`). A table held by holder (`EnableScopeHolderIsolation`) shows it its own rows and every unheld one; null holds none.
- `Key { get; init; } -> string?`: The scope row-level security holds the operation to; null when it's every scope's, none's or a parent's.
- `Parent { get; init; } -> string?`: At a parent's level (`ScopeLevel.Parent`): the parent its caller is held to (`IParentScopedPrincipal`) or its input names (`IParentScopedOperation`), whose own rows it reads, with no partition's; null at every other level.
- `Partition { get; } -> string?`: The key's partition: what's before its first `:`, or the whole key when it has none; null with no key.
- `static Partitioned(string! partition, string! subscope) -> string!`: The key of `subscope` within `partition`, as an `IScopedPrincipal` or `IScopedOperation` names it: the one way a key is made of parts, so `WorkScope.Partition` reads back the partition.
- `Platform { get; } -> bool`: Across every scope: an operator's, never what anyone may call.
- `ReadOnly { get; init; } -> bool`: Whether its transaction is read-only, as its contract declares.
- `Subscope { get; } -> string?`: What follows the key's first `:`; null when the key has none.
- `Unscoped { get; init; } -> bool`: In no one's scope: no tenant's rows, only what every scope shares (`OperationAttribute.Unscoped`).
- `WorkScope(string? Key, bool ReadOnly) -> void`

**`~Levee.InboundPage`1`**

**`~Levee.InboundPolled`1`**

**`~override Levee.ConsentGeneration`**

**`~override Levee.Enqueued`**

- `ToString() -> string`

**`~override Levee.FeedCursor`**

**`~override Levee.Resumable`1`**

- `ToString() -> string`

**`~override Levee.ResumePoint`**

- `ToString() -> string`

**`~override Levee.Unit`**

- `ToString() -> string`

**`~static Levee.InboundPage`1`**

**`~static Levee.InboundPolled`1`**

## Levee.EntityFrameworkCore

**`Levee.EntityFrameworkCore.InputsBuilder<TRoot>`**: Further inputs of a root's: the columns of its child rows a derived value reads, in one of its collections.

- `WithParts<TPart>(System.Linq.Expressions.Expression<System.Func<TRoot!, System.Collections.Generic.IEnumerable<TPart>!>!>! parts, System.Linq.Expressions.Expression<System.Func<TPart, object?>!>! members) -> Levee.EntityFrameworkCore.InputsBuilder<TRoot!>!`

**`Levee.EntityFrameworkCore.KeptFor`**: How long a table's rows of an ended partition are kept after it ends (`LeveeSchema.KeepAfterEnding`): a number of days, or for ever, said so.

- `static Days(int days) -> Levee.EntityFrameworkCore.KeptFor!`: Kept `days` days after the ending (days of UTC), then removed by Levee's sweep.
- `static Ever { get; } -> Levee.EntityFrameworkCore.KeptFor!`: Kept with no end: declared so, never by leaving a period out.

**`Levee.EntityFrameworkCore.LeveeAuditRecord`**: One audited operation: who, what, where, with its input as the audit keeps it (secrets redacted). Append-only.

- `AppVersion { get; init; } -> string?`
- `At { get; init; } -> System.DateTimeOffset`
- `Client { get; init; } -> string?`: The third-party client that acted for `LeveeAuditRecord.Subject`, a member's delegate's or a staff connection's; null for anyone else.
- `Credential { get; init; } -> string?`: How the principal was established (`Principal.Credential`).
- `Entry { get; init; } -> string?`: The entry point that sent it: `http`, `mcp`, `assistant`, `job`, `process`, `operation`, `app`.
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

**`Levee.EntityFrameworkCore.LeveeComposesModuleAttribute`**: Generated: a Levee module the app's context's project references, so every root that has the context composes it (a Host, the Tool, a test); a root composing a module with a schema its context's project doesn't is refused (LEVEE210).

- `LeveeComposesModuleAttribute(System.Type! module) -> void`

**`Levee.EntityFrameworkCore.LeveeConventionsExtensions`**

- `static AddLeveeConventions(this Microsoft.EntityFrameworkCore.ModelConfigurationBuilder! configurationBuilder) -> Microsoft.EntityFrameworkCore.ModelConfigurationBuilder!`: Levee's conventions for the app's context, from its `ConfigureConventions`: every aggregate root's version is Postgres's `xmin`, a concurrency token, so two operations changing one aggregate at once can't both commit; every child row a root holds loads with it; every `Sealed` is a `bytea` of ciphertext; a `TenantEndpoint` is `text`, its origin and its sealed path; and an `OAuthGrant` is the `uuid` its tokens are kept under. A root that declares `uint Version { get; private set; }` reads its version there; otherwise it's a shadow property. In the context itself, so every model of it (the host's, a Tool's, a migration's) is the same.

**`Levee.EntityFrameworkCore.LeveeDataSource`**: A data source for one of the database's logins, from the app's settings: the server, database and root certificate every login shares, under `Postgres`, and the login's own under `Postgres:Logins:<login>`. Verified TLS (`SSL Mode=VerifyFull`) unless the environment is Development.

- `static Create(Microsoft.Extensions.Configuration.IConfiguration! configuration, Microsoft.Extensions.Hosting.IHostEnvironment! environment, string! login, System.Action<Levee.EntityFrameworkCore.LeveeDataSourceOptions!>? configure = null) -> Npgsql.NpgsqlDataSource!`: The data source `login` connects as: `Postgres:Host`, `Postgres:Port` (5432 unset), `Postgres:Database`, `Postgres:RootCertificate` (the CA's path, where the server's certificate doesn't chain to the OS's trust store) and `Postgres:SslMode`, shared; `Postgres:Logins:<login>:Username` and `:Password`, the login's own. Outside Development its SSL Mode is VerifyFull, and anything weaker is refused: by a Host's start, naming every data source at once, and by a Tool here. Every setting missing is named at once. `Postgres:Logins:<login>:MaxConnections`, where it's set, holds the login's pools to it together, one connection kept for Levee's writes beside an operation's; a Host refuses to hold two data sources of such a login. `Postgres:Logins:<login>:Host` and `:Port`, where they're set, are where the login is reached instead (a pooler in front of the database). `Postgres:Logins:<login>:PoolMode``Transaction` says that pooler hands a backend to another client between transactions: nothing a session holds is held there, so a Host refuses to listen for signals, hold a lock across transactions or let Oxbow listen on it.

**`Levee.EntityFrameworkCore.LeveeDataSourceOptions`**: How `LeveeDataSource.Create` builds a data source beyond its settings.

- `Builder { get; set; } -> System.Action<Npgsql.NpgsqlDataSourceBuilder!>?`: What else the data source is built with (a type mapping, `EnableDynamicJson`, a root certificate callback, a periodic password provider), after the settings: an SSL Mode it weakens is refused as the settings' would be. Run again for the pool of its own Levee writes beside an operation from (a billed send's record), so that pool is built the same way. A callback that verifies the server itself (an SSL options callback's validation, its target host) is the app's to get right: Levee judges the mode, not the code.
- `LeveeDataSourceOptions() -> void`
- `VerifiedElsewhere { get; set; } -> string?`: Why this data source isn't verified TLS and needn't be: what verifies the server instead (a proxy beside the process, Cloud SQL's Auth Proxy). Set, a Host's start lets it connect unverified outside Development, and says so, with this reason, every time it starts. Never set to quiet the refusal: set `Postgres:RootCertificate` instead.

**`Levee.EntityFrameworkCore.LeveeFeedExtensions`**: A feed: an app's table read in pages past a `FeedCursor`, in the order of the transaction that inserted each row, then its key, and only below the oldest transaction still running. A transaction that took a lower key and commits later is read once it has, never skipped. No order of commit is promised.

- `static AfterAsync<T>(this System.Linq.IQueryable<T!>! query, Levee.FeedCursor cursor, int take, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.FeedPage<T!>!>!`
- `static HasFeed<T>(this Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T!>! entity) -> Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T!>!`
- `static NowAsync<T>(this Microsoft.EntityFrameworkCore.DbSet<T!>! feed, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.FeedCursor>!`

**`Levee.EntityFrameworkCore.LeveeInputsExtensions`**: The members of a root a value derived from it reads (its inputs), named in the model, and their fingerprint: what a write held to the root it read (`IReadVersionedOperation.ReadInputs`) is held to, rather than every write of the root.

- `static HasInputs<TRoot>(this Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TRoot!>! root, string! name, System.Linq.Expressions.Expression<System.Func<TRoot!, object?>!>! members) -> Levee.EntityFrameworkCore.InputsBuilder<TRoot!>!`
- `static InputsOfAsync<TRoot>(this Microsoft.EntityFrameworkCore.DbContext! db, TRoot! root, string! name, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<string!>!`

**`Levee.EntityFrameworkCore.LeveeIsolationExtensions`**

- `static HasScopeHolderIsolation<T>(this Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T!>! entity, System.Linq.Expressions.Expression<System.Func<T!, object?>!>! column) -> Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T!>!`
- `static HasScopeIsolation<T>(this Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T!>! entity, System.Linq.Expressions.Expression<System.Func<T!, object?>!>! column) -> Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T!>!`

**`Levee.EntityFrameworkCore.LeveeMapsModuleAttribute`**: Generated: one per module the assembly's `MapModules()` applies, naming that module's mapping type.

- `LeveeMapsModuleAttribute(System.Type! model) -> void`

**`Levee.EntityFrameworkCore.LeveeMigrationBuilderExtensions`**

- `static AddLeveeSchema(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: In the app's first migration: `LeveeSchema.Create`, whether or not the database has Levee's schema already (`dotnet levee dev` makes it before the app has a migration).
- `static EnableDeclaredIsolation(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, Microsoft.EntityFrameworkCore.Metadata.IModel! targetModel, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: Every table the migration's own target model declares one scope's (`LeveeIsolationExtensions.HasScopeIsolation`, a module's mapping or the app's): row-level security on its declared column, as `LeveeMigrationBuilderExtensions.EnableScopeIsolation` writes it, its policy replaced where it had one; then each table it declares held by holder (`LeveeIsolationExtensions.HasScopeHolderIsolation`), as `LeveeMigrationBuilderExtensions.EnableScopeHolderIsolation` writes it. Read from the model EF wrote beside the migration, so a migration replayed later installs what was declared when it was written. `migrationBuilder.EnableDeclaredIsolation(TargetModel)`, in the migration that adds such a table or changes its declaration.
- `static EnableDeclaredSearch(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, Microsoft.EntityFrameworkCore.Metadata.IModel! targetModel, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: Every table the migration's own target model declares searched (`LeveeSearchExtensions.HasSearch`), installed as declared: Levee's tables of its words and identifiers, out of the model, kept in step by triggers in every writer's transaction, filled here when the table is small (a larger one by `LeveeSchema.FillSearch` after the migrations); its declaration or its isolation changed, its words made again; and every table the model maps and no longer declares searched keeping none of them. A table the model doesn't map is another model's, and left as it is. Only a table one scope's alone (`LeveeMigrationBuilderExtensions.EnableScopeIsolation`) is searched. `migrationBuilder.EnableDeclaredSearch(TargetModel)`, in the migration that adds or changes a declaration, after the table's isolation: `dotnet ef migrations add` writes it there, last in Up, wherever what a search installs changed (Levee's design-time services, named in the app's projects by Levee.EntityFrameworkCore's build).
- `static EnableFeed(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! key, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: In the migration EF writes for an entity's `LeveeFeedExtensions.HasFeed`, after the table or its column: see `LeveeSchema.Feed`.
- `static EnablePlatformOnly(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: In the migration that creates `table`: see `LeveeSchema.PlatformOnly`.
- `static EnableScopeHolderIsolation(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! column, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: `LeveeSchema.HolderIsolation`: `table`'s rows held by the holder its `column` names (an agent's, a source's) inside the scope its own isolation holds it to, run after that isolation.
- `static EnableScopeIsolation(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! column, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: In the migration that creates `table`: see `LeveeSchema.Isolation`.
- `static EnableScopeParentIsolation(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! column, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: `LeveeSchema.ParentIsolation`: `table` a parent's own rows (an organization's members), read by every partition whose parent `column` names, written by the platform alone.
- `static EnableScopeParentWrites(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! column, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: `LeveeSchema.ParentWrites`: `table` a parent's own rows its members write (an organization's profile), read as `LeveeMigrationBuilderExtensions.EnableScopeParentIsolation`'s are, written by a member's write at the parent's level and by the platform.
- `static EnableScopeParents(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! partitionColumn, string! parentColumn, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: `LeveeSchema.ScopeParents`: `table` names each partition's parent, a row per partition (a project, in `partitionColumn`, under its organization, in `parentColumn`). After the table's own policy, one only the platform writes: `LeveeMigrationBuilderExtensions.EnableScopePartitionReadOnly`, `LeveeMigrationBuilderExtensions.EnableScopeParentIsolation` or `LeveeMigrationBuilderExtensions.ShareAcrossScopes`; or `LeveeMigrationBuilderExtensions.EnableScopeParentWrites` on its parent column, whose members change a partition's other columns and never its parent.
- `static EnableScopePartitionIsolation(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! column, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: `LeveeSchema.PartitionIsolation`: `table` shared by every subscope of the partition its `column` names (a tenant's connections, read in its live and test modes alike).
- `static EnableScopePartitionReadOnly(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! column, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: `LeveeSchema.PartitionReadOnly`: `table` read by every subscope of the partition its `column` names (a project's own row, its plan), written by the platform alone.
- `static HoldAggregates<TContext>(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`
- `static HoldChildToRoot(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! key, string! root, string! rootKey, string! column) -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: In the migration that creates a child table, after its isolation: see `LeveeSchema.ChildOf`.
- `static KeepAfterEnding(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! reason, Levee.EntityFrameworkCore.KeptFor! period, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: `LeveeSchema.KeepAfterEnding`: `table`'s rows of an ended partition kept, for `reason`, `period` after the ending (`KeptFor.Ever` for no end).
- `static MakeAppendOnly(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`
- `static RemoveAtEnding(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: `LeveeSchema.RemoveAtEnding`: `table`'s rows of an ended partition removed as its ending finishes.
- `static ShareAcrossScopes(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! table, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: In the migration that creates `table`: see `LeveeSchema.Shared`.
- `static UpgradeLeveeSchema(this Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder! migrationBuilder, string! schema = "public") -> Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder!`: For an installation from an earlier release: `LeveeSchema.Upgrade`.

**`Levee.EntityFrameworkCore.LeveeModelBuilderExtensions`**

- `static AddLeveeAudit(this Microsoft.EntityFrameworkCore.ModelBuilder! modelBuilder, string! schema = "public") -> Microsoft.EntityFrameworkCore.ModelBuilder!`: Maps the audit table. Its DDL is `LeveeSchema.Sql`, not the model's, so migrations leave it alone.

**`Levee.EntityFrameworkCore.LeveeModuleModelAttribute`**: Generated: the module's mapping, on its Adapters assembly, naming the type whose `Map(ModelBuilder)` applies it.

- `LeveeModuleModelAttribute(System.Type! model) -> void`

**`Levee.EntityFrameworkCore.LeveeOwner`**: Work as the database's owner, outside any operation: a Tool's migrations and role bootstrap. Everything else reaches the database only inside an operation's unit of work (LEVEE018 holds this to Tools and tests).

- `static AcrossScopesAsync(System.Data.Common.DbTransaction! transaction, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Holds `transaction`, the owner's own, across every scope and every holder's rows until it ends. Levee forces row-level security, so its policies bind the tables' owner too: a Tool's bootstrap write (the first operator, seeded before any exists to add one through the platform) is refused without it. A Tool's alone (LEVEE018).
- `static AcrossScopesAsync(System.Data.Common.DbTransaction! transaction, string! schema, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: As `LeveeOwner.AcrossScopesAsync`, where Levee's objects are in `schema`.
- `static AdoptClientAsync(System.Data.Common.DbTransaction! transaction, string! scopeKey, System.Guid id, string! clientId, byte[]! secretSha256, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Adopts a client an app already has (from the provider it moves from) as a registered client of `scopeKey`, in the owner's own transaction: `clientId` is the app's own, held by the row for good, and `secretSha256` the SHA-256 of its secret's UTF-8 bytes, the one hash Levee keeps, so a secret that's high-entropy, as a client's is, is all it's fit for. Limited to `access`, let in at once, and pending until its first token, which makes the provider's copy with the secret it presents. A rerun with the same values keeps the row as it is (revoked, or active, included); an id or row another holds is refused. A Tool's alone (LEVEE018).
- `static AdoptClientAsync(System.Data.Common.DbTransaction! transaction, string! scopeKey, System.Guid id, string! clientId, byte[]! secretSha256, System.Collections.Generic.IReadOnlyCollection<string!>! access, string! schema, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: As `LeveeOwner.AdoptClientAsync`, where Levee's objects are in `schema`.
- `static BackfillClaimAsync(System.Data.Common.DbTransaction! transaction, Levee.ClaimKind kind, string! key, string! partition, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Claims `key` for `partition` under the parent the partition is mapped to, in the owner's transaction held across scopes (`LeveeOwner.AcrossScopesAsync`): a Tool's backfill of what was written before claims were (a conversation's route, an event already written), so that routing that reads them finds them. A claim made already, live or by an earlier run, is kept, never moved; a partition with no parent claims nothing. The partition's mapping row is held for share, so a move waits for the backfill's commit.
- `static BackfillClaimAsync(System.Data.Common.DbTransaction! transaction, Levee.ClaimKind kind, string! key, string! partition, string! schema, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: As `LeveeOwner.BackfillClaimAsync`, where Levee's objects are in `schema`.
- `static GrantMembershipAsync(System.Data.Common.DbTransaction! transaction, string! partition, string! subject, System.Collections.Generic.IReadOnlyCollection<Levee.MembershipRole!>! roles, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Makes `subject` a member of `partition` holding `roles`, in the owner's own transaction: a Tool's bootstrap of a partition's first member (its owner, the top role), before anyone is there to grant it through an operation. A membership there already is kept as it is, so a rerun never demotes anyone. Its partition's kept reads are dropped as it commits. Nothing here checks the roles are declared (the Tool knows none). A Tool's alone (LEVEE018).
- `static GrantMembershipAsync(System.Data.Common.DbTransaction! transaction, string! partition, string! subject, System.Collections.Generic.IReadOnlyCollection<Levee.MembershipRole!>! roles, string! schema, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: As `LeveeOwner.GrantMembershipAsync`, where Levee's objects are in `schema`.
- `static GrantParentMembershipAsync(System.Data.Common.DbTransaction! transaction, string! parent, string! subject, System.Collections.Generic.IReadOnlyCollection<Levee.MembershipRole!>! roles, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Makes `subject` a member of `parent` (an organization) holding `roles`, in the owner's own transaction: a Tool's import of an existing installation's members into Levee's, as `LeveeOwner.GrantMembershipAsync` is a partition's. A membership there already is kept as it is, so a rerun never demotes anyone; the parent's key is the one its column spells. The memberships it leaves at commit must include a holder of the top role, which nothing here checks (the Tool knows no roles): import the owner too, and a subject already a member keeps their roles. Every kept read is dropped as it commits, since the roles reach every partition under the parent. A Tool's alone (LEVEE018).
- `static GrantParentMembershipAsync(System.Data.Common.DbTransaction! transaction, string! parent, string! subject, System.Collections.Generic.IReadOnlyCollection<Levee.MembershipRole!>! roles, string! schema, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: As `LeveeOwner.GrantParentMembershipAsync`, where Levee's objects are in `schema`.
- `static Run() -> System.IDisposable!`: Lets the context run commands outside an operation until disposed.

**`Levee.EntityFrameworkCore.LeveePostgresServiceCollectionExtensions`**

- `static AddLeveePostgres<TContext>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`
- `static AddLeveePostgres<TContext>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Func<System.IServiceProvider!, Npgsql.NpgsqlDataSource!>! listen) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`

**`Levee.EntityFrameworkCore.LeveeSchema`**: Levee's schema in Postgres: the scope functions RLS policies call, and the audit table, append-only and scope-isolated. Everything is qualified by the schema it lives in (`public` unless an app keeps its tables elsewhere), so policies and grants hold whatever a role's `search_path` is.

- `static AppendOnly(string! table, string! schema = "public") -> string!`: Refuses every update and delete on `table`, whoever asks, but, where the table's kept for a period after a partition ends (`LeveeSchema.KeepAfterEnding`), Levee's removal of its rows past that period, whichever is declared first.
- `const AuditTable = "levee_audit" -> string!`
- `static ChildOf(string! table, string! key, string! root, string! rootKey, string! column) -> string!`: Holds a child row's scope to its root's: a key from `table`'s (`key`, `column`) to `root`'s (`rootKey`, `column`), deleted with it, so a child under a root is always the root's scope and loads whenever it does. Beside the child table's own `LeveeSchema.Isolation` on `column`, the same policy as its root's; both are checked as the app starts. The root gets the unique key it needs once, however many child tables it holds. The key compares the two scopes as their column's type does, so both are a key's type (`LeveeSchema.KeyTypes`) under a deterministic collation: a case-insensitive one would hold a child spelled `ACME` under a root of `acme`, which the policies keep apart.
- `static Create(string! schema = "public") -> string!`: Run by the schema's owner, before anything uses Levee: in a migration, `LeveeMigrationBuilderExtensions.AddLeveeSchema`. Safe to run again: what's there is kept, never dropped or rewritten, and what's missing is made, so on an installation of this release it changes nothing, and on one from an earlier release it does what `LeveeSchema.Upgrade` does.
- `static CredentialLeads(Levee.CredentialLeads! leads, string! schema = "public") -> string!`: Writes `leads` as the app's credential leads, in place of what was there: run by the schema's owner after `LeveeSchema.Modules` installs API access (`Levee.ApiAccess`), by a Tool from the one declaration the Host composes with (`o.CredentialLeads(...)`), or in a migration (`migrationBuilder.Sql(LeveeSchema.CredentialLeads(...))`, the leads written there as literals); the Host doesn't start where they differ. Where API access isn't installed at this release's version, it's installed first, as `LeveeSchema.Modules` would, so a migration from before the module keeps working; one installed by a newer release is refused before anything changes. On a schema from before 0.17.0, which records no modules (a migration of then, pending when the packages moved, runs before the upgrade's), the leads are written as that release wrote them, and the modules' step after the upgrade installs API access over them. Refused, in a transaction at read committed, while a client Levee made is under a registered client's lead these drop, or a live key under a key's (keep it in `CredentialLead.Retired`), or an adopted client's id, in any schema of the database, starts with one of them. One statement, safe to run again.
- `static DrainGrants(string! role, string! schema = "public") -> string!`: What a drain's role may reach, run by the owner after `LeveeSchema.Grants`: the audit and the aggregates it names, every scope's (a policy of their own, for this role alone), and the tables and functions each Levee module installed here declares for a drain (the events module's: each drain's cursor, what it rejected for good, and the owner's replay of those taken and settled through two functions), each table with only the privileges declared, and nothing else. Like `LeveeSchema.Grants`, it resets the role to that list (whatever it held from before, in any schema, is revoked), and refuses one that would still reach more, so it's run again on a role reused from an earlier setup. A role of its own, never the app's runtime role, which reads one scope at a time, nor the jobs role, which reaches none of the app's tables: a drain reads every scope's audit. It writes nothing of the app's and reads none of its tables.
- `static Drains(System.Collections.Generic.IReadOnlyList<string!>! roles, string! schema = "public") -> string!`: Every drain's role the app declares (`LeveeOwnerPlan.DrainLogins`, each login's role), granted as `LeveeSchema.DrainGrants` grants one, and every role granted as a drain's before and named no longer stripped of what that granted (the audit's drain policies for it, its select on the audit, the privileges each module declares on its drain tables and functions, its use of the schema), nothing else of it touched. The roles are kept by oid in `levee_drain_role`, so a renamed role is still the one granted; the first run reads a database an earlier release granted for the roles its audit's drain policies name, and later runs take only what they recorded, so a drain the owner grants by hand stays. Run by the owner after `LeveeSchema.Grants`, in the grants' transaction, every deploy.
- `static Feed(string! table, string! key, string! schema = "public") -> string!`: Holds `table`'s feed (`LeveeFeedExtensions.HasFeed`): every insert's `levee_txid` is its own transaction's, whatever the insert said, and an update of it or of `key` is refused, so no row is ever placed behind a cursor already handed out. Run by the owner after the column is added; safe to run again. `schema` is where Levee's functions are.
- `static FillSearch(string! schema = "public") -> string!`: Each owner step a table under search needs run after the migrations: the generations still filling, a batch at a time, each its own transaction, so the app's writes go on between them; then the words a contended or repeatable-read delete left, dropped where nothing holds them. Nothing where no table is searched. Run as one statement outside any transaction (the Tool's, after `MigrateAsync`, or the owner's on a schedule), since it commits as it goes.
- `static Grants(string! role, string! schema = "public") -> string!`: What the app's runtime role may reach, run by the owner: exactly the tables row-level security holds, a policy of this installation's on each (`LeveeSchema.Isolation`, `LeveeSchema.Shared`), and nothing else. A table without one is unreachable, not refused later: whatever names it (an unmapped table, raw SQL, another schema) is denied by Postgres. It resets the role to that list (a grant of the role's from before, in any schema, is revoked) and names the role, so a table isolated afterwards, by a later migration, is granted as its policy is made. The audit it reads, and adds to only through `levee_audit_write`, at the transaction's time. Run before any grant of the app's own (Oxbow's, a table with a policy of its own), which it would revoke.
- `static HoldAggregates(Microsoft.EntityFrameworkCore.Metadata.IModel! model, string! schema = "public") -> string!`: Holds every aggregate `model` maps (0.9.0): its root's table and each of its child tables get Levee's triggers, so a write past the unit of work (raw SQL, a set-based update) is held as the unit of work's own are; and every table mapping an `OAuthGrant` (0.12.0) retires the grant a row no longer names, however it was removed or replaced. Safe to run again, and run by the owner in a migration after the tables: a table, or a column, the database doesn't have yet is left for the migration that makes it, which calls it again. The Host refuses to start while a mapped aggregate isn't held.
- `static HolderIsolation(string! table, string! column, string! schema = "public") -> string!`: Row-level security on `table` by the holder its `column` names, inside the scope its own isolation already holds it to (`LeveeSchema.Isolation` or `LeveeSchema.PartitionIsolation`, run first): a row with a holder is read and written only by an operation holding the same one, compared exactly, or by one reaching every holder (`Holders.Any`); a row with none by every operation its scope admits. Restrictive, so it only narrows what the scope's policy admits, the platform's included. Any other policy on the table, or no scope's, refuses it. Safe to run again; another of Levee's installers run on the table later keeps it, and the Host's start holds it to exactly this.
- `static Isolation(string! table, string! column, string! schema = "public") -> string!`: Row-level security on `table`: an operation sees and writes only rows whose `column` is its scope, spelled exactly as the column's own text (`LeveeSchema.Keyed`); a platform operation, every row. Forced, so even the table's owner is held to it. `schema` is where Levee's functions are. Run on a table under another of Levee's isolations it takes their place, and kept reads move on. A parent's rows, read by its partitions: `LeveeSchema.ParentIsolation`.
- `static KeepAfterEnding(string! table, string! reason, Levee.EntityFrameworkCore.KeptFor! period, string! schema = "public") -> string!`: `table`'s rows of an ended partition kept after it ends, every scope's and holder's, for `reason` (the law's, a dispute's, said as a person reads it), for `period` after the ending, or for ever where it's `KeptFor.Ever`. Run by the owner in a migration, after the table's isolation (the table must be one `levee_scope()` holds to a partition); declared again, it replaces what was. A table renamed or made again loses its declaration, and an ending refuses its rows until it's declared again. Past the period, Levee's sweep removes them (its jobs', or `LeveeSchema.SweepExpiredKeys`); a period is refused for a table that's partitioned, inherits or is inherited from, is held to a scope by more than one column, or carries a policy of the app's own. A table append-only too gives its rows up only to the installation's expiry role, which the owner makes here: one that can't make roles is refused, with the fix.
- `static Modules(System.Collections.Generic.IEnumerable<Levee.LeveeModule!>! modules, string! schema = "public") -> string!`: The Levee modules the app composes, installed after Levee's own schema, run by the owner after the app's migrations and before the roles' grants, every deploy: `LeveeSchema.Modules(LeveeComposition.Modules)` in the Tool. Each module's schema in the order they follow one another, recorded with its version and the functions its roles execute, which `LeveeSchema.Grants` and `LeveeSchema.DrainGrants` give back. Safe to run again. One statement under the owner's locks: two owners at once take turns, and a module that fails leaves every one as it was, however the statement is run (a migration's script, `psql`, a command). Refused, before anything changes, where Levee's own schema doesn't record modules yet, or where a module's installed schema is newer than its package here. Empty where the app composes none: a module it doesn't compose installs nothing.
- `static ParentIsolation(string! table, string! column, string! schema = "public") -> string!`: Row-level security on a parent's own table (an organization's members, its vendor connections): every partition of the parent `column` names reads its rows, in every subscope (a project's live and test modes alike), and no other partition does; only a platform operation writes them, as a `LeveeSchema.Shared` table is written. Run on a table that was `LeveeSchema.Shared` it takes that policy's place in the same statement; any policy that isn't Levee's is refused, since Postgres admits a row any one policy admits. Where a parent is declared (`LeveeSchema.ScopeParents`), `column` is the type of its parent column. Forced, and checked as the app starts as any policy is.
- `static ParentWrites(string! table, string! column, string! schema = "public") -> string!`: `LeveeSchema.ParentIsolation`'s reads, and a parent's own table its members write (0.18.0): a member's write at the parent's level (`Level = ScopeLevel.Parent`, its input naming the parent) inserts, changes and deletes the rows of the parent their membership there pins, and of no other, as the platform does every parent's. No partition's write and no caller held to the parent by its credentials writes them. On the table naming each partition's parent (`LeveeSchema.ScopeParents`), `column` is its parent column, and a member changes a partition's other columns alone: making, moving or removing a partition stays the platform's. Takes the place of Levee's own policies on the table; any other is refused. Every Host, worker and image the app could roll back to runs 0.18.0 or later before a table is moved to it.
- `static PartitionIsolation(string! table, string! column, string! schema = "public") -> string!`: Row-level security on `table` by the scope's partition: an operation sees and writes only rows whose `column` is the partition of its scope's key (what's before its first `:`, the whole key when it has none), so every subscope of one partition (a tenant's live and test modes) shares the rows; a platform operation, every row. Forced, as `LeveeSchema.Isolation` is, and checked as the app starts as any policy is.
- `static PartitionReadOnly(string! table, string! column, string! schema = "public") -> string!`: Row-level security on `table` by the scope's partition, read-only to it: an operation reads only the rows whose `column` is its scope's partition, in every subscope, as `LeveeSchema.PartitionIsolation` reads them, and writes none; only a platform operation writes, as a `LeveeSchema.Shared` table is written. Run on a table under another of Levee's isolations it takes their place in the same statement; any policy that isn't Levee's is refused, since Postgres admits a row any one policy admits. Forced, and checked as the app starts as any policy is.
- `static PlatformOnly(string! table, string! schema = "public") -> string!`: Row-level security on a table no tenant reaches (secrets, staff, a challenge sent before anyone exists): only a platform operation reads or writes it, and every other operation sees no row and writes none. Forced, granted and checked at start as `LeveeSchema.Isolation` and `LeveeSchema.Shared` are, where a policy of the app's own is neither granted nor vouched for.
- `static ProcessJobTable(string! jobs = "public.oxbow_job", string! schema = "public") -> string!`: Names Oxbow's job table `jobs` as one whose processes' keys Levee's sweep releases, once each job's row is gone: run by the owner after Oxbow's tables (`dotnet levee db schema --jobs` does; `LeveeSchema.Upgrade` names Oxbow's own where it's already there). The sweep reads no other table, and refuses one not named here, so a process's keys stay until it is.
- `static RemoveAtEnding(string! table, string! schema = "public") -> string!`: `table`'s rows of an ended partition, every scope's and holder's, removed by Levee as the write that ends it finishes, after its handler's last save: what reaches rows the handler can't (another subscope's, another holder's, a table only the platform writes). Each must then hold none of the partition's rows; a row another table still references stays, and fails the ending. Run by the owner in a migration, after the table's isolation; declared again, it replaces what was.
- `static ReplayRejected(string! drain, System.Collections.Generic.IReadOnlyCollection<string!>? eventIds = null, string! schema = "public") -> string!`: The events `drain` rejected for good, asked for again: every one, or those of `eventIds`. Run by the database's owner; the drain's next run delivers each as it was kept, to the drain as it is now. Asking again before it's delivered changes nothing; where no drain's rejections were ever kept, nothing.
- `static Roles(params string![]! roles) -> string!`: The app's login roles (the runtime role, the jobs role, a drain's), made where they aren't, as logins with no password, and held where they are to what Levee's grants and the Host's start accept: no superuser, no bypassing row-level security, no making roles or databases, no replication. PUBLIC's defaults that reach the app's schema are revoked (`create` and `usage` on `public`, `temporary` on the database), so a login Levee's grants don't name can't use `public` through PUBLIC. Run before the grants, each deploy, safe to run again, by a role that makes roles: the owner, or a managed database's master. Each of PUBLIC's grants is revoked as the role that made it (the owner's as the owner), so where PUBLIC still holds one the role running this is that role, inherits it, or can `set role` to it (RDS's master granted the owner `with inherit false, set true`), and is refused naming the grant otherwise; where PUBLIC holds nothing there's nothing to revoke. Each role's password, or the hosting's own way in (an IAM token), is the Tool's to set from its secrets: Levee never holds one.
- `static ScopeParents(string! table, string! partitionColumn, string! parentColumn, string! schema = "public") -> string!`: Names `table` as where each partition's parent is: its `partitionColumn` is a scope's partition (what's before the key's first `:`, a project), its `parentColumn` the parent above it (an organization). Levee keeps a mapping in step with the table, statement by statement, and a table under `LeveeSchema.ParentIsolation` is read by every partition of its parent's alone. Moving a partition to another parent is an update of its row. Refused unless the partition column is unique by itself, both columns are not null, and the table is held by `LeveeSchema.ParentIsolation`, `LeveeSchema.Shared` or `LeveeSchema.PartitionReadOnly`, which only the platform writes, so no partition chooses its own parent; and refused for a second table, since a schema has one hierarchy. Run by the owner after the table's policy; the rows already there are mapped as it runs.
- `static Shared(string! table, string! schema = "public") -> string!`: Row-level security on a table every scope reads (plans, countries, feature flags), which only a platform operation writes. Every table the app's context maps has a policy, this one or `LeveeSchema.Isolation`: one with none is refused before the first operation, so a forgotten policy fails closed instead of opening the table to every tenant.
- `static Sql { get; } -> string!`: Levee's objects in `public`: `LeveeSchema.Create`.
- `static SweepExpiredKeys(string! schema = "public") -> string!`: Removes the keys whose lifetime has passed, every scope's, the once markers past their keeping that no job's end still waits on, the consents no one decided on and attempts past their lifetime, and a kept table's rows of an ended partition past the period it's kept for (`LeveeSchema.KeepAfterEnding`), run by the owner: for an app no process of which works a queue, on a schedule of its own, since Levee's jobs sweep them every few minutes wherever one does. A table whose rows it can't remove is a warning, with why and the fix, and the rest go on. A key past its lifetime is claimed afresh whether or not this has run; this only keeps the table small.
- `static Upgrade(string! schema = "public") -> string!`: What later releases add to an installation from before them: the audit's select and insert policies (0.0.1-alpha.2), idempotency keys (0.0.1-alpha.3), the aggregates each audit record names, its result and how it came in, and the transaction that wrote it, which product events are drained by (0.0.1-alpha.5), the record of each billed vendor send (0.0.1-alpha.5.1), the page and element a web says a write came from (0.0.1-alpha.6), the generation each partition's kept reads are under (0.0.1-alpha.6.1), the parent above each partition (0.0.1-alpha.6.3), and, in 0.0.1-alpha.6.6, a caller held to a parent, its reads at the parent's level and its claims across the parent's partitions, and each job's end with the job a billed send was made in, in 0.0.1-alpha.6.7 a vendor's deliveries, kept before they're acknowledged, in 0.0.1-alpha.6.9 a delivery bound to the platform, and in 0.8.0 who belongs to each partition and the invitations to each partition, in 0.9.0 each quota's count, a billed send's writers counted in no read's generation, and the markers of effects done once, and in 0.10.0 the origin of a billed send's tenant endpoint, who belongs to each parent and the invitations to it, a drain's rejected events asked for again, and a quota's count by a member's keyed value, and in 0.11.0 each connection's OAuth grant for a vendor and the secret a vendor's idempotency key is made under, and in 0.15.0 each of Levee's isolation policies on an app's table comparing its key exactly, and in 0.17.0 where Levee's modules are recorded, the holder inside a scope, and that holder kept with each idempotency key, once marker, audit record, billed send and job end, and in 0.17.1 the idempotency keys and once markers keyed by that holder's SHA-256 once it's long, so a holder of any length fits, and in 0.18.0 each of Levee's calls in the policies its installers wrote read once a statement, and in 0.23.0 each recorded meter's report, and in 0.32.0, where a table is searched, its search's code written again in place. API keys (0.8.0), registered clients (0.10.0) and credential leads (0.15.0) are API access's, and the platform's grants of staff (0.12.0) sign-in's (Levee.Identity), each a module of Levee's own from 0.17.0: an installation from before keeps them, and the module's install takes them over; so are a vendor's deliveries (0.0.1-alpha.6.7 to 0.12.0), the inbound module's. Part of `LeveeSchema.Create`, and run alone by the owner to bring an earlier installation up to date (`LeveeMigrationBuilderExtensions.UpgradeLeveeSchema`). Safe to run again, so a migration history that has both makes them once.

**`Levee.EntityFrameworkCore.LeveeSearchExtensions`**: Record search: what an app's search box finds a record by, from whatever someone half remembers.

- `static HasSearch<T>(this Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T!>! entity, System.Action<Levee.EntityFrameworkCore.SearchBuilder<T!>!>! search) -> Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T!>!`
- `static SearchAsync<T>(this System.Linq.IQueryable<T!>! query, string! text, int take, Levee.EntityFrameworkCore.SearchTypos typos, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.SearchPage<T!>!>!`
- `static SearchAsync<T>(this System.Linq.IQueryable<T!>! query, string! text, int take, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.SearchPage<T!>!>!`

**`Levee.EntityFrameworkCore.LeveeSeparateContextServiceCollectionExtensions`**

- `static AddLeveeSeparateContext<TContext>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder!>! configure) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`
- `static AddLeveeSeparateContext<TContext>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Action<System.IServiceProvider!, Microsoft.EntityFrameworkCore.DbContextOptionsBuilder!>! configure) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`

**`Levee.EntityFrameworkCore.ModuleModelAttribute`**: A module's part of the app's model, in the module's Adapters project: `internal static void Map(ModelBuilder modelBuilder)`, mapping the module's records as the app's context maps its own. The app's context applies it with `modelBuilder.MapModules()` in its `OnModelCreating`, its project referencing the module's Adapters, so every model of the context (the Host's, the Tool's, `dotnet ef`'s, `HoldAggregates`') has it.

- `ModuleModelAttribute() -> void`

**`Levee.EntityFrameworkCore.SearchBuilder<T>`**: What a record search reads of an entity's row (`LeveeSearchExtensions.HasSearch`): its words, forgiven typos and matched in any order across fields, and its identifiers, each matched whole by its own normalisation, never fuzzily.

- `Code(System.Linq.Expressions.Expression<System.Func<T!, object?>!>! field) -> Levee.EntityFrameworkCore.SearchBuilder<T!>!`: A code (an order number, a plate), matched whole, its case, accents and punctuation ignored: `ord-0012` is `ORD0012`.
- `Email(System.Linq.Expressions.Expression<System.Func<T!, object?>!>! field) -> Levee.EntityFrameworkCore.SearchBuilder<T!>!`: An email address, matched whole, its case ignored; a `+` or a `.` stays part of it.
- `Email(System.Linq.Expressions.Expression<System.Func<T!, object?>!>! field, bool nameAsWords) -> Levee.EntityFrameworkCore.SearchBuilder<T!>!`: An email address, matched whole, and, with `nameAsWords`, the part before its `@` searched as words too (`maria.garcia370@example.com` found by `maria.garcia`, `maria` or `garcia`, never by `example`): cut at a `+` tag, none without an `@`. The field isn't named in `SearchBuilder.Words` as well.
- `Phone(System.Linq.Expressions.Expression<System.Func<T!, object?>!>! field) -> Levee.EntityFrameworkCore.SearchBuilder<T!>!`: A phone number, matched by its digits: whole, or, typed with 7 digits or more, as the end of the stored number (`(415) 555-0123` finds `+1 415 555 0123`), ranked below a whole match.
- `Typos(Levee.EntityFrameworkCore.SearchTypos typos) -> Levee.EntityFrameworkCore.SearchBuilder<T!>!`: How many mistakes a word forgives: `SearchTypos.Forgiven` unless set.
- `Words(params System.Linq.Expressions.Expression<System.Func<T!, object?>!>![]! fields) -> Levee.EntityFrameworkCore.SearchBuilder<T!>!`: Fields searched by their words: case, accents and punctuation ignored, typos forgiven, the last word a prefix. A field is text, or a whole number (a model year, a stock number) read as its digits.

**`Levee.EntityFrameworkCore.SearchTypos`**: How many mistakes a searched word forgives. A word with a digit in it, of any script, is never forgiven one.

- `Fewer = 1 -> Levee.EntityFrameworkCore.SearchTypos`: None up to four letters, one in five to eight, two beyond.
- `Forgiven = 0 -> Levee.EntityFrameworkCore.SearchTypos`: None in a word of one or two letters, one in three to five, two beyond.
- `None = 2 -> Levee.EntityFrameworkCore.SearchTypos`: None: a word matches as written, as a prefix (the last), inside another, or typed together or apart.

**`Levee.EntityFrameworkCore.SeparateContextAttribute`**: A DbContext of a separate bounded context: a generic subdomain the app doesn't model (identity: OpenIddict's stores), its tables apart from the app's, used by the library it serves and never by the app's own code (LEVEE018). Levee's unit of work, guard and row-level security check are the app's context's alone; this one is outside every operation. It names the library it serves, and maps that library's entities alone (or the app's subclasses of them): startup refuses it if it maps anything else, or a table the app's context maps, since the app's own data is the app's context's.

- `Library { get; } -> string!`
- `SeparateContextAttribute(string! library) -> void`

## Levee.Admin

**`Levee.Admin.AdminModule`**: Levee's module of the platform's staff's admin over what its core and its jobs run: every tenant's jobs, and the audit. Its operations are staff's alone, in the catalog of every root that composes it, by referencing it from the project that declares the app's context; each is answered where the Host runs Levee's jobs and its store, and refused with the fix where it doesn't.

- `AdminModule() -> void`

## Levee.ApiAccess

**`Levee.ApiAccess.ApiAccessModule`**: API access: the API keys and OAuth clients a scope issues (`IApiKeys`, `IRegisteredClients`), and the leads the app's credentials are written with (`CredentialLeads`), in the app's database. What only a Host serves, the key scheme, is its Host side's (`Levee.ApiAccess.Host`); the access a credential limits its caller to stays the pipeline's, in Levee's core.

- `ApiAccessModule() -> void`

## Levee.Events

**`Levee.Events.DrainOptions`**: How one drain reads the audit and its share of what's observed.

- `Attempts { get; set; } -> int?`: How many times in a row a batch may fail transiently before it's sent an event at a time, and an event failing alone while the rest of its batch is taken is rejected (recorded, counted, replayable): null, the default, for never, the batch retried whole however long. A refusal is sent an event at a time whatever this is. Set it only for a receiver that dedupes on `ProductEvent.EventId`: an event sent alone is a batch of its own id, and may repeat one whose answer was lost.
- `BatchSize { get; set; } -> int`: How many audit records one read takes: at least one.
- `ConnectionString { get; set; } -> string?`: The drain role's connection string, verified TLS outside Development as every data source is; `DrainOptions.DataSource` is the shape, from the app's settings. A role of its own, granted `LeveeSchema.DrainGrants(role)`, which reads every scope's audit, its cursor and its rejections; it revokes nothing, so the role is a fresh one. Never the app's runtime role, which reads one scope at a time.
- `DataSource { get; set; } -> System.Func<System.IServiceProvider!, Npgsql.NpgsqlDataSource!>?`: The drain role's data source, where it's built rather than given as a string (`LeveeDataSource.Create(configuration, environment, "drain")`, or with callbacks a connection string can't carry): made once per process, and disposed with it. Set this or `DrainOptions.ConnectionString`, never both.
- `DrainOptions() -> void`
- `Filter { get; } -> Levee.DrainFilter!`: What this drain takes: everything, unless narrowed.
- `Interval { get; set; } -> System.TimeSpan`: How often the drain's job runs: at least a second, as Oxbow's periodic schedule allows.
- `Login { get; set; } -> string?`: The drain role's login, its key under `Postgres:Logins` (`drain`): the conventional shape, its data source made as every login's is (`LeveeDataSource.Create`), and what the Tool grants as the drain's role, read from the same declaration (`LeveeOwnerPlan`). Set this, `DrainOptions.DataSource` or `DrainOptions.ConnectionString`, one alone; with either of the others, the owner grants the role by hand.
- `ObservedCapacity { get; set; } -> int`: How many observed events wait for this drain in each process before the newest are dropped and counted.
- `ObservedFlush { get; set; } -> System.TimeSpan`: How long observed events gather in each process before they're sent, unless a batch fills first: with `DrainOptions.Interval` and `DrainOptions.BatchSize`, the latency what's downstream of the drain sees.
- `Queue { get; set; } -> string?`: The queue the drain's job is enqueued on: one some process works.
- `RunFor { get; set; } -> System.TimeSpan`: How long one run of the job delivers before it ends and leaves the rest to the next, inside Oxbow's job timeout.
- `Schema { get; set; } -> string!`: The schema Levee's objects are in.
- `WakeOnCommit { get; set; } -> bool`: Whether a write that commits an event this drain may take starts its run at once, rather than at its next `DrainOptions.Interval`: off unless set. Each process sends the wake after the commit, and a process working `DrainOptions.Queue` enqueues the drain's job on it; the schedule stays, delivering what a wake missed (a process that died between the commit and the wake, one that polls only). Turn it on once every worker runs this release.

**`Levee.Events.EventsModule`**: Product events' drains, a module of Levee's own: its tables installed by the owner's `LeveeSchema.Modules`, its drains declared where the app composes (`o.Events(e => e.Drain(...))`), and each drain's committed side an Oxbow periodic job that reads the audit past the drain's own cursor, one run at a time across every process, retried with Oxbow's backoff, scheduled where a process adds Levee's jobs and works a queue; its observed side a buffer of its own in every process that composes it. On Oxbow, since a loop of its own would run on every node at once. Composed by the generated `LeveeComposition.Modules`, never by hand.

- `EventsModule() -> void`

**`Levee.Events.EventsOptions`**: The drains of product events the app declares, where it composes its operations: `o.Events(e => e.Drain(...))`.

- `Drain(string! drain, Levee.EventsFrom from, System.Func<System.IServiceProvider!, Levee.IEventDrain!>! create, System.Action<Levee.Events.DrainOptions!>! configure) -> Levee.Events.EventsOptions!`: A product-event drain, `drain` by name. Drains are independent: each has its own cursor, buffer, filter and losses, so one that's slow or failing holds back no other.
- `EventsOptions() -> void`

**`Levee.LeveeEventsOptionsExtensions`**

- `static Events(this Levee.LeveeOptions! options, System.Action<Levee.Events.EventsOptions!>! configure) -> Levee.LeveeOptions!`: The app's product-event drains (Levee.Events, referenced from the project that declares the app's context), declared where it composes its operations: `AddLeveeOperations(configuration, o => o.Events(e => e.Drain(...)))`.

## Levee.Identity

**`Levee.Identity.IdentityModule`**: Sign-in, a module of Levee's own: what every process composing the app needs of it, the platform's staff (`IStaff`, declared `o.Staff()`) and where a supplied scheme's secret is sealed (`AddLeveeSchemeSecrets`). What only a Host serves (Identity's users, OpenIddict's server, the sign-in pages, a store and a role of their own) is its Host side's, `Levee.Identity.Host`, which a Host activates with `builder.AddLeveeHost(host => host.Identity(...))` and maps with `app.MapLeveeHost()`.

- `IdentityModule() -> void`

**`Levee.Identity.LeveeSchemeSecrets`**: Where a confidential supplied scheme's secret is sealed: the Composition's to declare, since it names the Domain root.

- `static AddLeveeSchemeSecrets<TRoot, TCredential>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Linq.Expressions.Expression<System.Func<TRoot!, Levee.Sealed<TCredential!>?>!>! column, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! issuer, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! secret) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`

**`Levee.StaffOptionsExtensions`**

- `static Staff(this Levee.LeveeOptions! options) -> Levee.LeveeOptions!`: Declares that Levee keeps the platform's staff (`IStaff`): granted by address or email domain in the platform's write, matched as each person signs in through Levee.Identity's Host side, and held as each staff token is used. Levee.Identity's, a module of Levee's own the app composes by referencing it from the project that declares its context.

## Levee.Inbound

**`Levee.Inbound.InboundModule`**: A vendor's deliveries, a module of Levee's own: the inbox its sources (`AddLeveeInbound`) keep what they accept in, its tables installed by the owner's `LeveeSchema.Modules`; each delivery's processing, each poll and each held socket an Oxbow job of its own kind, made by the inbox's functions alone; its webhook route the Host side's (`Levee.Inbound.Host`). The binding a delivery holds its caller to stays the pipeline's, in Levee's core. Composed by the generated `LeveeComposition.Modules`, never by hand.

- `InboundModule() -> void`

## Levee.Invitations

**`Levee.InvitationOptions`**: How Levee's invitations are delivered, configured where the app composes its operations (`AddLeveeOperations(configuration, o => o.Invitations(i => i.Deliver(...)))`). Without a delivery, an invitee finds theirs once signed in (`IInvitations.MineAsync`).

- `Deliver<TOperation>(System.Func<Levee.InvitationDelivery!, TOperation>! send) -> Levee.InvitationOptions!`
- `DeliverToParents<TOperation>(System.Func<Levee.InvitationDelivery!, TOperation>! send) -> Levee.InvitationOptions!`
- `InvitationOptions() -> void`

**`Levee.InvitationOptionsExtensions`**

- `static Invitations(this Levee.LeveeOptions! options, System.Action<Levee.InvitationOptions!>! configure) -> Levee.LeveeOptions!`: Configures Levee's invitations, a module of Levee's own the app composes by referencing Levee.Invitations.

**`Levee.Invitations.InvitationsModule`**: Invitations by address, a module of Levee's own: `IInvitations` on its tables, an invitation's acceptance by the invitee's joining write (`Joins = Join.Invited`, decided by Levee's core), what's pending to a person beside their memberships, and each invitation's delivery through the app's own operation, enqueued as the platform.

- `InvitationsModule() -> void`

## Levee.Organizations

**`Levee.Organizations.IParentFounding`**: The app's own record of an organization, made as Levee's `levee.orgs.found` makes its first owner: in the same transaction, so a founding refused leaves no row of the app's, and a row the app refuses founds nothing. Registered by the app where it keeps one (its name, its plan); without it, the founding makes the membership alone.

- `FoundAsync(string! parent, string! owner, Levee.OperationContext! context, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Makes the app's row for `parent`, its first owner `owner`, in the founding's transaction, before Levee makes the owner its member. A refusal answers the founding `orgs.refused`, of its kind and with its message.

**`Levee.Organizations.OrganizationsModule`**: The platform's directory, a module of Levee's own: its staff list the organizations Levee holds (`IMemberships.ParentsAsync`), found one with its first owner, and list, grant and revoke its members, as Levee's own operations, through any client they connect. Over core's memberships, so it installs nothing of its own.

- `OrganizationsModule() -> void`

## Levee.Plans

**`Levee.Plans.PlansModule`**: Levee's module of what the platform decides for each tenant: the plan it's on, the flags that turns on and the quota limits it allows, the platform's own setting of a flag for it, and its settings. Kept in three tables each partition reads its own rows of and only a platform operation writes; read in the operation's own transaction. In every process that composes it: `IPlans`, its answer to a flag the app's own source leaves to it, the gate refusing an operation behind a flag that's off, and each scope-counted quota's limit by the partition's plan. Composed by referencing it from the project that declares the app's context; an app never names it.

- `PlansModule() -> void`

## Levee.Webhooks

**`Levee.WebhookDue`**: A delivery due, as the app's delivery operation is made from it: its id, and the scope it was recorded in, which the operation runs in.

- `Delivery { get; init; } -> System.Guid`
- `Scope { get; init; } -> string!`
- `WebhookDue(System.Guid Delivery, string! Scope) -> void`

**`Levee.WebhookOptions`**: How Levee's webhooks are sent, configured where the app composes its operations (`AddLeveeOperations(configuration, o => o.Webhooks(w => w.Deliver(...)))`).

- `Attempts { get; set; } -> int`: How many attempts a delivery gets, since its write or its replay, before it has failed.
- `Deliver<TOperation>(System.Func<Levee.WebhookDue!, TOperation>! send) -> Levee.WebhookOptions!`
- `Every { get; set; } -> System.TimeSpan`: How often Levee's job looks for deliveries due: the most a recorded event waits once its write has committed.
- `Overlap { get; set; } -> System.TimeSpan`: How long the secret a rotation replaces still signs beside the new one, while the tenant moves to it.
- `RetryAfter { get; set; } -> System.TimeSpan`: The wait after a delivery's first failed attempt, doubled after each one since, to six hours at most.
- `TurnOffAfter { get; set; } -> int`: How many failed attempts in a row, its endpoint's answer or its silence, turn an endpoint off until its tenant turns it on.
- `WebhookOptions() -> void`

**`Levee.WebhookOptionsExtensions`**

- `static Webhooks(this Levee.LeveeOptions! options, System.Action<Levee.WebhookOptions!>! configure) -> Levee.LeveeOptions!`: Configures Levee's webhooks, a module of Levee's own the app composes by referencing Levee.Webhooks.

**`Levee.Webhooks.WebhooksModule`**: Outbound webhooks, a module of Levee's own: `IWebhooks` on its tables, each delivery recorded by a trigger on the audit in the write's own transaction, and sent after it commits by a periodic job, through the app's delivery operation and Levee.Http's provider for tenants' endpoints, signed as Standard Webhooks.

- `WebhooksModule() -> void`

## Levee.ApiAccess.Host

**`Levee.AspNetCore.LeveeApiKeys`**: API keys, resolved where the Host authenticates: a key presented as `Authorization: Bearer`, under the app's lead for keys, is read by its public id and the lead it was issued under in Levee's own read-only unit, its secret's hash compared in constant time, and becomes Levee's claims for the scope's client (`sub` its public id, `levee_caller` client, `levee_scope` its full scope key, a `levee_access` for each word it was issued, and `levee_holder` for a key issued for a holder), so `LeveeSignIn.Principal` makes the app's `[SignedIn(Caller.Client)]` record from it as from a registered client's token.

- `static AddLeveeApiKeys(this Microsoft.AspNetCore.Authentication.AuthenticationBuilder! builder) -> Microsoft.AspNetCore.Authentication.AuthenticationBuilder!`: Resolves an API key presented as a bearer token. With Levee.Identity's scheme the default, a key is sent here and any other bearer token to OpenIddict, with nothing more to wire.
- `const Scheme = "Levee.ApiKeys" -> string!`: The scheme a presented API key authenticates with.

## Levee.Identity.Host

**`Levee.Identity.AccessDeniedState`**: A page the account signed in can't open.

**`Levee.Identity.AccountName`**: What a password's name is, on a new account.

- `Email = 0 -> Levee.Identity.AccountName`: An email, confirmed by a code before the account is kept.
- `Phone = 1 -> Levee.Identity.AccountName`: A phone number with its country code, confirmed by a code before the account is kept.
- `Username = 2 -> Levee.Identity.AccountName`: A username, no address.

**`Levee.Identity.ApprovalForm`**: One call waiting for approval, as it was kept when it was asked.

- `Approve { get; } -> Levee.Web.PostTarget!`: Approves it, a button alone.
- `AskedAt { get; } -> System.DateTimeOffset`: When it was asked.
- `Client { get; } -> string!`: Who asked: a client by its name and id, or a session of the staff member's own.
- `Input { get; } -> string!`: Its whole input, as the call carried it.
- `Operation { get; } -> string!`: The operation's name.
- `Receipt { get; } -> string!`: The receipt the refused call carried, which its caller was told.
- `Summary { get; } -> string!`: What it does, its operation's summary; empty where it has none.
- `Where { get; } -> string!`: Where it runs: a partition, an organization, no one's scope, or the platform.

**`Levee.Identity.ApprovalsState`**: The destructive calls waiting for the signed-in staff member's approval, each approved once, then run when it's sent again.

- `Answered { get; } -> string?`: What happened to the approval just given; null otherwise.
- `Approvals { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Identity.ApprovalForm!>!`: The calls waiting, newest first.

**`Levee.Identity.ClientAttempt`**: A scope's client asking for a token, as the app's admission (`SignInMethods.AdmitsClients`) is asked it: its `client_id`, the full scope key it's bound to (mode and all), and the access words it was issued.

- `Access { get; init; } -> System.Collections.Generic.IReadOnlySet<string!>!`
- `Client { get; init; } -> string!`
- `ClientAttempt(string! Client, string! ScopeKey, System.Collections.Generic.IReadOnlySet<string!>! Access) -> void`
- `ScopeKey { get; init; } -> string!`

**`Levee.Identity.CodeState`**: A one-time code sent to an address: entered here, or sent again. With no form, the page offers `CodeState.SignIn`: `CodeState.Refused`, the address can't sign in here (or this visitor has asked for its hour's codes); otherwise the code's sign-in ended.

- `Address { get; } -> string?`: The address a code was sent to if it can sign in here: said the same whether it has an account, so never "sent". Null where there's no code's sign-in.
- `Authenticator { get; } -> bool`: The code asked for is the one the person's own authenticator app (the token provider a password's second factor names) shows: nothing was sent, so there's no `CodeState.Address` and nothing to send again, and it may be longer than six digits where the app's provider takes more.
- `Error { get; } -> string?`: Why the code didn't sign in, why the address can't, or why no new code was sent; null otherwise.
- `PerHour { get; } -> int`: How many codes an address is sent in an hour at most.
- `Refused { get; } -> bool`: The address can't sign in here, or no code was sent for this visitor's count and there's no earlier code to enter: `CodeState.Error` says why, and `CodeState.SignIn` is the way on.
- `SendAgain { get; } -> Levee.Web.PostTarget?`: A new code to the same address, a button alone; null where none is sent from here (a second factor's).
- `SignIn { get; } -> string!`: Back to sign-in, where the person was going.
- `SixDigits { get; } -> bool`: The code is one Levee made, six digits, so its input may say so; false where its form is its maker's: the app's vendor's (`o.SignIn.SmsCodes(send, check)`, at most 32 characters) or an authenticator's (`CodeState.Authenticator`).
- `Verify { get; } -> Levee.Web.PostTarget?`: The code: an input named `Code`. Null where there's no code to enter.

**`Levee.Identity.ConsentForm`**: One of the member's consents.

- `Consent { get; } -> Levee.Consent!`: The client, the resource, the words and when it was given.
- `Revoke { get; } -> Levee.Web.PostTarget!`: Revokes it, a button alone.
- `Where { get; } -> string!`: What its scope key is called, its key where the app names none; a sub-scope by its partition's name, `Acme (live)`; one across a whole parent (`Consent.Parent`) by the parent's name, never its key.

**`Levee.Identity.ConsentPartition`**: A scope key a consent could be given at: a partition, or one of its sub-scopes the app offers.

- `Chosen { get; } -> bool`: The partition whose words the page shows, and the radio checked.
- `Direct { get; } -> bool`: The member holds a membership of their own in it.
- `Key { get; } -> string!`: What's posted: a partition's key; a whole parent's, a value sealed to this consent.
- `Level { get; } -> Levee.ScopeLevel`: What a consent here acts at: a partition, or one of its sub-scopes (`ScopeLevel.Partition`); or, where the Host takes them (`t.ParentConnections()`), a whole parent (`ScopeLevel.Parent`), every partition under it, those made later included, and its own level: `ConsentPartition.Parent` is that parent, `ConsentPartition.Name` what the app calls it, and `ConsentPartition.Key` a value sealed to this consent, never the parent's key. Never chosen for the member, but where they connected this client to it before.
- `Name { get; } -> string!`: What it's called, its key where the app names none; a sub-scope by its partition's name, `Acme (live)`; a whole parent by the app's name for it, or "An organization you belong to", never its key.
- `Parent { get; } -> string?`: The parent whose membership reaches it, its key, where the member is one of that parent's members (beside a membership of their own or without one); for a whole parent's choice, that parent; null otherwise. Data for the app's page; Levee's shows no parent's key.

**`Levee.Identity.ConsentState`**: A member's answer to a third-party client: the client by the name it gave and the host it's known by (neither verified), where it returns, what it would be allowed and where. `ConsentState.Refused` where the request isn't one waiting for them.

- `const Allow = "allow" -> string!`: The decision that allows it.
- `Answer { get; } -> Levee.Web.PostTarget?`: The answer: a radio per partition named `ConsentState.PartitionField`, and two buttons named `ConsentState.DecisionField`, valued `ConsentState.Allow` and `ConsentState.Deny`. Null where `ConsentState.Refused`. A member's Allow grants what the page showed: where the partition posted would grant other words than `ConsentState.Words`, nothing is granted and the page comes back with that partition chosen (`ConsentState.Changed`).
- `Changed { get; } -> bool`: The member answered, and what the client would be granted at the partition they chose had changed since this page was shown (a role, a membership, a word that writes now), or wasn't the page's: nothing was granted, and this page shows it as it is now.
- `Choose { get; } -> Levee.Web.PostTarget?`: A member choosing where without answering: a form posting a radio per partition named `ConsentState.PartitionField`, answered with this page again showing what the client would be granted at the one chosen, the consent still waiting. Null for staff, and where `ConsentState.Refused`.
- `ClientHost { get; } -> string!`: The host its metadata document is at, or that it registered itself here.
- `ClientName { get; } -> string!`: The name the client gave.
- `Consents { get; } -> string!`: The member's consents, where one is revoked.
- `const DecisionField = "levee_decision" -> string!`: The decision's field.
- `const Deny = "deny" -> string!`: The decision that doesn't.
- `Loopback { get; } -> bool`: It returns to this device alone: allowed only if the member started this from an app on it.
- `More { get; } -> Levee.Web.PostTarget?`: The member's next page of the partitions they reach through a parent alone: a button alone, answering nothing. Null where there's no more, for staff, and where `ConsentState.Refused`. A page offers 50 of those, each with its sub-scopes; every partition of the member's own, the client's earlier connection and the partition chosen are on every page.
- `Omitted { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Identity.ConsentWord!>!`: For a member, the words the client asked for that their roles at the chosen partition (`ConsentPartition.Chosen`) don't grant, there or through its parent: left out of what it's granted. `ConsentState.Words` holds the rest. Empty for staff.
- `const PartitionField = "levee_partition" -> string!`: The partition's field.
- `Partitions { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Identity.ConsentPartition!>!`: Where it could act, one to choose: a radio named `ConsentState.PartitionField`, valued its key. For a member, the partitions they reach, by a membership of their own or through their parent's, each with the sub-scopes the app offers; the chosen one first, whose words the page shows. Where the Host takes whole parents (`t.ParentConnections()`), none is chosen until the member picks one, but for one they connected this client to before: `ConsentState.Words` and `ConsentState.Omitted` are empty, and `ConsentState.Choose` shows what a choice gets; an Allow is that choice's words shown, nothing granted.
- `RedirectHost { get; } -> string!`: Where it sends the member back to.
- `Refused { get; } -> string?`: Why there's nothing to answer; null otherwise.
- `Registered { get; } -> bool`: It registered itself here, rather than being known by its metadata document.
- `ResourceName { get; } -> string!`: The resource it would act on.
- `Select { get; } -> Levee.Web.PostTarget?`: Staff selecting without answering: a form posting the word boxes (`ConsentState.WordField`) and one `ConsentState.SelectField` valued `all`, `none`, `all:` or `none:` and a `ConsentWord.Group`, or `count`; answered with this page again, its boxes so, the consent still waiting. A write's box is kept only as this page showed it. Null for a member (`ConsentState.Choose` is theirs), and where `ConsentState.Refused`.
- `const SelectField = "levee_select" -> string!`: A selection's field.
- `Staff { get; } -> bool`: Staff connect it, for themselves, in no partition: each word is a checkbox named `ConsentState.WordField`, valued the word, checked where `ConsentWord.Selected`; what's checked is all it's granted. `ConsentState.Partitions` is empty. A write is granted only from the page that showed it as one: `ConsentState.Answer` carries what this page shows.
- `const WordField = "levee_word" -> string!`: A word's field, one per word staff select.
- `Words { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Identity.ConsentWord!>!`: What it would be allowed: each access word, by its line. For a member, those their roles at the chosen partition grant, there or through its parent (`ConsentState.Omitted` holds the rest): exactly what Allow grants. Empty where they grant none, which Allow refuses, and where no partition is chosen yet (`ConsentState.Partitions`).

**`Levee.Identity.ConsentWord`**: An access word a consent would allow, and what it lets the client do.

- `Group { get; } -> string!`: Its group on the page: what's before its first dot (`orders` for `orders.read`), the word itself where there's none.
- `Line { get; } -> string!`: What it lets a caller do, in the app's one line.
- `Mutates { get; } -> bool`: An operation declaring it writes: shown as changing data.
- `New { get; } -> bool`: Staff connecting the same client again: a word they didn't grant it last time (one it didn't ask for then, or one they left unticked), never selected for them. False on a first connection, and for a member.
- `Selected { get; } -> bool`: Whether its checkbox starts checked, for staff: on a first connection, a word that only reads; connecting the same client again, a word they granted it last time, a write among them only if it was one then too. Always true for a member, whose consent grants every word.
- `Word { get; } -> string!`: The word.

**`Levee.Identity.ConsentsState`**: The signed-in member's consents to third-party clients, each revoked at once with every token issued under it.

- `Consents { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Identity.ConsentForm!>!`: The member's consents.

**`Levee.Identity.CredentialForm`**: One credential waiting to be taken.

- `AskedBy { get; } -> string!`: Who asked: a client by the name it gave and its id, or "you".
- `Decline { get; } -> Levee.Web.PostTarget!`: Declines it: a button alone.
- `Pending { get; } -> Levee.Admin.CredentialPending!`: What it is, where it's bound, its words, the client that asked and when it lapses.
- `Take { get; } -> Levee.Web.PostTarget!`: Takes it, its secret shown once: a button alone.

**`Levee.Identity.CredentialsState`**: The credentials waiting for the signed-in staff member to take, and the one just taken, its secret shown once.

- `Pending { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Identity.CredentialForm!>!`: The credentials asked for and not yet taken.
- `Refused { get; } -> string?`: Why nothing was taken or declined; null otherwise.
- `Taken { get; } -> Levee.Admin.CredentialTaken?`: The credential just taken, its secret on this answer alone; null otherwise.

**`Levee.Identity.DeviceState`**: A device's approval: the code it shows entered (`DeviceState.Enter`), then the device allowed or not (`DeviceState.Approve`), then the outcome (`DeviceState.Answered`).

- `const Allow = "yes" -> string!`: The decision that allows it.
- `Answered { get; } -> string?`: The approval's outcome; null until there is one.
- `Approve { get; } -> Levee.Web.PostTarget?`: The answer, while `DeviceState.Client` waits: two buttons named `DeviceState.DecisionField`, valued `DeviceState.Allow` and `DeviceState.Deny`. Null otherwise.
- `Client { get; } -> string?`: The device's name, once its code is one pending approval.
- `const CodeField = "user_code" -> string!`: The code's field.
- `const DecisionField = "approve" -> string!`: The decision's field.
- `const Deny = "no" -> string!`: The decision that doesn't.
- `Enter { get; } -> string!`: Where the code is entered: a form of method `get` to it, an input named `DeviceState.CodeField`.
- `Refused { get; } -> string?`: Why a code entered isn't one to approve, said alike for every reason; null otherwise.
- `Unanswered { get; } -> string?`: Why allowing didn't go through this time, the code still pending; null otherwise.
- `UserCode { get; } -> string?`: The code, as the device shows it, for the person to compare.

**`Levee.Identity.ExternalLoginState`**: Back from an external provider: a login no account holds, the person choosing where it goes (`ExternalLoginState.New` or `ExternalLoginState.Link`); one waiting to be added to the account signed in (`ExternalLoginState.Add` or `ExternalLoginState.Decline`); or a sign-in that didn't finish (`ExternalLoginState.Error`).

- `Account { get; } -> string?`: The name its provider gave the person, where it gave one and the login is to be added.
- `Add { get; } -> Levee.Web.PostTarget?`: Adds the login to the account signed in, a button alone.
- `Another { get; } -> Levee.Web.PostTarget?`: Under invite-only, a sign-in no invitation admitted, so no account was made (`ExternalLoginState.Error` says who it was): the same provider asked again to offer every account it holds, a button alone. Null otherwise.
- `Continue { get; } -> string?`: Where a person signed in goes on to once a login added isn't a way in yet; null otherwise.
- `Decline { get; } -> Levee.Web.PostTarget?`: Doesn't add it, a button alone.
- `Error { get; } -> string?`: Why the sign-in or the login didn't go through; null otherwise.
- `Link { get; } -> Levee.Web.PostTarget?`: Signs into the account the person has, to add the login to it there, a button alone.
- `New { get; } -> Levee.Web.PostTarget?`: A new account of the login's own, a button alone.
- `Provider { get; } -> string?`: The login's provider, while it waits; null otherwise.
- `SignIn { get; } -> string!`: Back to sign-in.

**`Levee.Identity.ExternalScheme`**: An OpenID Connect provider the app supplies as it runs (a tenant's, from its own table), as the Host makes it from what the app's read answered (`SignInMethods.ExternalLogins`): signed in with by the authorization code flow and PKCE, its logins kept under `ExternalScheme.Name`, its provider sending the browser back to `/signin-external/{Name}` under the Host's address, the redirect URI registered there.

- `Authority { get; init; } -> System.Uri!`: The provider's issuer, written exactly as its tokens name it (`iss`), trailing slash and all: its discovery document is at `.well-known/openid-configuration` under it, and a token naming any other issuer is refused. https. A name's logins are this issuer's for good.
- `ClientId { get; init; } -> string!`: The app's client id at the provider.
- `Confidential { get; init; } -> bool`: Whether the app is a confidential client there: its client secret, sealed on the provider's row (`LeveeSchemeSecrets.AddLeveeSchemeSecrets`), is sent with the code's redemption, and nowhere else. Its `ExternalScheme.Name` then carries that row's key: `SchemeName.Of`'s, the tenant's own row read in its partition; or the key alone, a `Guid` as `"D"` writes it, a row every scope shares. False, the default: a public client, PKCE alone.
- `DisplayName { get; init; } -> string!`: What the sign-in pages call it: "Acme's single sign-on".
- `ExternalScheme(string! Name, string! DisplayName, System.Uri! Authority, string! ClientId) -> void`
- `Name { get; init; } -> string!`: The scheme's name, one provider's for good: a login is found by it and the provider's subject, so a provider replaced, or one deleted and added again, takes a new name (the provider's own row id, never the tenant's alone). Lower-case letters, digits, `-` and `_`, starting with a letter or a digit, at most 64: it's a segment of its callback's path. A tenant's own provider is named `SchemeName.Of`, its tenant's partition and its row's id, and its reads are sent held to that partition.
- `ProvisionedIn(string! partition, bool newWithoutAsking = false) -> Levee.Identity.ExternalScheme!`: This scheme, its logins provisioned in `partition` (a tenant's, as its own operations are scoped): the app's write `SignInMethods.Provisions` names is sent there once for each account and login, at the first sign-in after Levee attaches it. With `newWithoutAsking`, a person whose login no account holds is never asked "new here, or add to an account?": their first sign-in makes a new account, or keeps the guest on that browser, as "new here" does. Adding the login to an account they have stays theirs to do from that account.

**`Levee.Identity.ExternalSignIn`**: The external login the provider's sign-in was proved by: its scheme, and the claims its handler made, each its type and value alone, issued by the scheme, as they were at that sign-in.

- `Claims { get; init; } -> System.Collections.Generic.IReadOnlyList<System.Security.Claims.Claim!>!`
- `ExternalSignIn(string! Provider, System.Collections.Generic.IReadOnlyList<System.Security.Claims.Claim!>! Claims) -> void`
- `Provider { get; init; } -> string!`

**`Levee.Identity.FirstPartyAttempt`**: A step to judge: the client asking, its `levee_attestation` (at the token endpoint, `levee_attestation_token`), the step, and `FirstPartyAttempt.Request`, the digest of this very request the evidence must sign, so evidence made for another step, input, challenge or provider is refused: base64url(SHA-256(UTF-8 of `levee-first-party/1\n{issuer}\n{step}\n{client_id}\n` followed by the step's inputs: `{login_hint}` to send; `{sha256(auth_session)}\n{code}` to verify; `{sha256(auth_session)}\n{sha256(verification)}\n{scope}` to sign in (`scope` as the request sends it, empty for none), each hash base64url)), the step lower-cased. Replaying evidence is the verifier's to refuse, on every replica (App Attest's counter, Play Integrity's nonce).

- `Address { get; } -> System.Net.IPAddress?`: The address the Host sees the request from.
- `ClientId { get; } -> string!`
- `Evidence { get; } -> string!`
- `FirstPartyAttempt(string! clientId, string! evidence, Levee.Identity.FirstPartyStep step, string! request, System.Net.IPAddress? address) -> void`
- `Request { get; } -> string!`
- `Step { get; } -> Levee.Identity.FirstPartyStep`

**`Levee.Identity.FirstPartyAttestation`**: What an attestation made of a step: refused, or attested by an instance of the app.

- `static Attested(string! instanceKey) -> Levee.Identity.FirstPartyAttestation!`: Attested by the app's instance `instanceKey` names, a key the app derives from the attestation that stays the same for that installation (App Attest's key id): a challenge sent for one instance is verified and redeemed only by it.
- `static Refused { get; } -> Levee.Identity.FirstPartyAttestation!`: Not the app, or not this request: the step answers `unauthorized_client`.

**`Levee.Identity.FirstPartyStep`**: Which step of a first-party sign-in an attestation is asked for.

- `Send = 0 -> Levee.Identity.FirstPartyStep`: A code asked for an address.
- `SignIn = 2 -> Levee.Identity.FirstPartyStep`: The verification redeemed for a sign-in.
- `Verify = 1 -> Levee.Identity.FirstPartyStep`: The code checked: the address proved.

**`Levee.Identity.FirstSignIn`**: A login's first sign-in, as the app's provisioning (`SignInMethods.Provisions`) is sent it: `FirstSignIn.Partition` the one its scheme is provisioned in, where the operation runs; `FirstSignIn.Subject` the account that holds the login; `FirstSignIn.ProviderKey` the provider's subject; and `FirstSignIn.Login` what the provider answered at the sign-in that attached it, its `Provider` the scheme's name. The same at every send for that account and login.

- `FirstSignIn(string! Partition, string! Subject, string! ProviderKey, Levee.Identity.ExternalSignIn! Login) -> void`
- `Login { get; init; } -> Levee.Identity.ExternalSignIn!`
- `Partition { get; init; } -> string!`
- `ProviderKey { get; init; } -> string!`
- `Subject { get; init; } -> string!`

**`Levee.Identity.GuestAttempt`**: A guest grant to judge: the client asking, the token request's `levee_attestation` as a native app sent it (null when it sent none, and always for a web's server, which checks its own evidence, a captcha, before it asks), and the address counted: the one the Host sees, or a web's visitor's, which the web names.

- `Address { get; init; } -> System.Net.IPAddress?`
- `ClientId { get; init; } -> string!`
- `Evidence { get; init; } -> string?`
- `GuestAttempt(string! ClientId, string? Evidence, System.Net.IPAddress? Address) -> void`

**`Levee.Identity.GuestAttestation`**: What an attestation made of a guest grant: refused (no guest), unattested (counted per client address, as a web's guest is), or attested by a device, counted per device instead.

- `static Attested(string! deviceKey) -> Levee.Identity.GuestAttestation!`: Attested by the device `deviceKey` names, a key the app derives from the attestation that stays the same for that device (App Attest's key id): counted against `SignInMethods.GuestsPerDevicePerHour`, kept only as a keyed hash.
- `static Refused { get; } -> Levee.Identity.GuestAttestation!`: No guest: the grant answers `invalid_grant`.
- `static Unattested { get; } -> Levee.Identity.GuestAttestation!`: Not attested, and allowed: counted against `SignInMethods.GuestsPerAddressPerHour`.

**`Levee.Identity.GuestPromotion`**: A guest becoming a member: `GuestPromotion.Partition` is the guest's own (its subject), where the operation runs; `GuestPromotion.Member` the subject who now keeps what it made: the account the sign-in proved, made by it or there before.

- `GuestPromotion(string! Partition, string! Member) -> void`
- `Member { get; init; } -> string!`
- `Partition { get; init; } -> string!`

**`Levee.Identity.IFirstPartyAttestation`**: An app's check that a public first-party client (a native app registered `firstParty: true`) is its own app on a real device (Apple's App Attest, Google's Play Integrity), asked at every step of a first-party sign-in: the send, the verification and the grant. A public client is refused every step while no attestation is registered (`services.AddScoped<IFirstPartyAttestation, ...>()`). A confidential web is never asked: its secret is its proof.

- `AttestAsync(Levee.Identity.FirstPartyAttempt! attempt, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Identity.FirstPartyAttestation!>!`

**`Levee.Identity.IGuestAttestation`**: An app's check that a native app's guest is started by its own app on a real device (Apple's App Attest, Google's Play Integrity), asked on every guest grant when one is registered (`services.AddScoped<IGuestAttestation, ...>()`), a web's server's too. Its vendor, its keys and any challenge the app hands out first are the app's; Levee counts what it answers.

- `AttestAsync(Levee.Identity.GuestAttempt! attempt, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Identity.GuestAttestation!>!`

**`Levee.Identity.IdentityEndpoints`**: The Host's sign-in endpoints: Identity's pages, and OpenIddict's authorization, token and end-session endpoints, each issuing Levee's claims (`LeveeClaims`) and nothing of the app's, so the generated mapping reads every token the same way.

- `static MapLeveeIdentity(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints) -> Microsoft.AspNetCore.Routing.IEndpointRouteBuilder!`: Maps Identity's pages and the token endpoints' handlers, after `app.UseAuthentication()` and `app.UseAuthorization()`, so Identity's own pages read their cookie before they're authorized. An app restyles a page by adding its own at the same path under `Areas/Identity/Pages`, as Identity documents.

**`Levee.Identity.LeveeIdentityOptions`**: What of sign-in is the app's to choose; the rest is composed the same way in every app (`builder.AddLeveeHost(host => host.Identity(o => ...))`).

- `AccessTokenLifetime { get; set; } -> System.TimeSpan`: How long an access token is honored: a web refreshes it before then with its refresh token.
- `Identity { get; set; } -> System.Action<Microsoft.AspNetCore.Identity.IdentityOptions!>?`: Identity's own options: password rules, lockout's thresholds, what an account must confirm before signing in.
- `Issuer { get; set; } -> System.Uri?`: The issuer tokens name, the provider's address under its mount (`https://example.com/auth/`). Left unset, it's the `Identity:Issuer` setting; with neither, the Host's own address, as each request reaches it.
- `LeveeIdentityOptions() -> void`
- `Pages { get; } -> Levee.Identity.LeveeIdentityPageComponents!`: The sign-in pages the app renders itself, each its own component (`o.Pages.Login<SignIn>()`); a page it doesn't name is Levee's plain one.
- `Paths { get; } -> Levee.Identity.LeveeIdentityPaths!`: Where each of the provider's endpoints and pages is.
- `RefreshTokenLifetime { get; set; } -> System.TimeSpan`: How long a refresh token lasts unused: how long a session outlives its last request.
- `SignIn { get; } -> Levee.Identity.SignInMethods!`: How people sign in: each method the app supports, declared; what isn't declared has no page and stores nothing.
- `ThirdPartyClients(System.Action<Levee.Identity.LeveeThirdPartyClients!>? configure = null, bool localhost = false) -> Levee.Identity.LeveeIdentityOptions!`: Takes third-party clients (an MCP connector) that a member consents to, for the resources the Host marks (`.LeveeResource(...)`): their consent page, their metadata routes, client metadata documents and, where `configure` allows it, dynamic registration. Needs `LeveeIdentityOptions.Issuer`: every URL a client is told is the issuer's, never a request's own host. With `localhost`, a client's metadata document is fetched from this machine too (a connector developed beside the Host): Development's alone, with an issuer on loopback, refused at start anywhere else.

**`Levee.Identity.LeveeIdentityPageComponents`**: The sign-in pages the app renders itself, each its own component in its own layout: Levee gives it what to say (`LeveePage.State`) and each form's action, its antiforgery token and the fields its handler reads back (`<PostForm To="@State.Password">`), and keeps every handler. Each is named where the Host composes sign-in (`builder.AddLeveeHost(host => host.Identity(o => o.Pages.Login<SignIn>()))`); a page not named is Levee's plain one, restyled by the area's layout.

- `AccessDenied<TPage>() -> void`
- `Approvals<TPage>() -> void`
- `Code<TPage>() -> void`
- `Consent<TPage>() -> void`
- `Consents<TPage>() -> void`
- `Credentials<TPage>() -> void`
- `Device<TPage>() -> void`
- `ExternalLogin<TPage>() -> void`
- `Lockout<TPage>() -> void`
- `Login<TPage>() -> void`
- `Logins<TPage>() -> void`
- `Logout<TPage>() -> void`
- `Passkeys<TPage>() -> void`
- `Password<TPage>() -> void`
- `ProviderError<TPage>() -> void`
- `Register<TPage>() -> void`
- `SignedOut<TPage>() -> void`

**`Levee.Identity.LeveeIdentityPages`**: Where a sign-in page is, when it isn't `{Account}/{name}`: `o.Paths.Pages.Login = "/sign-in"`. An app's own restyled page (`Areas/Identity/Pages/Account/Login.cshtml`) is moved with it.

- `AccessDenied { get; set; } -> string?`
- `Approvals { get; set; } -> string?`: Where staff approve a destructive call their caller asked for.
- `Code { get; set; } -> string?`
- `Consent { get; set; } -> string?`
- `Consents { get; set; } -> string?`
- `Credentials { get; set; } -> string?`: Where staff take a credential a client of theirs asked for.
- `Device { get; set; } -> string?`: A device's approval, OpenIddict's end-user verification endpoint.
- `ExternalLogin { get; set; } -> string?`
- `Lockout { get; set; } -> string?`
- `Login { get; set; } -> string?`
- `Logins { get; set; } -> string?`
- `Logout { get; set; } -> string?`
- `Passkeys { get; set; } -> string?`
- `Password { get; set; } -> string?`
- `Register { get; set; } -> string?`
- `SignedOut { get; set; } -> string?`

**`Levee.Identity.LeveeIdentityPaths`**: Where the provider's endpoints and pages are, each a path of the Host's own under its mount (its request's path base, a proxy's `X-Forwarded-Prefix`). The defaults are OpenIddict's and ASP.NET Core Identity's. The discovery documents (`/.well-known/openid-configuration`, `/.well-known/oauth-authorization-server`) and the protected resources' metadata (`/.well-known/oauth-protected-resource`) are where their specifications put them, under the mount.

- `Account { get; set; } -> string!`: Where the sign-in pages are (`{Account}/Login`, `{Account}/Code`, a device's approval at `{Account}/Device`): every page of the Identity area, an app's own restyled page among them.
- `Authorize { get; set; } -> string!`: The authorization endpoint, where a browser is sent to sign in.
- `Challenge { get; set; } -> string!`: Where a first-party client's server sends a code to an address and checks it, for a verification of the address it redeems for a sign-in at the token endpoint: no browser at the provider.
- `DevSignIn { get; set; } -> string!`: Where Levee's dev provider asks who signs in (`{DevSignIn}/{handle}`), standing in for an external scheme's provider under `dotnet levee dev` in Development alone: a Host deployed as it always is maps nothing here.
- `Device { get; set; } -> string!`: The device authorization endpoint.
- `EndSession { get; set; } -> string!`: The end-session endpoint, where a web sends a browser to sign out.
- `External { get; set; } -> string!`: Where a tenant's own provider answers (`{External}/{scheme}`), each supplied scheme's callback.
- `GuestEnd { get; set; } -> string!`: Where a web ends a session it holds with no browser at the provider (its guest's, or its first-party sign-in's), server to server.
- `GuestMerge { get; set; } -> string!`: Where a web merges the guest it holds into whoever signed in on its session, server to server.
- `Introspect { get; set; } -> string!`: The introspection endpoint, where a resource server checks a token.
- `Keys { get; set; } -> string!`: The signing keys a token is checked with, named in discovery as its `jwks_uri`.
- `Pages { get; } -> Levee.Identity.LeveeIdentityPages!`: A page moved out from under `LeveeIdentityPaths.Account`, each by its name: unset, it's `{Account}/{name}`.
- `Register { get; set; } -> string!`: Dynamic client registration (RFC 7591), mapped only where third-party clients may register.
- `Revoke { get; set; } -> string!`: The revocation endpoint.
- `Token { get; set; } -> string!`: The token endpoint.
- `WebSession { get; set; } -> string!`: Where a web reads the session it keeps here.
- `WebSessionWrite { get; set; } -> string!`: Where a web writes the session it keeps here.

**`Levee.Identity.LeveeIdentityServiceCollectionExtensions`**: Sign-in, composed into the Host the same way in every app: ASP.NET Core Identity keeps the users (hashing and its rehash, lockout, two-factor, passkeys, external logins), OpenIddict issues and validates the tokens (authorization code with PKCE, refresh, client credentials), and their tables are a context of each library's own on the identity role, so no connection of the app's reads a password's hash. An operation sees only the principal made from the token's claims.

- `static AddLeveeIdentity(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Microsoft.Extensions.Configuration.IConfiguration! configuration, Microsoft.Extensions.Hosting.IHostEnvironment! environment, System.Action<Levee.Identity.LeveeIdentityOptions!>? configure = null) -> Microsoft.AspNetCore.Authentication.AuthenticationBuilder!`: Registers Identity's users and OpenIddict's server and validation over Levee's own stores, on the identity role (`Postgres:Logins:identity`). Answers the authentication builder, for an external login (`.AddGoogle()`).
- `const Scheme = "Levee.Identity" -> string!`: The scheme every request authenticates with by default: Identity's own pages by its cookie, everything else (an operation's caller) by the bearer token OpenIddict validates, so no operation is ever authenticated by a cookie.

**`Levee.Identity.LeveeIdentitySession`**: A browser signed in on the provider's pages, as a route of the Host's own acts for it: what a consent in a Host names (`MapLeveeConsent<TPage>(..., LeveeIdentitySession.Scheme, LeveeSignIn.Principal)`), its form's page, begin and callback each the session's, so the antiforgery token the page renders is the one the begin checks.

- `const Scheme = "Levee.Identity.Session" -> string!`: The scheme: Identity's cookie, held as a person's sign-in is held (its stamp as it is now, not locked out, not a guest's account), in a person's token's claims (`sub`, `levee_caller`, the sign-in's `sid`), so the app's generated `LeveeSignIn.Principal` makes its person from it. No one where none is; its challenge is the sign-in page. No route authenticates by it but one that names it.

**`Levee.Identity.LeveeIdentitySetup`**: Sign-in's owner work, run by a Tool every deploy: the libraries' tables, migrated as Levee ships them, the identity role's grants, and the clients the provider issues tokens to. Each is safe to run again. A Tool's alone (LEVEE018).

- `static CheckUpgradeAsync(Npgsql.NpgsqlDataSource! owner, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Refuses, before anything is migrated, an upgrade this release can't finish: run first in the Tool, ahead of the app's own migrations, so a refusal leaves every schema as the running release has it. A fresh install passes. Throws `InvalidOperationException`, its message the fix.
- `static DeviceClientAsync(Npgsql.NpgsqlDataSource! owner, string! clientId, string! displayName, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: A device that signs a person in by the device authorization grant (a CLI, a TV): a public client, no secret, whose user approves it at `/Identity/Account/Device`, signed in as the app signs people in. Its token is the person's, kept going by refresh tokens, each revocable. `displayName` is what the approval page names it. Made, or brought to these values.
- `static Grants(string! role, string! schema = "public") -> string!`: What the identity role may reach: the stores' tables and nothing else, never their migrations' history; reset to that list, so it's run every deploy, after `LeveeSchema.Roles` and the migrations. Refuses the app's role and the jobs role.
- `static MigrateAsync(Npgsql.NpgsqlDataSource! owner, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: The tables Identity and OpenIddict keep, made or brought up to this release's, in the `identity` schema.
- `static NativeClientAsync(Npgsql.NpgsqlDataSource! owner, string! clientId, string! displayName, System.Uri! redirect, bool guests, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: A native app (a phone's, a desktop's) that signs a person in through the system browser: a public client, no secret, the authorization code flow with PKCE and refresh tokens, sent back to `redirect`, which the app owns: a claimed `https` link, or a private-use scheme named for a domain it holds (`com.example.app:/signed-in`, RFC 8252). With `guests`, it may start a guest at the token endpoint with no browser, and carry that guest into its sign-in. `displayName` is what the provider's pages name it. Made, or brought to these values.
- `static NativeClientAsync(Npgsql.NpgsqlDataSource! owner, string! clientId, string! displayName, System.Uri! redirect, bool guests, bool firstParty, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: A native app, as the overload without `firstParty` registers one; with `firstParty`, the app's own, which may also sign a person in from its own screens with no browser: a code sent, checked and redeemed at the challenge and token endpoints, each step attested by the Host's `IFirstPartyAttestation`, which a public client can't go without. Made, or brought to these values.
- `static PersonAsync(Npgsql.NpgsqlDataSource! owner, string! address, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<string!>!`: The subject of the person holding `address` confirmed, made with nothing but it where no one does: a seed's persona, who then signs in as any person does, by a code to that address, so long as the Host declares that code method (`EmailCodes` for an email, `SmsCodes` for a phone number). The address's form is its method: an `@` makes it an email, otherwise it's a phone number of `+`, digits and the punctuation people write one with. Kept as sign-in keeps it, so the same person answers however it's written, and safe to run again, beside live sign-in and other Tools: it's claimed as sign-in claims an address.
- `static PlatformClientAsync(Npgsql.NpgsqlDataSource! owner, string! clientId, string! secret, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: The platform's own server's client (a back-office service), limited to `access`: its token's caller is the app's `[SignedIn(Caller.Platform)]` principal, granted what the access policy grants it among those words. Made, or brought to these values.
- `static ResourceServerAsync(Npgsql.NpgsqlDataSource! owner, string! clientId, string! secret, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: A resource server that checks the tokens presented to it at the introspection endpoint (`connect/introspect`), any access token this Host issued; it gets no token of its own. Made, or brought to these values.
- `static ScopedClientAsync(Npgsql.NpgsqlDataSource! owner, string! clientId, string! secret, string! scopeKey, System.Collections.Generic.IReadOnlyCollection<string!>! access, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: A server's client bound to `scopeKey` (a tenant's integration, one mode of it) and limited to `access` (operations' access words): its token's caller is the app's `[SignedIn(Caller.Client)]` principal in that scope alone, refused every operation whose access it wasn't given. Made, or brought to these values.
- `static WebClientAsync(Npgsql.NpgsqlDataSource! owner, string! clientId, string! secret, System.Uri! redirect, System.Uri! signedOut, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: A web that signs people in through the provider: the authorization code flow with PKCE, refresh tokens, and signing out, redirected to `redirect` (its `/signin-oidc`) and `signedOut` (its `/signout-callback-oidc`), the paths `AddLeveeSignIn` answers at. Made, or brought to these values.
- `static WebClientAsync(Npgsql.NpgsqlDataSource! owner, string! clientId, string! secret, System.Uri! redirect, System.Uri! signedOut, bool guests, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: A web that signs people in through the provider, as the overload without `guests` registers one; with `guests`, it may also start a visitor's guest server-to-server (`SignInAsGuestAsync`), counted by the visitor's address it asserts, and merge that guest into whoever signs in on its session. Made, or brought to these values.
- `static WebClientAsync(Npgsql.NpgsqlDataSource! owner, string! clientId, string! secret, System.Uri! redirect, System.Uri! signedOut, bool guests, bool firstParty, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: A web, as the overload without `firstParty` registers one; with `firstParty`, the app's own web, which may also sign people in from its own pages, server to server (`SendSignInCodeAsync`, `VerifySignInCodeAsync`, `SignInWithProofAsync`): it sends a code to an address its visitor typed, checks the code they typed back, and redeems that verification for their sign-in, never through the provider's pages. Only a client registered so reaches those endpoints; a third party's never is. Made, or brought to these values.

**`Levee.Identity.LeveeResourceExtensions`**: A resource a third-party client a member consents to may be issued a token for (an MCP server), marked where it's mapped: its metadata (RFC 9728) is served, a request without a credential it takes is answered 401 with where that metadata is, and a token issued for it is taken there and nowhere else.

- `static LeveeResource<TBuilder>(this TBuilder builder, string! name, params string![]! access) -> TBuilder`

**`Levee.Identity.LeveeStaffAccessExtensions`**: The access words the platform's staff may consent a client to, on a resource the Host marks.

- `static LeveeStaffAccess<TBuilder>(this TBuilder builder, params string![]! access) -> TBuilder`

**`Levee.Identity.LeveeStaffConnections`**: How long a connection the platform's staff make lasts, and whether it refreshes. A connection begins with a fresh sign-in and ends at a deadline counted from it, whatever refreshes it: with no refresh, `LeveeStaffConnections.Duration` from the sign-in; refreshing, `LeveeStaffConnections.Refreshes`' lasting. Each access token lasts `LeveeStaffConnections.Duration` at most, and never past it.

- `Duration { get; set; } -> System.TimeSpan`: How long a connection's access token lasts, and with no refresh the connection itself, from its fresh sign-in: an hour by default.
- `LeveeStaffConnections() -> void`
- `Refreshes(System.TimeSpan lasting) -> Levee.Identity.LeveeStaffConnections!`: Issues the connection refresh tokens, keeping it going for `lasting` from its fresh sign-in (a deadline no refresh moves), then the staff sign in afresh. At least `LeveeStaffConnections.Duration`, at most `LeveeStaffConnections.LongestLasting`.

**`Levee.Identity.LeveeThirdPartyClients`**: What of third-party clients is the app's to choose. A client is known by its metadata document (an `https` client id the provider fetches) or, where the app allows it, by registering itself; either is a public client, a member's consent away from acting for them.

- `DynamicRegistration() -> Levee.Identity.LeveeThirdPartyClients!`: Lets any client register itself at `connect/register` (RFC 7591): off by default, since anyone may then make a client that names itself whatever it likes; the MCP authorization specification keeps it for clients that have no metadata document.
- `LeveeThirdPartyClients() -> void`
- `MetadataClientsPerHour { get; set; } -> int`: How many clients the provider learns of by their metadata documents in an hour, across the Host.
- `MetadataDocuments { get; set; } -> bool`: Whether a client id that's an `https` URL is fetched as the client's metadata document. On by default.
- `ParentConnections() -> Levee.Identity.LeveeThirdPartyClients!`: Lets a member connect a client once to a whole parent they're a member of (an organization): the consent page offers each such parent beside their partitions, nothing chosen for them but the client's earlier connection, and the client then acts in every partition under it, those made later included, and at its own level (inviting, changing roles), as the app's `[SignedIn(Caller.ParentDelegate)]` record. Every call is held, in its own unit of work, to the member's membership of that parent then, the partition's parent then, their roles there and the words they consented to. Every Host that validates, redeems or revokes tokens, and every queue worker, runs this release before it's turned on.
- `ParentNames<TOperation>(System.Func<string!, TOperation>! name) -> Levee.Identity.LeveeThirdPartyClients!`
- `PartitionNames<TOperation>(System.Func<string!, TOperation>! name) -> Levee.Identity.LeveeThirdPartyClients!`
- `RegistrationsPerAddressPerHour { get; set; } -> int`: How many clients a client address registers in an hour, where `LeveeThirdPartyClients.DynamicRegistration` allows it.
- `Staff(System.Action<Levee.Identity.LeveeStaffConnections!>? configure = null) -> Levee.Identity.LeveeThirdPartyClients!`: Lets the platform's staff connect a client too (any client a member could), for the access words a resource offers staff (`.LeveeStaffAccess(...)`): each connection begun by a fresh sign-in, under a platform staff grant (`o.Staff()`), held to the words the staff selected, to that grant and to the connection as each token is used. Its lifetime and whether it refreshes are `configure`'s: an hour, with no refresh, by default.
- `Subscopes(params string![]! names) -> Levee.Identity.LeveeThirdPartyClients!`: The sub-scopes of each partition a consent offers beside the partition itself (`live`, `test`): the member chooses one key, `acme` or `acme:live`, and the delegate acts at that key alone, compared exactly; a consent in `acme` reaches none of its sub-scopes. Each consent's offer is kept as it's asked.
- `SubscopesOnly(params string![]! names) -> Levee.Identity.LeveeThirdPartyClients!`: As `LeveeThirdPartyClients.Subscopes`, the partition itself never offered: for an app that runs no work at `acme`, only at `acme:live` and `acme:test`. A client already connected at the partition keeps that connection until it's revoked. Of the two, the last called decides. Every Host serving sign-in runs this release before it's turned on: an earlier one still offers the partition.
- `UnusedClientLifetime { get; set; } -> System.TimeSpan`: How long a client no one uses is kept, its consents and tokens with it.

**`Levee.Identity.LockoutState`**: An account locked for a while after too many tries.

**`Levee.Identity.LoginForm`**: One of the account's external logins.

- `Admitted { get; } -> bool`: False while it waits to be admitted here: it doesn't sign the person in yet.
- `DisplayName { get; } -> string!`: Its provider's name.
- `Offered { get; } -> bool`: False where its provider isn't offered here now: it doesn't sign the person in.
- `Remove { get; } -> Levee.Web.PostTarget!`: Removes it, a button alone.

**`Levee.Identity.LoginState`**: Sign-in, offering the declared methods; a form is null where its method isn't declared.

- `Email { get; } -> Levee.Web.PostTarget?`: A code by email: an input named `Address`.
- `EmailHint { get; } -> string?`: The address the client hinted (`login_hint`), for `LoginState.Email`'s field alone: a prefill, nothing else.
- `Error { get; } -> string?`: Why the last try didn't sign in; null otherwise.
- `External { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Identity.ProviderForm!>!`: Each external provider offered, a button each.
- `Linking { get; } -> string?`: The provider of a login this browser chose to add to the account it signs into, while one waits; null otherwise.
- `Passkey { get; } -> Levee.Web.PostTarget?`: Sign-in with a passkey: its button alone, with `PasskeyScript` on the page, which runs the browser's ceremony and posts the form with what it proved. Null where passkeys aren't declared.
- `Password { get; } -> Levee.Web.PostTarget?`: A password: inputs named `Name` (an email or a phone number where `LoginState.Email` or `LoginState.Phone` is offered, else a username, either way a username too) and `Password`.
- `Phone { get; } -> Levee.Web.PostTarget?`: A code by text message: an input named `Address`, the number with its country code.
- `PhoneHint { get; } -> string?`
- `Register { get; } -> string?`: Where an account is made, where passwords or passkeys are declared; null otherwise.

**`Levee.Identity.LoginsState`**: The signed-in person's external logins: one added only just after a sign-in, one removed only while another way in works.

- `Add { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Identity.ProviderForm!>!`: A provider whose login the account hasn't, each a button that adds one.
- `Error { get; } -> string?`: Why the last change didn't happen, or what a login added doesn't do yet; null otherwise.
- `Logins { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Identity.LoginForm!>!`: The account's logins.

**`Levee.Identity.LogoutState`**: Signing out, asked first: a link another site sends signs no one out.

- `SignOut { get; } -> Levee.Web.PostTarget!`: Signs out, a button alone.

**`Levee.Identity.ParentClientAttempt`**: A parent's client asking for a token, as the app's admission (`SignInMethods.AdmitsParentClients`) is asked it: its `client_id`, the parent it's bound to (an organization's id), and the access words its token would carry.

- `Access { get; init; } -> System.Collections.Generic.IReadOnlySet<string!>!`
- `Client { get; init; } -> string!`
- `Parent { get; init; } -> string!`
- `ParentClientAttempt(string! Client, string! Parent, System.Collections.Generic.IReadOnlySet<string!>! Access) -> void`

**`Levee.Identity.PasskeyForm`**: One of the account's passkeys.

- `CreatedAt { get; } -> System.DateTimeOffset`: When it was made.
- `Name { get; } -> string?`: Its name, where it has one.
- `Remove { get; } -> Levee.Web.PostTarget!`: Removes it, a button alone.

**`Levee.Identity.PasskeyScript`**: The browser's side of a passkey: on a page with a passkey's form (`LoginState.Passkey`, `RegisterState.Passkey`, `PasskeysState.Add`), anywhere on it. Its submit asks the form's options, runs the browser's ceremony and posts the form with the credential; a cancellation or a failure is written into the form's `[role="alert"]` element, where it has one.

- `PasskeyScript() -> void`

**`Levee.Identity.PasskeysState`**: The signed-in person's passkeys: added, listed, removed, never the last way they have to sign in.

- `Add { get; } -> Levee.Web.PostTarget?`: A new passkey, a button alone, with `PasskeyScript` on the page. Null where `PasskeysState.SignInAgain`.
- `Adding { get; } -> bool`: Sent here to make one just after the account was made.
- `Error { get; } -> string?`: Why the last change didn't happen; null otherwise.
- `NotNow { get; } -> string?`: Where the person goes on to without one, while `PasskeysState.Adding`; null otherwise.
- `Passkeys { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Identity.PasskeyForm!>!`: The account's passkeys; none where `PasskeysState.SignInAgain`.
- `SignInAgain { get; } -> string?`: A registration's offer, opened after another account signed in on this browser: where the person signs in again to go on, the page's one way on, `PasskeysState.Error` saying so, and nothing of the account signed in offered; null otherwise.

**`Levee.Identity.PasswordState`**: The signed-in account's password, set or changed.

- `AsksCurrent { get; } -> bool`: `PasswordState.Save` asks the current password too, an input named `Current`.
- `ByCode { get; } -> bool`: A forgotten one is set again here within ten minutes of signing in with a code.
- `Error { get; } -> string?`: Why it wasn't saved; null otherwise.
- `Has { get; } -> bool`: The account has a password: it's changed here, else set.
- `Save { get; } -> Levee.Web.PostTarget!`: The new password: an input named `Password`, and `Current` where `PasswordState.AsksCurrent`.
- `Saved { get; } -> bool`: Just saved.

**`Levee.Identity.ProviderErrorState`**: An error at the authorization or end-session endpoint that can't go back to its client, so there's nowhere to send the person.

- `Description { get; } -> string?`: What it says of it, where it says anything.
- `Error { get; } -> string!`: OpenIddict's error code.
- `TraceId { get; } -> string!`: The request's trace id, as the log has it.

**`Levee.Identity.ProviderForm`**: An external provider offered, and the form that goes to it.

- `DisplayName { get; } -> string!`: The provider's name as the app gave it.
- `Form { get; } -> Levee.Web.PostTarget!`: The form, a button alone.

**`Levee.Identity.RegisterState`**: A new account, by the declared methods; a form is null where its method isn't declared.

- `Error { get; } -> string?`: Why the account wasn't made; null otherwise.
- `Name { get; } -> Levee.Identity.AccountName`: What `RegisterState.Password`'s `Name` is.
- `Passkey { get; } -> Levee.Web.PostTarget?`: A passkey's account where no code is declared: an input named `Name` (its username), with `PasskeyScript` on the page.
- `PasskeyByEmail { get; } -> Levee.Web.PostTarget?`: A passkey's account, its email confirmed by a code first, the passkey made once it's signed in: an input named `Address`. Null unless passkeys and email codes are declared.
- `PasskeyByPhone { get; } -> Levee.Web.PostTarget?`: As `RegisterState.PasskeyByEmail`, its phone number (with its country code) confirmed by a text message's code.
- `Password { get; } -> Levee.Web.PostTarget?`: A password's account: inputs named `Name` (what `RegisterState.Name` says it is) and `Password`.
- `SignIn { get; } -> string!`: Sign-in, for someone who has an account.

**`Levee.Identity.SessionEnded`**: A provider sign-in a person ended by signing out: whose, and the session (`sid`) every token of it carried.

- `Session { get; init; } -> string!`
- `SessionEnded(string! Subject, string! Session) -> void`
- `Subject { get; init; } -> string!`

**`Levee.Identity.SignInAttempt`**: A person or a guest signing into one of the app's clients, as the app's decision (`SignInMethods.Decides`) is asked it: the account, the client (a web's or a device's client id), and how the provider's sign-in was proved, as of that sign-in: `pwd`, `pwd+otp`, `otp`, `passkey`, `external`, `guest`, or empty for a session issued before Levee kept it. Their memberships and invitations are read as they are now, each time it's asked.

- `Client { get; init; } -> string!`
- `FirstParty { get; init; } -> bool`: Signed in by the first-party client's own server with an address it verified (`SignInWithProofAsync`), not on the provider's pages: asked so at that sign-in and at every refresh of its session.
- `Guest { get; } -> bool`: A guest's attempt, admitted only as `SignInAs.Guest`.
- `Invitations { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.PendingInvitation!>!`: The invitations pending to the person's verified addresses, partitions' and parents', as `IInvitations.MineAsync` answers them: one before any membership is how an app admitting only members lets an invitee in to accept it.
- `Login { get; init; } -> Levee.Identity.ExternalSignIn?`
- `Memberships { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Membership!>!`: The person's partitions and parents, each with their roles, as `IMemberships.MineAsync` answers them; a guest's are empty, held to its own partition.
- `Method { get; init; } -> string!`
- `Session { get; init; } -> string?`: The provider's sign-in the tokens it issues carry as `sid`; null for a third-party client's, whose delegate's tokens carry none.
- `SignInAttempt(string! Subject, string! Client, string! Method, Levee.Identity.ExternalSignIn? Login) -> void`
- `Staff { get; init; } -> bool`: Whether the platform's grant (`IStaff`, declared `o.Staff()`) holds the person: matched now by a verified address or its domain, or before. Admitted as `SignInAs.Staff`, their session is held to that grant, ended from the next call once it's revoked.
- `Subject { get; init; } -> string!`
- `ThirdParty { get; init; } -> bool`: A member consenting to a third-party client (an MCP connector), whose token acts for them as a delegate: admitted only as `SignInAs.Person`, since a delegate holds no more than its member's memberships.

**`Levee.Identity.SignInCode`**: A code to send: to whom (an email or a phone number, as given), the code, and when it stops being honored.

- `Address { get; init; } -> string!`
- `Code { get; init; } -> string!`
- `Expires { get; init; } -> System.DateTimeOffset`
- `SignInCode(string! Address, string! Code, System.DateTimeOffset Expires) -> void`

**`Levee.Identity.SignInCodeAsk`**: A code for the app's vendor to make and send: to whom (an email or a phone number, as sign-in keeps it), and when Levee stops honoring it, whatever the vendor's own time. `SignInCodeAsk.Id` names this send alone, so it's the send's idempotency key.

- `Address { get; init; } -> string!`
- `Expires { get; init; } -> System.DateTimeOffset`
- `Id { get; init; } -> System.Guid`
- `SignInCodeAsk(System.Guid Id, string! Address, System.DateTimeOffset Expires) -> void`

**`Levee.Identity.SignInCodeTry`**: A code a person typed, for the app's vendor to judge: sent to `SignInCodeTry.Address` under the vendor's `SignInCodeTry.Reference`, which is what's asked about, never the address alone: a vendor may hold another code for it. `SignInCodeTry.Id` names this try alone. `SignInCodeTry.Code` is as typed, its ends trimmed.

- `Address { get; init; } -> string!`
- `Code { get; init; } -> string!`
- `Id { get; init; } -> System.Guid`
- `Reference { get; init; } -> string!`
- `SignInCodeTry(System.Guid Id, string! Address, string! Reference, string! Code) -> void`

**`Levee.Identity.SignInMethods`**: How the app's people sign in, each method declared, none assumed: Levee composes only what's declared (its pages, its token providers, what it writes), so a method left out has no page, no endpoint and nothing stored. An app that declares no password stores no password's hash.

- `AdmitsClients<TOperation>(System.Func<Levee.Identity.ClientAttempt!, TOperation>! admit) -> Levee.Identity.SignInMethods!`
- `AdmitsParentClients<TOperation>(System.Func<Levee.Identity.ParentClientAttempt!, TOperation>! admit) -> Levee.Identity.SignInMethods!`
- `CodesPerAddressPerHour { get; set; } -> int`: How many codes one address (an email, a phone) is sent in an hour; past it, the page answers the same and sends none.
- `CodesPerClientPerHour { get; set; } -> int`: How many codes one client address may ask for in an hour, whatever addresses it names.
- `Decides<TOperation>(System.Func<Levee.Identity.SignInAttempt!, TOperation>! decide) -> Levee.Identity.SignInMethods!`
- `EmailCodes<TOperation>(System.Func<Levee.Identity.SignInCode!, TOperation>! send) -> Levee.Identity.SignInMethods!`
- `EmailCodes<TSend, TCheck>(System.Func<Levee.Identity.SignInCodeAsk!, TSend>! send, System.Func<Levee.Identity.SignInCodeTry!, TCheck>! check) -> Levee.Identity.SignInMethods!`
- `EmailVouchedBy(string! scheme, System.Func<System.Security.Claims.ClaimsPrincipal!, string?>! email) -> Levee.Identity.SignInMethods!`: Trusts the external login `scheme` to vouch for an email (`IVerifiedAddresses`) that an invitation and the platform's staff grants match (an address's grant, or its domain's), and nothing else: the address never finds, signs into or links an account, since only a code confirms one. `email` reads the provider's last answer for a login (its claims, as its handler made them) and answers the address it vouches for, or null; it's asked each time the addresses are read, so trust withdrawn or narrowed holds at once, and what the provider says is learned at each sign-in with the login.
- `EmailVouchedBy<TOperation>(System.Func<string!, System.Security.Claims.ClaimsPrincipal!, string?>! email, System.Func<string!, string!, TOperation>! trusts) -> Levee.Identity.SignInMethods!`
- `ExternalLogins() -> Levee.Identity.SignInMethods!`: The external logins, each scheme added on sign-in's authentication (`host.Identity(o => o.SignIn.ExternalLogins(), auth => auth.AddGoogle())`), each offered on the sign-in page.
- `ExternalLogins<TScheme, TAnswer, TListed>(System.Func<string!, TScheme>! scheme, System.Func<TAnswer!, Levee.Identity.ExternalScheme!>! answer, System.Func<TListed>! listed) -> Levee.Identity.SignInMethods!`
- `ExternalLogins<TScheme, TAnswer>(System.Func<string!, TScheme>! scheme, System.Func<TAnswer!, Levee.Identity.ExternalScheme!>! answer) -> Levee.Identity.SignInMethods!`
- `GuestLifetime { get; set; } -> System.TimeSpan`: How long a guest lasts unused: its refresh token's lifetime, after which the guest and its tokens are removed. What it made is the app's to keep or sweep.
- `Guests<TOperation>(System.Func<Levee.Identity.GuestPromotion!, TOperation>! promote) -> Levee.Identity.SignInMethods!`
- `GuestsPerAddressPerHour { get; set; } -> int`: How many guests one client address may start in an hour: for a web's server, the visitor's address it names.
- `GuestsPerDevicePerHour { get; set; } -> int`: How many guests one device a native app's attestation vouched for may start in an hour (`IGuestAttestation`), counted in place of its client address, which a carrier shares among many phones.
- `InviteOnly() -> Levee.Identity.SignInMethods!`: No account is made but for an invitation: a first sign-in makes one only for the address it just proved (a code's, or the email an external login's provider vouches for, `SignInMethods.EmailVouchedBy`) where a pending invitation names it, a partition's or a parent's, or, where the app declares staff, a live staff grant would match it as they sign in. Anyone else is told so, and nothing is made: the app's own pages read `sign_in.uninvited`. An account that exists signs in as it does, and the Tool's `LeveeIdentitySetup.PersonAsync` makes a person whatever this says. A login of a scheme the app supplies makes an account only where it's provisioned in its tenant's partition (`ExternalScheme.ProvisionedIn`), which is that tenant's admission. Refused at start beside guests, or a way to register with no address to prove.
- `NewWithoutAsking(string! scheme) -> Levee.Identity.SignInMethods!`: A login of the external login `scheme`, added at start, that no account holds makes a new account of its own at its first sign-in, as "I'm new here" does, never asking "new here, or add to an account?". Adding it to an account the person has stays theirs to do, from that account's Logins page; a person with an account by another way in who signs in with it first gets a second account instead, so it's for an app where that's no risk (one that signs in by that scheme alone). A scheme the app supplies says so itself (`ExternalScheme.ProvisionedIn`).
- `Passkeys() -> Levee.Identity.SignInMethods!`: Passkeys (WebAuthn): registered on the Register and Passkeys pages, offered first on the sign-in page.
- `Passwords(bool secondFactor = false) -> Levee.Identity.SignInMethods!`: Passwords, hashed by Identity and every wrong one counted towards lockout. With `secondFactor`, a correct password is followed by a code the app's declared code method sends, or the account's token provider makes (`SignInMethods.SecondFactorBy`), so a password is never the only factor. A forgotten password is a code's sign-in and a new password set: there's no reset link.
- `Provisions<TOperation>(System.Func<Levee.Identity.FirstSignIn!, TOperation>! provision) -> Levee.Identity.SignInMethods!`
- `ReachesLocalhost(bool localhost) -> Levee.Identity.SignInMethods!`: Whether a supplied provider whose authority is on this machine is reached (a provider run beside the app as it's developed), at that authority alone: `ReachesLocalhost(builder.Environment.IsDevelopment())`, refused at start anywhere but Development.
- `RoutesAddresses<TRoute>(System.Func<string!, TRoute>! route) -> Levee.Identity.SignInMethods!`
- `SecondFactorBy(string! tokenProvider) -> Levee.Identity.SignInMethods!`: A password's second factor (`SignInMethods.Passwords` with `secondFactor: true`) is the code `tokenProvider` makes, for an account that has enrolled it: Identity's own authenticator app (`TokenOptions.DefaultAuthenticatorProvider`, which Levee registers), or the app's own `IUserTwoFactorTokenProvider<IdentityUser>` mapped under that name on `o.Identity`'s `Tokens.ProviderMap`. An account that has enrolled it is asked for it after the password, and only for it; one that hasn't is sent the declared code, and with none declared its password doesn't sign it in. Enrolling (the shared key, its QR code, recovery) is the app's own page in the Host.
- `SignsOut<TOperation>(System.Func<Levee.Identity.SessionEnded!, TOperation>! signedOut) -> Levee.Identity.SignInMethods!`
- `SmsCodes<TOperation>(System.Func<Levee.Identity.SignInCode!, TOperation>! send) -> Levee.Identity.SignInMethods!`
- `SmsCodes<TSend, TCheck>(System.Func<Levee.Identity.SignInCodeAsk!, TSend>! send, System.Func<Levee.Identity.SignInCodeTry!, TCheck>! check) -> Levee.Identity.SignInMethods!`

**`Levee.Identity.SignedOutState`**: Where a sign-out that named nowhere to return lands: the person is signed out, and may close the page.

## Levee.Inbound.Host

**`Levee.AspNetCore.LeveeWebhookEndpointRouteBuilderExtensions`**

- `static MapLeveeWebhook<TSource>(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, string! pattern) -> Microsoft.AspNetCore.Builder.IEndpointConventionBuilder!`
- `static MapLeveeWebhook<TSource>(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, string! pattern, string! root) -> Microsoft.AspNetCore.Builder.IEndpointConventionBuilder!`

## Levee.Admin.Contracts

**`Levee.Admin.AdminAuditPage`**

- `AdminAuditPage(System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminAuditRecord!>! Records, string? Next) -> void`
- `Next { get; init; } -> string?`
- `Records { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminAuditRecord!>!`

**`Levee.Admin.AdminAuditRecord`**: One write as the audit keeps it: who, what, how it came in, and the names of the events it tracked.

- `AdminAuditRecord(System.Guid Id, System.DateTimeOffset At, string? Scope, string? Parent, string? Holder, string! Subject, string? SubjectKind, string! Operation, string? Entry, string? Client, string? CredentialKind, string? TraceId, string? AppVersion, System.Collections.Generic.IReadOnlyList<string!>! Events) -> void`
- `AppVersion { get; init; } -> string?`
- `At { get; init; } -> System.DateTimeOffset`
- `Client { get; init; } -> string?`
- `CredentialKind { get; init; } -> string?`
- `Entry { get; init; } -> string?`
- `Events { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `Holder { get; init; } -> string?`
- `Id { get; init; } -> System.Guid`
- `Operation { get; init; } -> string!`
- `Parent { get; init; } -> string?`
- `Scope { get; init; } -> string?`
- `Subject { get; init; } -> string!`
- `SubjectKind { get; init; } -> string?`
- `TraceId { get; init; } -> string?`

**`Levee.Admin.AdminDrain`**: A drain's place: the audit record its cursor names, when that's a record, and a batch it has in flight.

- `AdminDrain(string! Drain, Levee.Admin.AdminDrainPhase Phase, System.Guid? At, System.DateTimeOffset? AtRecordedAt, System.DateTimeOffset? Before, bool InFlight, int Rejected, int Asked, bool Declared) -> void`
- `Asked { get; init; } -> int`
- `At { get; init; } -> System.Guid?`
- `AtRecordedAt { get; init; } -> System.DateTimeOffset?`
- `Before { get; init; } -> System.DateTimeOffset?`
- `Declared { get; init; } -> bool`
- `Drain { get; init; } -> string!`
- `InFlight { get; init; } -> bool`
- `Phase { get; init; } -> Levee.Admin.AdminDrainPhase`
- `Rejected { get; init; } -> int`

**`Levee.Admin.AdminDrainPhase`**

- `Before = 1 -> Levee.Admin.AdminDrainPhase`
- `NotStarted = 0 -> Levee.Admin.AdminDrainPhase`
- `Pass = 3 -> Levee.Admin.AdminDrainPhase`
- `Txid = 2 -> Levee.Admin.AdminDrainPhase`

**`Levee.Admin.AdminErrors`**: The codes Levee's administration's operations fail with beside Levee's own.

- `const FoundingRefused = "orgs.refused" -> string!`: The app's founding hook refused the organization (its message says why): nothing was founded.

**`Levee.Admin.AdminInboundDeliveriesPage`**

- `AdminInboundDeliveriesPage(System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminInboundDelivery!>! Deliveries, string? Next) -> void`
- `Deliveries { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminInboundDelivery!>!`
- `Next { get; init; } -> string?`

**`Levee.Admin.AdminInboundDelivery`**: A vendor's delivery as staff see it: whose it is and how it ended, never its payload, its vendor's key or a hook's word.

- `AdminInboundDelivery(System.Guid Id, string! Source, string? Connection, Levee.Admin.AdminInboundKey KeyKind, Levee.InboundState State, string? Code, int Attempts, int MaxAttempts, Levee.Admin.AdminInboundVia Via, System.DateTimeOffset ReceivedAt, System.DateTimeOffset LastReceivedAt, System.DateTimeOffset? SettledAt, int Reopened, string? Scope, string? Parent, string? Partition, string? Holder, string? HandedTo, bool Replayable, System.DateTimeOffset? ReplayableUntil) -> void`
- `Attempts { get; init; } -> int`
- `Code { get; init; } -> string?`
- `Connection { get; init; } -> string?`
- `HandedTo { get; init; } -> string?`
- `Holder { get; init; } -> string?`
- `Id { get; init; } -> System.Guid`
- `KeyKind { get; init; } -> Levee.Admin.AdminInboundKey`
- `LastReceivedAt { get; init; } -> System.DateTimeOffset`
- `MaxAttempts { get; init; } -> int`
- `Parent { get; init; } -> string?`
- `Partition { get; init; } -> string?`
- `ReceivedAt { get; init; } -> System.DateTimeOffset`
- `Reopened { get; init; } -> int`
- `Replayable { get; init; } -> bool`
- `ReplayableUntil { get; init; } -> System.DateTimeOffset?`
- `Scope { get; init; } -> string?`
- `SettledAt { get; init; } -> System.DateTimeOffset?`
- `Source { get; init; } -> string!`
- `State { get; init; } -> Levee.InboundState`
- `Via { get; init; } -> Levee.Admin.AdminInboundVia`

**`Levee.Admin.AdminInboundKey`**

- `BodyHash = 1 -> Levee.Admin.AdminInboundKey`
- `Vendor = 0 -> Levee.Admin.AdminInboundKey`

**`Levee.Admin.AdminInboundVia`**

- `Poll = 1 -> Levee.Admin.AdminInboundVia`
- `Socket = 2 -> Levee.Admin.AdminInboundVia`
- `Webhook = 0 -> Levee.Admin.AdminInboundVia`

**`Levee.Admin.AdminJob`**: A job as staff see it. `AdminJob.Name` is the operation or process it runs (none for a sealed job queued before 0.18.0); `AdminJob.Target` where it was authorized, `AdminJob.Scope` the tenant's key where that's a scope.

- `AdminJob(long Id, string? Kind, string? Name, string! Queue, Levee.Admin.AdminJobState State, int Attempt, int MaxAttempts, System.DateTimeOffset CreatedAt, System.DateTimeOffset ScheduledAt, System.DateTimeOffset? AttemptedAt, System.DateTimeOffset? FinalizedAt, Levee.Admin.AdminJobTarget Target, string? Scope, string? EnqueuedBy, bool EnqueuedBySystem, bool CancelRequested, Levee.Admin.AdminJobEnd? Ended, System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminJobError!>! Errors, Levee.Admin.AdminJobError? LastError) -> void`
- `Attempt { get; init; } -> int`
- `AttemptedAt { get; init; } -> System.DateTimeOffset?`
- `CancelRequested { get; init; } -> bool`
- `CreatedAt { get; init; } -> System.DateTimeOffset`
- `Ended { get; init; } -> Levee.Admin.AdminJobEnd?`
- `EnqueuedBy { get; init; } -> string?`
- `EnqueuedBySystem { get; init; } -> bool`
- `Errors { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminJobError!>!`
- `FinalizedAt { get; init; } -> System.DateTimeOffset?`
- `Id { get; init; } -> long`
- `Kind { get; init; } -> string?`
- `LastError { get; init; } -> Levee.Admin.AdminJobError?`
- `MaxAttempts { get; init; } -> int`
- `Name { get; init; } -> string?`
- `Queue { get; init; } -> string!`
- `ScheduledAt { get; init; } -> System.DateTimeOffset`
- `Scope { get; init; } -> string?`
- `State { get; init; } -> Levee.Admin.AdminJobState`
- `Target { get; init; } -> Levee.Admin.AdminJobTarget`

**`Levee.Admin.AdminJobEnd`**: The end Levee recorded for a job whose operation declares a discard.

- `DiscardPending = 2 -> Levee.Admin.AdminJobEnd`
- `DiscardRefused = 4 -> Levee.Admin.AdminJobEnd`
- `Discarded = 3 -> Levee.Admin.AdminJobEnd`
- `Succeeded = 1 -> Levee.Admin.AdminJobEnd`
- `Unknown = 0 -> Levee.Admin.AdminJobEnd`

**`Levee.Admin.AdminJobEnded`**

- `Cancelled = 3 -> Levee.Admin.AdminJobEnded`
- `Rescued = 1 -> Levee.Admin.AdminJobEnded`
- `Threw = 0 -> Levee.Admin.AdminJobEnded`
- `TimedOut = 2 -> Levee.Admin.AdminJobEnded`

**`Levee.Admin.AdminJobError`**: How one attempt ended: its exception's type and Levee's own code and trace, never what it said.

- `AdminJobError(int Attempt, System.DateTimeOffset? At, Levee.Admin.AdminJobEnded Ended, string? Exception, string? Code, string? Trace) -> void`
- `At { get; init; } -> System.DateTimeOffset?`
- `Attempt { get; init; } -> int`
- `Code { get; init; } -> string?`
- `Ended { get; init; } -> Levee.Admin.AdminJobEnded`
- `Exception { get; init; } -> string?`
- `Trace { get; init; } -> string?`

**`Levee.Admin.AdminJobInspected`**

- `AdminJobInspected(Levee.Admin.AdminJob? Job) -> void`
- `Job { get; init; } -> Levee.Admin.AdminJob?`

**`Levee.Admin.AdminJobState`**

- `Available = 1 -> Levee.Admin.AdminJobState`
- `Cancelled = 7 -> Levee.Admin.AdminJobState`
- `Completed = 6 -> Levee.Admin.AdminJobState`
- `Discarded = 8 -> Levee.Admin.AdminJobState`
- `Pending = 3 -> Levee.Admin.AdminJobState`
- `Retryable = 5 -> Levee.Admin.AdminJobState`
- `Running = 4 -> Levee.Admin.AdminJobState`
- `Scheduled = 2 -> Levee.Admin.AdminJobState`
- `Unknown = 0 -> Levee.Admin.AdminJobState`

**`Levee.Admin.AdminJobTarget`**

- `NoOne = 2 -> Levee.Admin.AdminJobTarget`
- `Platform = 1 -> Levee.Admin.AdminJobTarget`
- `Scope = 3 -> Levee.Admin.AdminJobTarget`
- `Unrecorded = 0 -> Levee.Admin.AdminJobTarget`

**`Levee.Admin.AdminJobsPage`**

- `AdminJobsPage(System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminJob!>! Jobs, long? Next) -> void`
- `Jobs { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminJob!>!`
- `Next { get; init; } -> long?`

**`Levee.Admin.AdminRejectedEvent`**: An event a drain rejected: which, never why nor what it held.

- `AdminRejectedEvent(string! Drain, string? EventId, string! Source, System.DateTimeOffset RejectedAt, string? Event, string? Kind, string? Operation, string? Scope, System.DateTimeOffset? OccurredAt, bool Asked) -> void`
- `Asked { get; init; } -> bool`
- `Drain { get; init; } -> string!`
- `Event { get; init; } -> string?`
- `EventId { get; init; } -> string?`
- `Kind { get; init; } -> string?`
- `OccurredAt { get; init; } -> System.DateTimeOffset?`
- `Operation { get; init; } -> string?`
- `RejectedAt { get; init; } -> System.DateTimeOffset`
- `Scope { get; init; } -> string?`
- `Source { get; init; } -> string!`

**`Levee.Admin.AdminRejectedEventsPage`**

- `AdminRejectedEventsPage(System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminRejectedEvent!>! Events, string? Next) -> void`
- `Events { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminRejectedEvent!>!`
- `Next { get; init; } -> string?`

**`Levee.Admin.AdminWebhookDeliveriesPage`**

- `AdminWebhookDeliveriesPage(System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminWebhookDelivery!>! Deliveries, string? Next) -> void`
- `Deliveries { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminWebhookDelivery!>!`
- `Next { get; init; } -> string?`

**`Levee.Admin.AdminWebhookDelivery`**: A tenant's outbound delivery as staff see it: its endpoint by origin, never its body, path or a secret.

- `AdminWebhookDelivery(System.Guid Id, System.Guid Endpoint, string? Origin, string! Scope, string? Message, string? Event, System.DateTimeOffset RecordedAt, Levee.WebhookDeliveryState State, int Attempts, System.DateTimeOffset? NextAttemptAt, string? LastOutcome, System.DateTimeOffset? SentAt, bool ReplayPending, bool EndpointOff, bool EndpointRetired) -> void`
- `Attempts { get; init; } -> int`
- `Endpoint { get; init; } -> System.Guid`
- `EndpointOff { get; init; } -> bool`
- `EndpointRetired { get; init; } -> bool`
- `Event { get; init; } -> string?`
- `Id { get; init; } -> System.Guid`
- `LastOutcome { get; init; } -> string?`
- `Message { get; init; } -> string?`
- `NextAttemptAt { get; init; } -> System.DateTimeOffset?`
- `Origin { get; init; } -> string?`
- `RecordedAt { get; init; } -> System.DateTimeOffset`
- `ReplayPending { get; init; } -> bool`
- `Scope { get; init; } -> string!`
- `SentAt { get; init; } -> System.DateTimeOffset?`
- `State { get; init; } -> Levee.WebhookDeliveryState`

**`Levee.Admin.CancelCredential`**: Declines a credential asked for: false where it's no open receipt of the caller's.

- `CancelCredential(System.Guid Receipt) -> void`
- `Receipt { get; init; } -> System.Guid`

**`Levee.Admin.CancelJob`**: Cancels a job, committed with the call: only the execution staff saw (`CancelJob.AttemptedAt` as listed, null for a job never started).

- `AttemptedAt { get; init; } -> System.DateTimeOffset?`
- `CancelJob(long Job, System.DateTimeOffset? AttemptedAt) -> void`
- `Job { get; init; } -> long`

**`Levee.Admin.ChangeClientAccess`**: Changes the words of the client `Id` at `ScopeKey` or the organization `Organization`, its secret unchanged: `Add` joins them and `Remove` leaves them. A word removed stops every token it holds at once; one added arrives with its next token. False where there's no such client unrevoked; refused where it would be left no word (revoke it instead).

- `Add { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `ChangeClientAccess(System.Guid Id, System.Collections.Generic.IReadOnlyList<string!>! Add, System.Collections.Generic.IReadOnlyList<string!>! Remove, string? ScopeKey = null, string? Organization = null) -> void`
- `Id { get; init; } -> System.Guid`
- `Organization { get; init; } -> string?`
- `Remove { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `ScopeKey { get; init; } -> string?`

**`Levee.Admin.ClientListed`**

- `Access { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `ClientId { get; init; } -> string!`
- `ClientListed(System.Guid Id, string! ClientId, System.Collections.Generic.IReadOnlyList<string!>! Access, string! IssuedBy, System.DateTimeOffset IssuedAt, string! State) -> void`
- `Id { get; init; } -> System.Guid`
- `IssuedAt { get; init; } -> System.DateTimeOffset`
- `IssuedBy { get; init; } -> string!`
- `State { get; init; } -> string!`: pending, active, revoked or awaiting_hand_over.

**`Levee.Admin.Contracts.LeveeCatalog`**: The contract this project declares, for clients: no handlers, nothing internal.

- `static Catalog { get; } -> Levee.OperationCatalog!`: Every operation this project declares that a client may call: internal ones aren't.

**`Levee.Admin.CredentialAsked`**: A credential asked for: a receipt the staff person who asked redeems on the Host's own page, signed in.

- `CredentialAsked(System.Guid Receipt, System.DateTimeOffset RedeemBy) -> void`
- `Receipt { get; init; } -> System.Guid`: What the page names it by.
- `RedeemBy { get; init; } -> System.DateTimeOffset`: When it lapses unredeemed.

**`Levee.Admin.CredentialPending`**

- `Access { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `Client { get; init; } -> string?`: The AI's client that asked for it; null where the person asked themselves.
- `CredentialPending(System.Guid Receipt, string! Kind, string! Target, System.Collections.Generic.IReadOnlyList<string!>! Access, System.DateTimeOffset? ExpiresAt, string? Client, System.DateTimeOffset RedeemBy) -> void`
- `ExpiresAt { get; init; } -> System.DateTimeOffset?`
- `Kind { get; init; } -> string!`: api_key or registered_client.
- `Receipt { get; init; } -> System.Guid`
- `RedeemBy { get; init; } -> System.DateTimeOffset`
- `Target { get; init; } -> string!`: Where it will be bound, as a person reads it.

**`Levee.Admin.CredentialTaken`**

- `CredentialTaken(string! Kind, System.Guid Id, string! PublicId, string! Secret) -> void`
- `Id { get; init; } -> System.Guid`
- `Kind { get; init; } -> string!`
- `PublicId { get; init; } -> string!`: A key's prefix, or a client's client_id.
- `Secret { get; init; } -> string!`: The key, or the client's secret: shown once, kept nowhere.

**`Levee.Admin.DeclaredOrganizationRole`**: A role the app declares (its `LeveeOptions.Membership`), by the name it's declared with.

- `DeclaredOrganizationRole(string! Name) -> void`
- `Name { get; init; } -> string!`

**`Levee.Admin.EventReplayOutcome`**

- `Asked = 2 -> Levee.Admin.EventReplayOutcome`
- `NotFound = 0 -> Levee.Admin.EventReplayOutcome`
- `Requested = 1 -> Levee.Admin.EventReplayOutcome`

**`Levee.Admin.FoundOrganization`**: Makes `Owner` the first member of the organization `Organization`, as the top role: refused where it has a member already (`scope.taken`). Where the app keeps a row of its own for an organization, its founding hook makes it in the same transaction.

- `FoundOrganization(string! Organization, string! Owner) -> void`
- `Organization { get; init; } -> string!`
- `Owner { get; init; } -> string!`

**`Levee.Admin.GrantMember`**: Makes `Subject` a member of the organization holding `Roles`, or replaces the roles they hold with them, the whole set: refused where it names none (revoke them instead), where it leaves the organization no owner (`scope.last_owner`), and for a role granting a word the caller's connection doesn't hold.

- `GrantMember(string! Organization, string! Subject, System.Collections.Generic.IReadOnlyList<Levee.Admin.OrganizationRole!>! Roles) -> void`
- `Organization { get; init; } -> string!`
- `Roles { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.OrganizationRole!>!`
- `Subject { get; init; } -> string!`

**`Levee.Admin.InboundReplayOutcome`**

- `Expired = 4 -> Levee.Admin.InboundReplayOutcome`
- `NotFound = 0 -> Levee.Admin.InboundReplayOutcome`
- `Processed = 3 -> Levee.Admin.InboundReplayOutcome`
- `Replayed = 1 -> Levee.Admin.InboundReplayOutcome`
- `Unfinished = 2 -> Levee.Admin.InboundReplayOutcome`
- `UnknownSource = 5 -> Levee.Admin.InboundReplayOutcome`

**`Levee.Admin.InspectJob`**: One job, with every attempt's end.

- `InspectJob(long Job) -> void`
- `Job { get; init; } -> long`

**`Levee.Admin.InvitationListed`**

- `Address { get; init; } -> string!`
- `EndedAt { get; init; } -> System.DateTimeOffset?`
- `ExpiresAt { get; init; } -> System.DateTimeOffset`
- `Id { get; init; } -> System.Guid`
- `InvitationListed(System.Guid Id, string! Address, System.Collections.Generic.IReadOnlyList<Levee.Admin.OrganizationRole!>! Roles, string! InvitedBy, System.DateTimeOffset InvitedAt, System.DateTimeOffset ExpiresAt, string! State, System.DateTimeOffset? EndedAt) -> void`
- `InvitedAt { get; init; } -> System.DateTimeOffset`
- `InvitedBy { get; init; } -> string!`
- `Roles { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.OrganizationRole!>!`
- `State { get; init; } -> string!`: pending, accepted, declined, revoked or expired.

**`Levee.Admin.InviteMember`**: Invites `Address` to the organization holding `Roles`, for `Days` days (1 to 30): its pending invitation to the address refreshed where there is one. An organization with no member is invited its first owner so. Refused where it names no role, and for a role granting a word the caller's connection doesn't hold.

- `Address { get; init; } -> string!`
- `Days { get; init; } -> int`
- `InviteMember(string! Organization, string! Address, System.Collections.Generic.IReadOnlyList<Levee.Admin.OrganizationRole!>! Roles, int Days = 7) -> void`
- `Organization { get; init; } -> string!`
- `Roles { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.OrganizationRole!>!`

**`Levee.Admin.IssueClient`**: Asks for an OAuth client at `ScopeKey` or the organization `Organization`, as `IssueKey` asks for a key.

- `Access { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `IssueClient(System.Guid Request, System.Collections.Generic.IReadOnlyList<string!>! Access, string? ScopeKey = null, string? Organization = null) -> void`
- `Organization { get; init; } -> string?`
- `Request { get; init; } -> System.Guid`
- `ScopeKey { get; init; } -> string?`

**`Levee.Admin.IssueKey`**: Asks for an API key at `ScopeKey` (or for `Holder` there) holding `Access`: no key is made, and no secret is answered here. The staff person who asked takes it on the Host's own page, signed in, before `CredentialAsked.RedeemBy`. `Request` is the caller's, the same across its retries.

- `Access { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `ExpiresAt { get; init; } -> System.DateTimeOffset?`
- `Holder { get; init; } -> string?`
- `IssueKey(System.Guid Request, string! ScopeKey, System.Collections.Generic.IReadOnlyList<string!>! Access, string? Holder = null, System.DateTimeOffset? ExpiresAt = null) -> void`
- `Request { get; init; } -> System.Guid`
- `ScopeKey { get; init; } -> string!`

**`Levee.Admin.JobCancelOutcome`**

- `Finished = 4 -> Levee.Admin.JobCancelOutcome`
- `Moved = 3 -> Levee.Admin.JobCancelOutcome`
- `NotFound = 0 -> Levee.Admin.JobCancelOutcome`
- `Running = 2 -> Levee.Admin.JobCancelOutcome`
- `Waiting = 1 -> Levee.Admin.JobCancelOutcome`

**`Levee.Admin.JobRetryOutcome`**

- `Completed = 5 -> Levee.Admin.JobRetryOutcome`
- `Duplicate = 8 -> Levee.Admin.JobRetryOutcome`
- `Ended = 6 -> Levee.Admin.JobRetryOutcome`
- `Moved = 2 -> Levee.Admin.JobRetryOutcome`
- `NotFound = 0 -> Levee.Admin.JobRetryOutcome`
- `Retried = 1 -> Levee.Admin.JobRetryOutcome`
- `Running = 3 -> Levee.Admin.JobRetryOutcome`
- `Spent = 7 -> Levee.Admin.JobRetryOutcome`
- `Waiting = 4 -> Levee.Admin.JobRetryOutcome`

**`Levee.Admin.KeyListed`**

- `Access { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`
- `ExpiresAt { get; init; } -> System.DateTimeOffset?`
- `Holder { get; init; } -> string?`
- `Id { get; init; } -> System.Guid`
- `IssuedAt { get; init; } -> System.DateTimeOffset`
- `IssuedBy { get; init; } -> string!`
- `KeyListed(System.Guid Id, string! Prefix, System.Collections.Generic.IReadOnlyList<string!>! Access, string! IssuedBy, System.DateTimeOffset IssuedAt, System.DateTimeOffset? ExpiresAt, System.DateTimeOffset? RevokedAt, System.DateTimeOffset? LastUsedAt, string? Holder) -> void`
- `LastUsedAt { get; init; } -> System.DateTimeOffset?`
- `Prefix { get; init; } -> string!`
- `RevokedAt { get; init; } -> System.DateTimeOffset?`

**`Levee.Admin.ListClients`**: The OAuth clients registered at `ScopeKey`, or at the organization `Organization`: one of the two.

- `ListClients(string? ScopeKey = null, string? Organization = null) -> void`
- `Organization { get; init; } -> string?`
- `ScopeKey { get; init; } -> string?`

**`Levee.Admin.ListDrains`**: Each drain's place in the audit, what it rejected and what it was asked to deliver again.

- `ListDrains() -> void`

**`Levee.Admin.ListInboundDeliveries`**: Every vendor's received deliveries, newest first: each one's binding and how it ended, never its payload or key.

- `Before { get; init; } -> string?`
- `ListInboundDeliveries(string? Source = null, string? Scope = null, Levee.InboundState? State = null, string? Before = null, int Take = 50) -> void`
- `Scope { get; init; } -> string?`
- `Source { get; init; } -> string?`
- `State { get; init; } -> Levee.InboundState?`
- `Take { get; init; } -> int`

**`Levee.Admin.ListInvitations`**

- `ListInvitations(string! Organization) -> void`
- `Organization { get; init; } -> string!`

**`Levee.Admin.ListJobs`**: Every tenant's jobs, newest first, a page below `ListJobs.Before`: what each runs and who enqueued it, never its arguments.

- `Before { get; init; } -> long?`
- `ListJobs(System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminJobState>? States = null, string? Queue = null, string? Scope = null, long? Before = null, int Take = 50) -> void`
- `Queue { get; init; } -> string?`
- `Scope { get; init; } -> string?`
- `States { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.AdminJobState>?`
- `Take { get; init; } -> int`

**`Levee.Admin.ListKeys`**

- `Holder { get; init; } -> string?`
- `ListKeys(string! ScopeKey, string? Holder = null) -> void`
- `ScopeKey { get; init; } -> string!`

**`Levee.Admin.ListMembers`**

- `ListMembers(string! Organization) -> void`
- `Organization { get; init; } -> string!`

**`Levee.Admin.ListOrganizations`**: The organizations Levee holds a member, a project or a pending invitation for, in the order of their keys, a page at a time: Levee's own record of them, never the app's (its names, its plans).

- `After { get; init; } -> string?`
- `Limit { get; init; } -> int`
- `ListOrganizations(string? After = null, int Limit = 50) -> void`

**`Levee.Admin.ListRejectedEvents`**: The events a drain rejected, newest first: which, never why its receiver refused them nor what they held.

- `Before { get; init; } -> string?`
- `Drain { get; init; } -> string?`
- `ListRejectedEvents(string? Drain = null, string? Before = null, int Take = 50) -> void`
- `Take { get; init; } -> int`

**`Levee.Admin.ListWebhookDeliveries`**: Every tenant's outbound webhook deliveries, newest first: each by its endpoint's origin, never its body.

- `Before { get; init; } -> string?`
- `Endpoint { get; init; } -> System.Guid?`
- `ListWebhookDeliveries(string? Scope = null, System.Guid? Endpoint = null, Levee.WebhookDeliveryState? State = null, string? Before = null, int Take = 50) -> void`
- `Scope { get; init; } -> string?`
- `State { get; init; } -> Levee.WebhookDeliveryState?`
- `Take { get; init; } -> int`

**`Levee.Admin.MemberListed`**

- `MemberListed(string! Subject, System.Collections.Generic.IReadOnlyList<Levee.Admin.OrganizationRole!>! Roles) -> void`
- `Roles { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.OrganizationRole!>!`
- `Subject { get; init; } -> string!`

**`Levee.Admin.OrganizationListed`**

- `Members { get; init; } -> int`: How many members it has.
- `Organization { get; init; } -> string!`: Its key.
- `OrganizationListed(string! Organization, int Members, System.Collections.Generic.IReadOnlyList<string!>! Owners, int Projects, int? PendingInvitations) -> void`
- `Owners { get; init; } -> System.Collections.Generic.IReadOnlyList<string!>!`: Some of its owners (the top role), at most 10.
- `PendingInvitations { get; init; } -> int?`: Its pending invitations; null where Levee.Invitations isn't composed.
- `Projects { get; init; } -> int`: How many of the app's partitions are under it.

**`Levee.Admin.OrganizationRole`**: A role a member holds, or an invitation grants, in an organization: one the app declares, by its name, or one the organization defined, by its id.

- `virtual EqualityContract { get; } -> System.Type!`
- `OrganizationRole() -> void`
- `OrganizationRole(Levee.Admin.OrganizationRole! original) -> void`
- `virtual PrintMembers(System.Text.StringBuilder! builder) -> bool`

**`Levee.Admin.OrganizationsPage`**

- `Next { get; init; } -> string?`: The key to list past for the next page; null for the last.
- `Organizations { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.Admin.OrganizationListed!>!`: This page's, in the order of their keys.
- `OrganizationsPage(System.Collections.Generic.IReadOnlyList<Levee.Admin.OrganizationListed!>! Organizations, string? Next) -> void`

**`Levee.Admin.PendingCredentials`**: The calling staff person's receipts still to redeem: for the Host's page, never a client's.

- `PendingCredentials() -> void`

**`Levee.Admin.QueryAudit`**: The audit's records of one tenant's scope (`QueryAudit.Scope`), one parent's level (`QueryAudit.Parent`) or, naming neither, the platform's own, in [`QueryAudit.From`, `QueryAudit.To`) at most 31 days long, newest first, every holder's: who wrote what and the events it tracked, never its input or result.

- `Before { get; init; } -> string?`
- `From { get; init; } -> System.DateTimeOffset`
- `Operation { get; init; } -> string?`
- `Parent { get; init; } -> string?`
- `QueryAudit(System.DateTimeOffset From, System.DateTimeOffset To, string? Scope = null, string? Parent = null, string? Operation = null, string? Subject = null, string? Before = null, int Take = 50) -> void`
- `Scope { get; init; } -> string?`
- `Subject { get; init; } -> string?`
- `Take { get; init; } -> int`
- `To { get; init; } -> System.DateTimeOffset`

**`Levee.Admin.RedeemCredential`**: Makes the credential `Receipt` names and answers its secret, this once: by the staff person who asked, signed in on the Host's own page, never a client.

- `Receipt { get; init; } -> System.Guid`
- `RedeemCredential(System.Guid Receipt) -> void`

**`Levee.Admin.ReplayInboundDelivery`**: Processes a vendor's delivery that didn't process again, by its source, within the source's window, under the binding it was accepted with.

- `Delivery { get; init; } -> System.Guid`
- `ReplayInboundDelivery(System.Guid Delivery, string! Source) -> void`
- `Source { get; init; } -> string!`

**`Levee.Admin.ReplayRejectedEvent`**: Asks a drain to deliver an event it rejected again, as the owner's replay asks.

- `Drain { get; init; } -> string!`
- `EventId { get; init; } -> string!`
- `ReplayRejectedEvent(string! Drain, string! EventId) -> void`

**`Levee.Admin.ReplayWebhookDelivery`**: Sends a tenant's webhook delivery again, named with its tenant, as the tenant's own replay does.

- `Delivery { get; init; } -> System.Guid`
- `ReplayWebhookDelivery(string! Scope, System.Guid Delivery) -> void`
- `Scope { get; init; } -> string!`

**`Levee.Admin.RetryJob`**: Runs a job that didn't finish again, as whoever enqueued it: only the execution staff saw (`RetryJob.AttemptedAt` as listed, null for a job never started), and never one that ran to its end or whose end Levee decided.

- `AttemptedAt { get; init; } -> System.DateTimeOffset?`
- `Job { get; init; } -> long`
- `RetryJob(long Job, System.DateTimeOffset? AttemptedAt) -> void`

**`Levee.Admin.RevokeClient`**: Revokes the client `Id` at once: no token is issued to it again, and none it holds is honored.

- `Id { get; init; } -> System.Guid`
- `Organization { get; init; } -> string?`
- `RevokeClient(System.Guid Id, string? ScopeKey = null, string? Organization = null) -> void`
- `ScopeKey { get; init; } -> string?`

**`Levee.Admin.RevokeInvitation`**: Revokes the organization's pending invitation `Invitation`: false where it isn't one.

- `Invitation { get; init; } -> System.Guid`
- `Organization { get; init; } -> string!`
- `RevokeInvitation(string! Organization, System.Guid Invitation) -> void`

**`Levee.Admin.RevokeKey`**: Revokes the key `Id` at `ScopeKey` (and `Holder`) at once: false where there's no such key unrevoked.

- `Holder { get; init; } -> string?`
- `Id { get; init; } -> System.Guid`
- `RevokeKey(System.Guid Id, string! ScopeKey, string? Holder = null) -> void`
- `ScopeKey { get; init; } -> string!`

**`Levee.Admin.RevokeMember`**: Removes `Subject` from the organization: false where they weren't a member; refused for its last owner.

- `Organization { get; init; } -> string!`
- `RevokeMember(string! Organization, string! Subject) -> void`
- `Subject { get; init; } -> string!`

**`Levee.Admin.TenantOrganizationRole`**: A role the organization defined (Levee's `ITenantRoles`), by the id it was defined with.

- `Id { get; init; } -> System.Guid`
- `TenantOrganizationRole(System.Guid Id) -> void`

**`Levee.Admin.WebhookReplayOutcome`**

- `HeldOff = 2 -> Levee.Admin.WebhookReplayOutcome`
- `NotFound = 0 -> Levee.Admin.WebhookReplayOutcome`
- `Replayed = 1 -> Levee.Admin.WebhookReplayOutcome`
- `Retired = 3 -> Levee.Admin.WebhookReplayOutcome`

## Levee.AspNetCore

**`Levee.AspNetCore.LeveeApiEndpointRouteBuilderExtensions`**: An app's public API: routes it designs (paths, versions, resources), each answered by the operation its handler returns, sent through the `Dispatcher` as the caller the host supplies.

- `static Created<TResult>(this Microsoft.AspNetCore.Builder.RouteHandlerBuilder! route, System.Func<TResult, Microsoft.AspNetCore.Http.HttpRequest!, string!>! location) -> Microsoft.AspNetCore.Builder.RouteHandlerBuilder!`
- `static MapLeveeApi(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, string! prefix, System.Func<Microsoft.AspNetCore.Http.HttpContext!, Levee.Principal?>! caller, string! document = "v1") -> Microsoft.AspNetCore.Routing.RouteGroupBuilder!`: A group of the app's public routes under `prefix`, in OpenAPI document `document`. A route whose handler returns an operation is sent through the dispatcher as `caller` makes it, with the request's `Idempotency-Key`, and answered with what it returned: 200, or 201 with `LeveeApiEndpointRouteBuilderExtensions.Created`; a failure, or a request that can't be read, as a problem. Any other route in the group is the app's own, documented as ASP.NET Core documents it.
- `static MapLeveeApi(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, string! prefix, System.Func<Microsoft.AspNetCore.Http.HttpContext!, System.Threading.Tasks.ValueTask<Levee.Principal?>>! caller, string! document = "v1") -> Microsoft.AspNetCore.Routing.RouteGroupBuilder!`: A group of the app's public routes under `prefix`, in OpenAPI document `document`. A route whose handler returns an operation is sent through the dispatcher as `caller` makes it, with the request's `Idempotency-Key`, and answered with what it returned: 200, or 201 with `LeveeApiEndpointRouteBuilderExtensions.Created`; a failure, or a request that can't be read, as a problem. Any other route in the group is the app's own, documented as ASP.NET Core documents it.
- `static Translates(this Microsoft.AspNetCore.Builder.RouteHandlerBuilder! route, string! code, string! to) -> Microsoft.AspNetCore.Builder.RouteHandlerBuilder!`: Answers the operation's `code` as `to`, its kind, message, fields and trace kept: a code an operation stopped declaring, kept for the clients built on it. The document lists `to` for this route, not `code`.

**`Levee.AspNetCore.LeveeBody<T>`**: A public route's JSON body, read as the operation's input is read on `/ops` (Levee's wire options: an unknown member, a member sent twice or a number in quotes refused), whatever the host's own JSON options are. One that can't be read is answered `input.invalid` before the route's handler runs.

- `static BindAsync(Microsoft.AspNetCore.Http.HttpContext! context, System.Reflection.ParameterInfo! parameter) -> System.Threading.Tasks.ValueTask<Levee.AspNetCore.LeveeBody<T>?>`
- `Value { get; } -> T`

**`Levee.AspNetCore.LeveeConsentBuilder`**: A consent `LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent` mapped: a convention added to it holds for each of its endpoints, its forms' included.

- `Form(string! path, System.Delegate! begin) -> Levee.AspNetCore.LeveeConsentBuilder!`: Another form that begins the same consent, finished at the same callback as the same caller: its page, `TPage`, at `path`, and its begin, a POST there answered by the operation `begin` returns.
- `Form<TPage>(string! path, System.Delegate! begin) -> Levee.AspNetCore.LeveeConsentBuilder!`

**`Levee.AspNetCore.LeveeConsentEndpointRouteBuilderExtensions`**: Maps a user's consent at a vendor in a Host part: the form's page, its begin and the vendor's callback, by one call.

- `static MapLeveeConsent(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, string! path, System.Delegate! begin, string! callback, System.Func<Levee.OAuthConsentCallback!, Levee.IOperation<Levee.Unit>!>! finish, string! scheme, System.Func<System.Security.Claims.ClaimsPrincipal!, Levee.Principal?>! caller) -> Levee.AspNetCore.LeveeConsentBuilder!`: A user's consent, each step sent as the caller the browser's session makes: that session read by `scheme` (a Host whose people sign in on Levee's pages: `LeveeIdentitySession.Scheme`), made the app's person by `caller` (its generated `LeveeSignIn.Principal`), never a bearer token a browser doesn't send. GET: the form's page, , the app's own component given the form, its antiforgery token for that session; no one signed in is sent to the session's sign-in.POST: the begin, its token checked for that session before anything is bound, then the operation returns (from the route's values, its query, its form) sent, and the browser sent to the vendor, bound to the attempt by a cookie the callback reads; afterwards it comes back to the request's returnUrl, else the form's page, beneath the Host's mount.GET, the redirect URI's literal path: its state checked against this browser's cookie in constant time before anything is sent, then 's operation sent, and the browser sent back to where it began, a local address alone. A refusal a person reads is the page `AddLeveeHostPages(o => o.ConsentRefused<T>())` names, else plain text. Another form beginning the same consent: `LeveeConsentBuilder.Form`.
- `static MapLeveeConsent<TPage>(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, string! path, System.Delegate! begin, string! callback, System.Func<Levee.OAuthConsentCallback!, Levee.IOperation<Levee.Unit>!>! finish, string! scheme, System.Func<System.Security.Claims.ClaimsPrincipal!, Levee.Principal?>! caller) -> Levee.AspNetCore.LeveeConsentBuilder!`

**`Levee.AspNetCore.LeveeDevelopmentAuthentication`**

- `static AddLeveeDevelopment(this Microsoft.AspNetCore.Authentication.AuthenticationBuilder! authentication) -> Microsoft.AspNetCore.Authentication.AuthenticationBuilder!`: Development's stand-in for the Host's own authentication: a request whose bearer token a web's Development sign-in made (`AddLeveeDevelopmentSignIn`) is its caller, each value the web's form asked a claim of its name, as the identity provider's token would carry it; the delegate `MapLeveeOperations` takes makes the principal from them. A token with Development's prefix that it can't read fails; any other request it answers no result and forwards nowhere, so where it's the default scheme no other scheme reads it. A Host on Levee.Identity takes the provider's tokens alone, and a person signs in to it from a command line as a device does (Levee.Client's `LeveeDeviceSignIn`). The Host refuses to start outside Development with it registered.
- `const Scheme = "LeveeDevelopment" -> string!`: The scheme's name, the default one in Development unless the app names another.

**`Levee.AspNetCore.LeveeEndpointRouteBuilderExtensions`**

- `static MapLeveeOperations(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, System.Func<Microsoft.AspNetCore.Http.HttpContext!, Levee.Principal?>! principal) -> Microsoft.AspNetCore.Routing.RouteGroupBuilder!`: `GET {Operations}` lists the catalog, as the access policy and the admissions list it to the caller (`IAccessPolicy.ListsAsync`, `IAdmission.ListsAsync`); `GET {Operations}/catalog` answers the same operations as the published catalog has them, every type they reach included, which `dotnet levee connect` writes another platform's client from; `POST {Operations}/{name}` runs an operation with the body as its input. A write sent again with the same `Idempotency-Key` header answers the result it committed. One that failed rolled back and kept no key, so a retry runs it again: what it did outside the platform (`Effects.External`) is harmless to repeat, as it declares (`Idempotency.Idempotent`, LEVEE105). Both need a caller: `principal` is the host's authentication, who the request runs as, or null for no one. Internal operations are neither listed nor run. `{Operations}` is where the app composes it, `AddLeveeOperations(configuration, o => o.Paths.Operations = "/ops")` (`LeveePaths.Operations`).
- `static MapLeveeOperations(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, System.Func<Microsoft.AspNetCore.Http.HttpContext!, System.Threading.Tasks.ValueTask<Levee.Principal?>>! principal) -> Microsoft.AspNetCore.Routing.RouteGroupBuilder!`: `GET {Operations}` lists the catalog, as the access policy and the admissions list it to the caller (`IAccessPolicy.ListsAsync`, `IAdmission.ListsAsync`); `GET {Operations}/catalog` answers the same operations as the published catalog has them, every type they reach included, which `dotnet levee connect` writes another platform's client from; `POST {Operations}/{name}` runs an operation with the body as its input. A write sent again with the same `Idempotency-Key` header answers the result it committed. One that failed rolled back and kept no key, so a retry runs it again: what it did outside the platform (`Effects.External`) is harmless to repeat, as it declares (`Idempotency.Idempotent`, LEVEE105). Both need a caller: `principal` is the host's authentication, who the request runs as, or null for no one. Internal operations are neither listed nor run. `{Operations}` is where the app composes it, `AddLeveeOperations(configuration, o => o.Paths.Operations = "/ops")` (`LeveePaths.Operations`).

**`Levee.AspNetCore.LeveeHealthEndpointRouteBuilderExtensions`**

- `static MapLeveeHealth(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints) -> Microsoft.AspNetCore.Routing.RouteGroupBuilder!`: `GET {Live}` runs no check: it answers while the process does, so a database that's down never restarts every replica. `GET {Ready}` runs every check ASP.NET's health checks hold: Levee's (each role the Host connects as, the queue it works, sign-in's store and sweep) and the app's own. Each answers its status alone (`Healthy`, `Degraded`, both 200; `Unhealthy`, 503), never cached and naming no check: what failed, and why, is logged. It sets no authorization: an orchestrator's probe carries no credential, so the Host says `.AllowAnonymous()`.

**`Levee.AspNetCore.LeveeHostPages`**: The pages a person reads that a Host part answers with, each the app's own component, rendered in its own layout: Levee gives it what to say (`LeveePage.State`). Each is named where the Host composes (`services.AddLeveeHostPages(o => o.ConsentRefused<ConsentRefused>())`); a page not named is Levee's plain text.

- `ConsentRefused<TPage>() -> void`

**`Levee.AspNetCore.LeveeHostPagesServiceCollectionExtensions`**: Names the pages a Host part answers with.

- `static AddLeveeHostPages(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Action<Levee.AspNetCore.LeveeHostPages!>! configure) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`: The pages the Host renders itself, each its own component; one it doesn't name is answered as Levee's plain text.

**`Levee.AspNetCore.LeveeHttpRequestExtensions`**

- `static LeveeRawBodyAsync(this Microsoft.AspNetCore.Http.HttpRequest! request, int maxBytes, System.Threading.CancellationToken ct) -> System.Threading.Tasks.ValueTask<System.ReadOnlyMemory<byte>>`: The request's body, read once and kept for the request, so a caller delegate verifies a signature over the bytes the route's `LeveeBody` then binds. A body over `maxBytes`, by its `Content-Length` or as it's read (chunked), throws `BadHttpRequestException` 413: a `MapLeveeApi` route answers it as a problem, a hand-written route answers it itself. A later call holds the kept bytes to its own cap.

**`Levee.AspNetCore.LeveeOpenApiServiceCollectionExtensions`**: The OpenAPI document of an app's public API, as true to the wire as `GET /ops` is.

- `static AddLeveeOpenApi(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, string! document = "v1", System.Action<Microsoft.AspNetCore.OpenApi.OpenApiOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`: ASP.NET Core's OpenAPI document `document`, showing only the routes of `LeveeApiEndpointRouteBuilderExtensions.MapLeveeApi`'s group of that name (never `/ops`). Each route the dispatcher answers is shown as its operation is: its body and answer by the wire's schemas, described by the contract's vocabulary; its failures as problems, the codes it can answer under `x-levee-codes`; an optional `Idempotency-Key` on a write; its operation, access and effects under `x-levee-operation`, `x-levee-access` and `x-levee-effects`. How a caller signs in is the app's: add its security scheme in `configure`. Serve it with `MapOpenApi()`.
- `const DefaultDocument = "v1" -> string!`: The document a public API is in unless it names another: ASP.NET Core's own default.

**`Levee.AspNetCore.LeveeProblems`**: An `Error` as HTTP, the same for every projection: `LeveeEndpointRouteBuilderExtensions.MapLeveeOperations` and an app's own (typed REST routes, a webhook) alike.

- `static Problem(Levee.Error! error, Microsoft.AspNetCore.Http.HttpContext! http) -> Levee.ProblemView!`: The problem body, its trace the error's or else the request's.
- `static Result(Levee.Error! error, Microsoft.AspNetCore.Http.HttpContext! http, System.Text.Json.JsonSerializerOptions? json = null) -> Microsoft.AspNetCore.Http.IResult!`: The response: `application/problem+json`, with `Retry-After` when the error carries a wait.
- `static Status(Levee.ErrorKind kind) -> int`

## Levee.Assistant

**`Levee.Assistant.AssistantPlace`**: Where an assistant's tools act: a project (a partition's scope key), an organization (a parent), or none. The app binds it; the model never chooses it. Its tools are the operations that run there alone, the place filled into each, and a call whose input names another place is refused before it's sent. What a handler does then is the app's own code, as the person.

- `static None { get; } -> Levee.Assistant.AssistantPlace!`: No place: the operations whose input names no scope (a person's own, unscoped ones, and a staff member's across the platform, which may reach any project). A chat bound to a project uses that project's tools.
- `static Organization(string! parent) -> Levee.Assistant.AssistantPlace!`: An organization: the operations at a parent's level whose input names it, each held to `parent`.
- `Parent { get; } -> string?`: The parent, for an organization.
- `static Project(string! scope) -> Levee.Assistant.AssistantPlace!`: A project: the operations whose input names a partition's scope, each held to `scope`.
- `Scope { get; } -> string?`: The partition's scope key, for a project.
- `With(string! input, object? value) -> Levee.Assistant.AssistantPlace!`: This place, with `value` filled into `input` for every tool that takes it (`LeveeAssistantOptions.BoundInputs`).

**`Levee.Assistant.LeveeAssistant`**: A signed-in person's operations as tools for the app's chat assistant. Making them grants nothing: each call goes through the ordinary pipeline as the person, judged afresh, and audited; a refusal is the model's to read.

- `ToolsAsync(Levee.Assistant.AssistantPlace! place, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<System.Collections.Generic.IReadOnlyList<Microsoft.Extensions.AI.AIFunction!>!>>!`: In a web: the tools of whoever the web's `LeveeClient` sends as (the signed-in person's session) at `place`, listed as the platform lists them that person there, each call sent to the platform's `/ops` on that session. Make them for each request: the session is that request's.
- `ToolsAsync(Levee.Principal! person, Levee.Assistant.AssistantPlace! place, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<System.Collections.Generic.IReadOnlyList<Microsoft.Extensions.AI.AIFunction!>!>>!`: In a Host: `person`'s tools at `place`, listed as `GET /ops` lists them, each call sent through the `Dispatcher` as them. Its audit's entry is `assistant`.

**`Levee.Assistant.LeveeAssistantOptions`**: How a person's operations are made into tools. Every choice has a default that works unset.

- `BoundInputs { get; set; } -> System.Collections.Generic.IReadOnlyCollection<string!>!`: Inputs the app fills rather than the model (a conversation's id), by their name on the wire: taken out of every tool's schema, whatever the model sends for them dropped, in any casing, and filled from the place's `AssistantPlace.With`. A tool taking one its place doesn't supply is refused as the tools are made.
- `Description { get; set; } -> System.Func<Levee.OperationDescriptor!, string!>?`: What the model reads of a tool. Unset, its operation's summary, else its name.
- `Include { get; set; } -> System.Func<Levee.OperationDescriptor!, bool>?`: Narrows the tools, by an operation's metadata, say (`d.Get<T>()`). Unset, every operation the person is listed.
- `LeveeAssistantOptions() -> void`
- `Name { get; set; } -> System.Func<Levee.OperationDescriptor!, string!>?`: A tool's name. Unset, its operation's with each dot an underscore (`notes.create` is `notes_create`), as MCP names it.
- `Render { get; set; } -> System.Func<Levee.OperationDescriptor!, System.Text.Json.JsonElement, object?>?`: A result as something other than its JSON (an `AIContent` the model should see), or null for the JSON. One that throws is logged, and the model told the call completed without seeing its result, never the JSON it would have hidden.
- `RequiresApproval { get; set; } -> System.Func<Levee.OperationDescriptor!, bool>?`: Which tools ask before they run: each it picks is an `ApprovalRequiredAIFunction`, and asking is the app's (its chat client hands it the call to approve). Unset, none: every call just runs, judged as the person.

**`Levee.Assistant.LeveeAssistantServiceCollectionExtensions`**

- `static AddLeveeAssistant(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Action<Levee.Assistant.LeveeAssistantOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`: A `LeveeAssistant`, every option defaulted unless `configure` sets it.

## Levee.Client

**`Levee.Client.DeviceAuthorization`**: What a device shows the person signing it in: `DeviceAuthorization.UserCode` to enter at `DeviceAuthorization.VerificationUri` (or `DeviceAuthorization.VerificationUriComplete`, the code in it, for a link or a QR code), before `DeviceAuthorization.Expires`. `DeviceAuthorization.DeviceCode` is the device's own, never shown: what it polls with.

- `DeviceAuthorization(string! DeviceCode, string! UserCode, System.Uri! VerificationUri, System.Uri? VerificationUriComplete, System.DateTimeOffset Expires, System.TimeSpan Interval) -> void`
- `DeviceCode { get; init; } -> string!`
- `Expires { get; init; } -> System.DateTimeOffset`
- `Interval { get; init; } -> System.TimeSpan`
- `UserCode { get; init; } -> string!`
- `VerificationUri { get; init; } -> System.Uri!`
- `VerificationUriComplete { get; init; } -> System.Uri?`

**`Levee.Client.DeviceTokens`**: The person's tokens, once they approved the device: `DeviceTokens.AccessToken` its bearer until `DeviceTokens.Expires`, `DeviceTokens.RefreshToken` its next.

- `AccessToken { get; init; } -> string!`
- `DeviceTokens(string! AccessToken, string? RefreshToken, System.DateTimeOffset Expires) -> void`
- `Expires { get; init; } -> System.DateTimeOffset`
- `RefreshToken { get; init; } -> string?`

**`Levee.Client.LeveeClient`**: A platform's operations over HTTP, typed by a Contracts project's catalog (`LeveeCatalog.Catalog`; a web's, `LeveeWebCatalog.Catalog`, every Contracts project it references), on the contract wire the platform itself reads and writes, so what it refuses is refused here the same way. Authentication is the app's, a handler on the `HttpClient` (`AddLeveeClient(...).AddHttpMessageHandler<T>()`). Anything that isn't the platform's own answer (a connection refused, a body cut off, a sign-in page, what the contract doesn't read, a problem that disagrees with its status) is `ErrorKind.Unavailable``LeveeErrors.Unreachable`; the caller's cancellation is thrown, never answered.

- `LeveeClient(System.Net.Http.HttpClient! http, Levee.OperationCatalog! catalog, Levee.Client.LeveeClientOptions? options = null) -> void`
- `ResumeAsync<TItem>(Levee.ISubscription<TItem>! subscription, string? after, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Client.LeveeSubscription<Levee.Client.ResumableEvent<TItem>>!>>!`
- `SendAsync<TResult>(Levee.IOperation<TResult>! operation, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`
- `SendAsync<TResult>(Levee.IOperation<TResult>! operation, string? idempotencyKey, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TResult>>!`
- `SubscribeAsync<TItem>(Levee.ISubscription<TItem>! subscription, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Client.LeveeSubscription<TItem>!>>!`

**`Levee.Client.LeveeClientOptions`**

- `IdempotencyKeys { get; set; } -> bool`: Whether each write carries an idempotency key. Off for a client that sends as no one (what anyone may do), whose caller the platform can't tell apart from anyone else's, so it holds no key: its writes are sent once, never retried. A web (Levee.Web) whose visitors may sign in leaves it on: a signed-out visitor's write goes with no key, and once.
- `LeveeClientOptions() -> void`
- `Prefix { get; set; } -> string!`: Where the platform maps its operations (its `o.Paths.Operations`), beneath the client's `BaseAddress`, which names where the platform is mounted (`https://example.com/api/`).
- `Retries { get; set; } -> int`: How many times a transient failure (`Error.Transient`) is tried again before it's answered. A write is retried under the idempotency key it was first sent with, so a retry after a lost response gets the first result. What one did outside the platform (`Effects.External`) is harmless to repeat, as it declares (`Idempotency.Idempotent`, LEVEE105).
- `RetryDelay { get; set; } -> System.TimeSpan`: The wait before the first retry, doubled each time, unless the failure says when to come back.
- `RetryWindow { get; set; } -> System.TimeSpan`: How long after its first send a call is still sent again. A write's key is the platform's for its `LeveeOptions.IdempotencyKeyLifetime` (24 hours, from just before its commit), so a window well inside that is what makes a retry find the first result rather than write again.

**`Levee.Client.LeveeClientServiceCollectionExtensions`**

- `static AddLeveeClient(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Levee.OperationCatalog! catalog, System.Action<System.Net.Http.HttpClient!>! configure, System.Action<Levee.Client.LeveeClientOptions!>? options = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`: A `LeveeClient` for the platform whose contract is `catalog` (a Contracts project's `LeveeCatalog.Catalog`; a web's `LeveeWebCatalog.Catalog`), through `IHttpClientFactory`: set its base address in `configure`, and add the app's authentication to what this returns, as a handler.

**`Levee.Client.LeveeDeviceSignIn`**: A device's side of signing a person in by the device authorization grant (RFC 8628), against the Host's provider: `LeveeDeviceSignIn.StartAsync` asks for a code to show, `LeveeDeviceSignIn.WaitAsync` polls until the person answers it, and `LeveeDeviceSignIn.RefreshAsync` keeps the token going. Its provider is the Host's address, under the path it's mounted at if it is, where its discovery names the endpoints it asks; `clientId` the device client the Tool registered (`DeviceClientAsync`). It asks for `LeveeDeviceSignIn.Scope`, a refresh token; the access token is the person's, sent as the bearer of a `LeveeClient`. It follows no redirect: what it sends carries the person's refresh token, and goes to the provider's own endpoints alone.

- `Dispose() -> void`
- `LeveeDeviceSignIn(System.Uri! provider, string! clientId, System.Net.IWebProxy? proxy = null) -> void`: The device's side against the provider at `provider` (its mount included), as `clientId`, through `proxy` where the device reaches it through one (the system's otherwise). Its transport is its own and follows no redirect.
- `RefreshAsync(string! refreshToken, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<Levee.Result<Levee.Client.DeviceTokens!>>!`: The person's next tokens from `refreshToken`; one revoked or expired is `LeveeErrors.Unauthenticated`: sign in again.
- `const Scope = "offline_access" -> string!`: What a device asks for: `offline_access`, a refresh token, so it stays signed in until it's revoked.
- `StartAsync(System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<Levee.Result<Levee.Client.DeviceAuthorization!>>!`: A code for the person to approve, from the provider's device authorization endpoint.
- `WaitAsync(Levee.Client.DeviceAuthorization! authorization, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<Levee.Result<Levee.Client.DeviceTokens!>>!`: Polls the token endpoint at the code's interval until the person approves the device (its tokens), denies it (`LeveeErrors.DeviceDenied`) or the code expires (`LeveeErrors.DeviceExpired`): slower each time the provider asks it to, and twice as slow after a poll that didn't reach it. The caller's cancellation is thrown.

**`Levee.Client.LeveeSubscription<TItem>`**: An open subscription's items, read once, as they come. It holds the stream open until it's disposed (or read to its end); disposing it, read or not, closes it.

- `DisposeAsync() -> System.Threading.Tasks.ValueTask`
- `GetAsyncEnumerator(System.Threading.CancellationToken cancellationToken = default(System.Threading.CancellationToken)) -> System.Collections.Generic.IAsyncEnumerator<TItem>!`

**`Levee.Client.ResumableEventKind`**

- `Item = 2 -> Levee.Client.ResumableEventKind`
- `Position = 3 -> Levee.Client.ResumableEventKind`: A position past every item read before it.
- `Reset = 0 -> Levee.Client.ResumableEventKind`: What follows is what is: discard what's held.
- `Resumed = 1 -> Levee.Client.ResumableEventKind`: What follows changed since the position resumed from.

**`Levee.Client.ResumableEvent<TItem>`**: What a resumed stream reads, in order (`LeveeClient.ResumeAsync`).

- `Item { get; } -> TItem`: The item, for `ResumableEventKind.Item`.
- `Kind { get; } -> Levee.Client.ResumableEventKind`
- `Position { get; } -> string?`: For `ResumableEventKind.Position`, what to resume from: opaque, bound to this caller, scope and input, and held for `LeveeOptions.SubscriptionResume`. Null where the platform could hand none, so what's held reads whole on the next open.
- `ResumableEvent() -> void`

**`~override Levee.Client.ResumableEvent`1`**

- `ToString() -> string`

## Levee.Http

**`Levee.Http.Acts`**: What a vendor's action does there, so why sending it again does nothing twice. Only `Acts.Reads` is sent outside the handler of an operation declaring `Effects.External`: the others change the vendor's state, which is what that declaration says of an operation.

- `ByKey = 2 -> Levee.Http.Acts`: Changes the vendor's state, held by the vendor to the idempotency key it carries, made of its send id (`ProviderRequest.WithIdempotencyKey`) and the operation's scope, so every send of it, from every run, carries the same key and the vendor acts once, and two tenants' equal send ids are two keys. The send id names one send the app means: one the operation that decided to send made and kept, since two sends about one thing are two acts. Sent only from an operation declaring `Effects.External`.
- `Idempotently = 1 -> Levee.Http.Acts`: Changes the vendor's state to the same state however often it's sent (an upsert by the caller's id, a delete by id). Sent only from an operation declaring `Effects.External`.
- `Once = 3 -> Levee.Http.Acts`: Changes the vendor's state, and the vendor holds it to no key (a message, a call to a legacy API): Levee holds it to one send per key instead, a marker committed before anything leaves. A run that finds the marker sends nothing until a read of the vendor's (the landed callback) says the earlier send landed, which it answers, or is absent, which sends it again; sent with `SendAsync(request.WithIdempotencyKey(sendId), landed, ct)`, the key on the marker alone. Sent only from an operation declaring `Effects.External`.
- `Reads = 0 -> Levee.Http.Acts`: Changes nothing at the vendor (a lookup, a quote, a translation): sent again, it reads again.

**`Levee.Http.AuthorizationCodeClient`**: The app's client at a vendor's OAuth 2.0 token endpoint, for the authorization-code grant (RFC 6749 §4.1), made from the app's settings record, its secret marked `[property: Secret]` there: where the token endpoint is (https), who the client is, and the redirect URI its authorization requests name, which the code's exchange names again. It never prints its secret.

- `AuthorizationCodeClient(System.Uri! authorizeEndpoint, System.Uri! tokenEndpoint, string? clientId, string? clientSecret, System.Uri! redirectUri) -> void`: The client, and the vendor's authorization endpoint its consents begin at (`AuthorizationCode.BeginAsync`): absolute https, its own query kept as written.
- `AuthorizationCodeClient(System.Uri! tokenEndpoint, string? clientId, string? clientSecret, System.Uri! redirectUri) -> void`
- `AuthorizeEndpoint { get; } -> System.Uri?`: The vendor's authorization endpoint, where Levee sends the user to consent: `https://auth.acme.example/oauth/authorize`. Null for a client whose authorization requests aren't Levee's.
- `ClientId { get; } -> string!`: The app's client id at the vendor.
- `RedirectUri { get; } -> System.Uri!`: Where the vendor sends the user back with a code, as the authorization request named it: absolute, and named again in the code's exchange exactly as written here, since a vendor compares it byte for byte.
- `TokenEndpoint { get; } -> System.Uri!`: The vendor's token endpoint, absolute and https, its path and query written into the token request as given: `https://auth.acme.example/oauth/token`.

**`Levee.Http.AuthorizationCodeOptions`**: How a provider's users' grants are exchanged, as the app's code decides it.

- `AttemptLifetime { get; set; } -> System.TimeSpan`: How long a begun consent waits for its callback before it ends: ten minutes, and a minute to an hour.
- `Authentication { get; set; } -> Levee.Http.TokenEndpointAuthentication`: How the client authenticates at the token endpoint: HTTP Basic, which RFC 6749 has every server take, unless the vendor says otherwise.
- `AuthorizationCodeOptions() -> void`
- `ExpirySkew { get; set; } -> System.TimeSpan`: How long before an access token ends it's refreshed, so none is sent as it runs out: a minute. One the vendor issued no refresh token for is sent until it ends, since nothing would be had in its place.
- `Parameters { get; } -> System.Collections.Generic.IDictionary<string!, string!>!`: The vendor's own parameters on each authorization request, in order: Google's `access_type=offline` and `prompt=consent` for a refresh token, Linear's `actor=app`. Never a name Levee writes (`response_type`, `client_id`, `redirect_uri`, `scope`, `state`, `code_challenge`, `code_challenge_method`).
- `Scope { get; set; } -> string?`: The scope a consent asks for, written into the authorization request as the vendor spells it: space-separated (`files.read offline_access`), comma-separated where the vendor's are (`read,write`). None by default.

**`Levee.Http.AuthorizationCode<TClient>`**: A user's consent at `TClient`'s vendor, as an adapter takes and lets go of it: the code the vendor sent the user back with exchanged once, its grant kept by Levee for the connection, and that grant disconnected. Registered by `AddLeveeAuthorizationCode`; the sends themselves carry `ProviderCredential.Granted(connection.Grant)`.

- `BeginAsync(Levee.OAuthGrant! grant, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.OAuthConsentRequest!>>!`: Begins the user's consent for `grant`: the vendor's authorization request, made by Levee (its client, redirect URI, scope, the vendor's own parameters, a `state` and PKCE's challenge), and the attempt it starts kept in Levee's store with its verifier, in place of any begun before, which can no longer finish. From the handler of an `Effects.Write` operation that loaded the connection, as the one whose consent it is: the attempt commits, or rolls back, with it. The begin `MapLeveeConsent` maps sends the browser on.
- `ConfirmAsync(Levee.PendingConsent! pending, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.ConsentGeneration>>!`: Makes `pending` the consent that stands, in the operation's own transaction, so it commits, or rolls back, with the app's write: from then on its token is sent, and every send and refresh under the one before is fenced. Answers the generation it became; `provider.consent_superseded` where it no longer waits (a newer consent, a disconnect, a rejection, its lifetime past, its row given another holder). Last in the handler that finished it: the grant is held until that operation ends.
- `ConfirmContinuingAsync(Levee.PendingConsent! pending, Levee.ConsentGeneration replaced, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.ConsentGeneration>>!`: Confirms `pending` as `AuthorizationCode.ConfirmAsync` does, declaring it continues the consent `replaced`: the app's assertion, after its read of who consented, that it reached the same vendor account as the consent `replaced` names, the generation the app kept with this connection's account. Levee can't check an account; it holds the declaration to the grant (`replaced` another grant's is a bug, thrown) and to the consent standing. Continued, a poll cursor bound to the replaced consent carries over to the new one, atomically with the confirm, so a reconnect of the same account resumes its feed rather than reading it again from nothing. `provider.consent_discontinued`, nothing changed and the pending consent still waiting, where `replaced` isn't the consent standing: the connection disconnected or its grant retired since, never consented to, or another consent standing. A confirm otherwise refused answers as `AuthorizationCode.ConfirmAsync`'s.
- `ConsentAsync(Levee.OAuthGrant! grant, string! code, System.Threading.CancellationToken ct, string? codeVerifier = null) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Exchanges `code`, the one the vendor sent the user back with, for `grant`'s tokens, once: the code recorded as spent before it leaves, so a callback delivered twice exchanges it once, and what it got kept only if no newer consent or disconnect came meanwhile (`provider.consent_superseded` otherwise). From the handler of an `Effects.External` operation that loaded the connection, never the one that made it. `codeVerifier` is PKCE's, where the authorization request sent its challenge.
- `DisconnectAsync(Levee.OAuthGrant! grant, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Forgets `grant`'s tokens in the operation's own transaction, so it commits, or rolls back, with the operation's write: before the connection's grant is replaced or its row removed, which the save refuses otherwise.
- `FinishAsync(Levee.OAuthConsentCallback! callback, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Finishes the consent `callback` came back for: the attempt its state names, begun by the caller in this scope and holding what it held, taken once, and its code exchanged with the attempt's verifier for the grant's tokens. `provider.consent_unknown` where no such attempt waits. From the handler of the callback's `Effects.External` operation, which `MapLeveeConsent` sends.
- `FinishPendingAsync(Levee.OAuthConsentCallback! callback, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.PendingConsent!>>!`: Finishes the consent `callback` came back for as `AuthorizationCode.FinishAsync` does, and keeps what the vendor answered waiting for the app's decision: the consent that stands goes on being sent, and nothing is sent under this one but its reads of who consented, each once (`ProviderCredential.Pending`), until the app confirms it in its own write (`AuthorizationCode.ConfirmAsync`) or rejects it (`AuthorizationCode.RejectAsync`). From the handler of the callback's operation, declared `Effects.Write` and `Effects.External`; a holder's consent (`Holders.Consent`) is finished only so.
- `GenerationAsync(Levee.OAuthGrant! grant, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.ConsentGeneration>!`: The consent of `grant` that stands, as the operation's own transaction reads it, opening nothing: what an app compares with the generation it kept something under.
- `RejectAsync(Levee.PendingConsent! pending, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Forgets `pending`, beside the operation, so it's forgotten whatever the operation answers after: the consent that stood goes on standing. Again, or after a confirm, it changes nothing.

**`Levee.Http.ClientCredentials`**: The app's client at a vendor's OAuth 2.0 token endpoint, for the client-credentials grant (RFC 6749 §4.4), made from the app's settings record (`settings => new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret)`), its secret marked `[property: Secret]` there: where the token endpoint is (https), and who the client is. It never prints its secret, or anything of the endpoint's address but its scheme, host and path.

- `ClientCredentials(System.Uri! tokenEndpoint, string! clientId, string! clientSecret) -> void`
- `ClientId { get; } -> string!`: The app's client id at the vendor.
- `TokenEndpoint { get; } -> System.Uri!`: The vendor's token endpoint, absolute and https, its path and query written into the token request as given: `https://auth.acme.example/oauth/token`.

**`Levee.Http.ClientCredentialsOptions`**: How a provider's OAuth 2.0 client-credentials tokens are asked for, as the app's code decides it: the scope, how the client authenticates at the token endpoint, and how long before a token expires it's had again.

- `Authentication { get; set; } -> Levee.Http.TokenEndpointAuthentication`: How the client authenticates at the token endpoint: HTTP Basic, which RFC 6749 has every server take, unless the vendor says otherwise.
- `ClientCredentialsOptions() -> void`
- `Connections { get; set; } -> int`: Where each connection is a client of its own (`AddLeveeConnectionClientCredentials`), how many connections' tokens this process keeps: past it, the least recently sent is let go, and had again when it's next sent.
- `ExpirySkew { get; set; } -> System.TimeSpan`: How long before a token expires it's had again, so none is sent as it runs out: a minute, or half the token's lifetime when that's shorter.
- `Scope { get; set; } -> string?`: The scope the token is asked for, space-separated, where the vendor takes one; none when unset.

**`Levee.Http.DeliversAttribute`**: On a provider action, beside its `ProviderActionAttribute`: it delivers to a person or another system (a mail, a text, a push, a webhook). Under `dotnet levee dev` the send is captured instead, answered with the response its mapping declares (`LeveeDeliveryServiceCollectionExtensions.AddLeveeDelivery`) and kept in the checkout's inbox, unless the provider is let through to its vendor. An action not marked is never taken for a delivery.

- `Channel { get; } -> Levee.Http.DeliveryChannel`
- `DeliversAttribute(Levee.Http.DeliveryChannel channel) -> void`

**`Levee.Http.DeliveryChannel`**: What a delivery reaches someone by, as the inbox lists it.

- `Email = 0 -> Levee.Http.DeliveryChannel`
- `Other = 4 -> Levee.Http.DeliveryChannel`
- `Push = 2 -> Levee.Http.DeliveryChannel`
- `Sms = 1 -> Levee.Http.DeliveryChannel`
- `Webhook = 3 -> Levee.Http.DeliveryChannel`

**`Levee.Http.DevDelivery`**: What a captured delivery shows in the inbox: who it's to (an address, a number, a device), and what it says. A sign-in code or an invitation sent from the operation sign-in or membership sends is code-bearing without saying so; one the app sends from elsewhere (its own magic link) says `DevDelivery.CodeBearing`, so its subject and bodies are shown only to `dotnet levee dev inbox --code --to`.

- `CodeBearing { get; init; } -> bool`
- `DevDelivery(System.Collections.Generic.IReadOnlyList<string!>! to) -> void`
- `Html { get; init; } -> string?`: Shown inert: rendered in a sandboxed frame, never inline.
- `Subject { get; init; } -> string?`
- `Text { get; init; } -> string?`
- `To { get; } -> System.Collections.Generic.IReadOnlyList<string!>!`

**`Levee.Http.DevUses`**: What a provider's sends reach in Development (`ProviderAttribute.Dev`), and in a test Host run as Development. Every choice sends through the provider's whole pipeline (its timeouts, retries, once markers, billed records and logs): only the wire differs. Never anywhere else: outside Development every provider reaches its vendor.

- `Drop = 6 -> Levee.Http.DevUses`: Fire-and-forget (a marketing pixel): every action answered as sent, nothing sent, and logged as dropped with what it would have sent, its secrets left out. For a provider whose every action answers nothing (`Unit`); unlike `DevUses.Off`, which fails, the caller sees success.
- `Local = 3 -> Levee.Http.DevUses`: An emulator the dev stack runs (MinIO, LocalStack, Azurite), which the app's Development settings point the provider at.
- `Off = 5 -> Levee.Http.DevUses`: Unavailable: every attempt answered as the vendor down (a 503), so the app's handling of an outage runs, retries included. The outage drill a run can choose for any provider (`dotnet levee dev --off <provider>`).
- `Real = 4 -> Levee.Http.DevUses`: The vendor itself, with a developer's credential: said why (`ProviderAttribute.Because`).
- `Sandbox = 2 -> Levee.Http.DevUses`: The vendor's own test environment, which the app's Development settings point the provider at.
- `StandIn = 1 -> Levee.Http.DevUses`: The stand-in its adapter declares (`StandInAttribute`), answering at the wire: what `ProviderAttribute.Dev` unset means.

**`Levee.Http.EventRead`**: An event's read that answers no item, said of the event (`ProviderEvent.Skip`, `ProviderEvent.End`): taken as any `EventRead`.

- `EventRead() -> void`

**`Levee.Http.EventRead<TEvent>`**: What a streamed answer's read makes of one event: its data read as an item (`ProviderEvent.Read`), the event passed over (`ProviderEvent.Skip`), the answer's last word (`ProviderEvent.End`), or a failure, any `Error` (`ProviderEvent.BrokeOff`, `ProviderEvent.Unexpected`).

- `Bind<TOut>(System.Func<TEvent, Levee.Http.EventRead<TOut>>! next) -> Levee.Http.EventRead<TOut>`
- `EventRead() -> void`
- `static Item(TEvent item) -> Levee.Http.EventRead<TEvent>`: An item made otherwise than by reading the event's data (its name, what `EventRead.Bind` makes of one).
- `Map<TOut>(System.Func<TEvent, TOut>! map) -> Levee.Http.EventRead<TOut>`
- `static implicit operator Levee.Http.EventRead<TEvent>(Levee.Error! error) -> Levee.Http.EventRead<TEvent>`
- `static implicit operator Levee.Http.EventRead<TEvent>(Levee.Http.EventRead word) -> Levee.Http.EventRead<TEvent>`

**`Levee.Http.Kept<T>`**: What a kept action's read answered, and how long Levee keeps it (`ProviderReply.KeepFor`, `ProviderKeeping.KeepFor`): the reply decides, since a vendor may say "not found" inside a 200. A failure, or an answer read without `KeepFor`, is answered and never kept.

- `Kept() -> void`
- `Result { get; } -> Levee.Result<T>`: What the call answers.
- `static implicit operator Levee.Http.Kept<T>(Levee.Error! error) -> Levee.Http.Kept<T>`
- `static implicit operator Levee.Http.Kept<T>(Levee.Result<T> result) -> Levee.Http.Kept<T>`

**`Levee.Http.LeveeDeliveryServiceCollectionExtensions`**

- `static AddLeveeDelivery<TClient, TBody, TAnswer>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, string! action, System.Func<TBody!, Levee.Http.DevDelivery!>! delivery, System.Func<TBody!, TAnswer>! answer) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`
- `static AddLeveeDelivery<TClient, TBody>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, string! action, System.Func<TBody!, Levee.Http.DevDelivery!>! delivery) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`

**`Levee.Http.LeveeProviderServiceCollectionExtensions`**

- `static AddLeveeAuthorizationCode<TSettings>(this Microsoft.Extensions.DependencyInjection.IHttpClientBuilder! builder, System.Func<TSettings!, Levee.Http.AuthorizationCodeClient!>! client, System.Action<Levee.Http.AuthorizationCodeOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`
- `static AddLeveeClientCredentials<TSettings, TKey>(this Microsoft.Extensions.DependencyInjection.IHttpClientBuilder! builder, System.Func<TSettings!, System.Uri!>! tokenEndpoint, System.Linq.Expressions.Expression<System.Func<TKey!, string?>!>! clientId, System.Linq.Expressions.Expression<System.Func<TKey!, string?>!>! secret, System.Action<Levee.Http.ClientCredentialsOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`
- `static AddLeveeClientCredentials<TSettings>(this Microsoft.Extensions.DependencyInjection.IHttpClientBuilder! builder, System.Func<TSettings!, Levee.Http.ClientCredentials!>! client, System.Action<Levee.Http.ClientCredentialsOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`
- `static AddLeveeConnectionClientCredentials<TSettings, TCredential>(this Microsoft.Extensions.DependencyInjection.IHttpClientBuilder! builder, System.Func<TSettings!, System.Uri!>! tokenEndpoint, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! clientId, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! secret, System.Action<Levee.Http.ClientCredentialsOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`
- `static AddLeveeEndpointProvider<TClient>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Action<Levee.Http.ProviderOptions!>? options = null, bool localhost = false) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`
- `static AddLeveeGrantOf<TOwner>(this Microsoft.Extensions.DependencyInjection.IHttpClientBuilder! builder) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`
- `static AddLeveeKey(this Microsoft.Extensions.DependencyInjection.IHttpClientBuilder! builder, Levee.Http.ProviderKey! key) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`: The provider's own key, put on each of its sends that reaches the vendor: read from the provider's key record (`[Settings("Section", KeyOf = typeof(TheProvider))]`) by the members `key` names, by Levee alone, as the send is handed to the wire, and to the address the registration made alone. A send Development answers itself (a delivery captured, a stand-in, `Off`, `Drop`) never has it, so a Host there starts without it: `AddLeveeProvider<AcmeMailApi, AcmeMailSettings>(s => s.Url).AddLeveeKey(ProviderKey.Bearer<AcmeMailKey>(key => key.Key))`. A send with a credential of its own (`WithCredential`) carries that one instead. Call it on what `AddLeveeProvider` returns, in place of an authentication handler.
- `static AddLeveeProvider<TClient, TSettings>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Func<TSettings!, System.Uri!>! address, System.Action<Levee.Http.ProviderOptions!>? options = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`
- `static AddLeveeProvider<TClient>(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Action<System.Net.Http.HttpClient!>! configure, System.Action<Levee.Http.ProviderOptions!>? options = null) -> Microsoft.Extensions.DependencyInjection.IHttpClientBuilder!`

**`Levee.Http.PlatformRefusals`**: What another Levee platform refuses with, put in the app's own words by the adapter that calls it.

- `static MapRefusals<T>(this Levee.Result<T> answer, System.Func<Levee.Error!, Levee.Error?>? map = null) -> Levee.Result<T>`

**`Levee.Http.ProviderActionAttribute`**: On a method of a typed provider client: one of the vendor's actions, and what it does at the vendor. Every action is sent again, by Levee's retries, a job's, a process's next run, or a run after a crash, since each of them runs at least once, so what an action does is something a repeat does nothing twice to, or, where the vendor holds it to nothing, is held to one send by a marker of Levee's (`Acts.Once`). The method that sends is the action it sends as: no call restates it.

- `Acts { get; } -> Levee.Http.Acts`
- `Billed { get; set; } -> bool`: The vendor charges for every send it receives (a lookup billed per call), whatever the action does. Each send is recorded before it leaves, in a transaction of its own, and its outcome after (`IBilledSends`); Levee's retries send it again only after an attempt that failed before the wire (a provider's handler), since each one handed to the wire may have been a charge.
- `Keeps { get; set; } -> bool`: A read whose answer is kept for the time its reply decides (`ProviderReply.KeepFor`), so asking again sends nothing, whatever has been written since: looked up at the send, after the call's admission and every hold of the send's, keyed by the scope, the holder, the credential's row (never its secret), the action and the request, and kept sealed in the app's shared store. Only an `Acts.Reads` action, sent with the provider's own credential or one sealed on a row.
- `KeepsAcrossScopes { get; set; } -> bool`: A kept answer shared by every scope sending with the same credential row (the provider's own: every scope), its holder still apart: whether the vendor's terms allow one account's answer to be handed to every tenant using it is the app's to read in its contract. Only with `ProviderActionAttribute.Keeps`.
- `KeepsVersion { get; set; } -> int`: Moves every key the action's answers are kept under: raised when its read maps the vendor's reply differently and the record it keeps hasn't changed (a changed record or converter moves them itself). Only with `ProviderActionAttribute.Keeps`.
- `KeyHeader { get; set; } -> string?`: The header an `Acts.ByKey` action sends its key in, when the vendor doesn't take the IETF's `Idempotency-Key`. Not for any other action, which sends none; one place of the three.
- `KeyMember { get; set; } -> string?`: The top-level member of its body, as the wire names it, an `Acts.ByKey` action's key is in, where the vendor reads it there: the body carries the send id `ProviderRequest.WithIdempotencyKey` is handed, Levee writes the vendor's key in its place, and every attempt sends that body. One place of the three.
- `KeyQuery { get; set; } -> string?`: The query parameter an `Acts.ByKey` action sends its key in, where the vendor reads it there: `ProviderRequest.WithIdempotencyKey` adds it, and nothing else may name it. One place of the three.
- `Name { get; } -> string!`
- `ProviderActionAttribute(string! name, Levee.Http.Acts acts) -> void`
- `ReadsWhoConsented { get; set; } -> bool`: A read of who consented (the vendor's account, its user info) that a consent waiting for the app's decision is sent with, once, before the app confirms it: `ProviderCredential.Pending(pending)` goes to actions so marked alone, `Acts.Reads` ones, of the grant's own provider or one sharing it, each sent once.
- `SendIdHeader { get; set; } -> string?`: The header a `ProviderActionAttribute.Billed` action sends its send id in (`X-Request-Id`, say), when the vendor takes one and names it on its invoice or its logs: the id its record is kept under, so the two are matched. Not for an action that isn't billed.

**`Levee.Http.ProviderAttribute`**: On a typed provider client: the vendor it speaks for, by the name its calls are logged and traced under, and how the vendor names members on the wire. The class is the vendor's API as the vendor writes it (its records and actions): it takes `ProviderClient` of itself, is registered with `LeveeProviderServiceCollectionExtensions.AddLeveeProvider`, and the adapter that takes it maps its records into the app's own types, so none of the vendor's leaves the adapter.

- `Because { get; set; } -> string?`: Why Development reaches the real vendor (`DevUses.Real`): what no stand-in, sandbox or emulator gives.
- `Dev { get; set; } -> Levee.Http.DevUses`: What its sends reach in Development: unset, the stand-in its adapter declares (`StandInAttribute`), so a handler holds no branch on the environment and a reader sees the difference here.
- `Name { get; } -> string!`
- `Naming { get; set; } -> System.Text.Json.Serialization.JsonKnownNamingPolicy`: The vendor's naming of members (snake_case, say) where a record's `[JsonPropertyName]` doesn't say; camelCase when unset.
- `Platform { get; set; } -> bool`: The provider is another Levee platform, its client written by `dotnet levee connect`: its wire is the contract's (each operation posted by its name under the platform's operations path), so its actions read what an operation answers with `ProviderReply.Answer` and `ProviderReply.Items`. Its registered address is where the platform serves its operations; one with no path of its own means `/ops` there. Never with `ProviderAttribute.Naming`.
- `ProviderAttribute(string! name) -> void`

**`Levee.Http.ProviderClient<TClient>`**: What a typed provider client sends through: its vendor's base address and authentication, configured once where it's registered, its timeouts and retries, its failures as Levee's, an event and a log per attempt. Each send is made from one of `TClient`'s actions, the method marked `ProviderActionAttribute` it's called in, which says what it does at the vendor. Made only by its registration, so no other HttpClient reaches the vendor.

- `ForgetAsync(Levee.Http.ProviderCredential! credential, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Forgets every answer kept under `credential`'s row (every slot on it), for this operation's scope and holder; a platform operation's forget reaches the answers shared across scopes too. Committed with the operation's write.
- `ForgetAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Forgets every answer kept under the provider's own credential, for this operation's scope and holder; a platform operation's forget reaches the answers shared across scopes too. Committed with the operation's write.
- `ForgetAsync(string! action, Levee.Http.ProviderRequest! request, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Unit>>!`: Forgets the answer kept for `request`, as the kept action whose method is `action` (`nameof(YourAction)`) would send it (erasure, an answer found wrong); one shared across scopes only from a platform operation. Committed with the operation's write.
- `SendAsync<T>(System.Func<System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<T>>!>! call, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<T>>!`
- `SendAsync<T>(System.Func<System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<T>>!>! call, string! key, System.Func<System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<Levee.Landing<T>!>>!>! landed, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<T>>!`
- `SendAsync<T>(System.Func<string!, System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<T>>!>! call, string! key, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<T>>!`
- `SendAsync<TResponse>(Levee.Http.ProviderRequest! request, System.Func<Levee.Http.ProviderReply!, Levee.Http.Kept<TResponse>>! read, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<TResponse>>!`
- `SendAsync<TResponse>(Levee.Http.ProviderRequest! request, System.Func<Levee.Http.ProviderReply!, Levee.Result<TResponse>>! read, System.Func<System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<Levee.Landing<TResponse>!>>!>! landed, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<TResponse>>!`
- `SendAsync<TResponse>(Levee.Http.ProviderRequest! request, System.Func<Levee.Http.ProviderReply!, Levee.Result<TResponse>>! read, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<TResponse>>!`
- `SendAsync<TResponse>(Levee.Http.ProviderRequest! request, System.Func<System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<Levee.Landing<TResponse>!>>!>! landed, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<TResponse>>!`
- `SendAsync<TResponse>(Levee.Http.ProviderRequest! request, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<TResponse>>!`
- `StreamAsync<TEvent>(Levee.Http.ProviderRequest! request, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<Levee.Http.ProviderStream<TEvent>!>>!`
- `StreamAsync<TResponse>(Levee.Http.ProviderRequest! request, System.Func<Levee.Http.ProviderReply!, Levee.Result<TResponse>>! read, System.Threading.CancellationToken ct, string! action = "") -> System.Threading.Tasks.Task<Levee.Result<TResponse>>!`
- `Transport() -> System.Net.Http.HttpClient!`: The provider's pipeline as an `HttpClient`, for its vendor's SDK alone: handed straight to the SDK (its constructor, or returned from its HTTP client factory), never kept or sent through. Each request the SDK makes goes through this client as the action whose SDK call is running (`ProviderClient.SendAsync`), with its timeouts, retries, failures, records and logs; one made outside any such call is never sent. It holds no connection: an SDK that caches it, or disposes it, changes nothing. Set the SDK's own retries off (Levee's are the call's).

**`Levee.Http.ProviderContent`**: A request's body that's no record of the vendor's: a document's bytes under its media type (`ProviderContent.Bytes`), or a multipart body of parts, a vendor's record and a document's bytes side by side (`ProviderContent.Related`, as Google's uploads take a file's metadata and its bytes; `ProviderContent.FormData`, as a form's upload does). Sent by `ProviderRequest.Post`, `Put`, `Patch` or `Delete`, written once for the call as every body is, so each attempt, and the send after a 401, carries the same bytes. Levee keeps its own copy of what it's handed, and a multipart body framed once more as it's written; past the provider's `ProviderOptions.MaxRequestBytes`, the send is answered `provider.request_too_large`, nothing sent. Never logged, never shown: a trace says a body was sent, not what it was.

- `static Bytes(string! mediaType, byte[]! bytes) -> Levee.Http.ProviderContent!`: A document's bytes, sent as they are under `mediaType` (`application/pdf`, `image/png`, `text/csv; charset=utf-8`, its parameters as written). Copied as it's made: changing the array after changes nothing sent. Not JSON, a form or multipart, each of which has its own shape.
- `static FormData(params Levee.Http.ProviderPart![]! parts) -> Levee.Http.ProviderContent!`: A `multipart/form-data` body (RFC 7578) of `parts`, each named as the vendor's form names it (`ProviderPart.Named`).
- `static Related(params Levee.Http.ProviderPart![]! parts) -> Levee.Http.ProviderContent!`: A `multipart/related` body (RFC 2387) of `parts` in order, the first its root: a file's metadata, `ProviderPart.Json`, then its bytes, `ProviderPart.Bytes`, as Google's `uploadType=multipart` takes them. No part named.

**`Levee.Http.ProviderCredential`**: A credential chosen per call (a tenant's own key, the platform's), with the connection the app keeps it under: sent where the vendor reads it, on every attempt, and nowhere else. It prints as its connection alone, so no log, exception or record that writes it holds the credential; a billed send's record names the connection.

- `static Basic(string! connection, string! username, string! password) -> Levee.Http.ProviderCredential!`: HTTP Basic (RFC 7617): `Authorization: Basic`, the username and password joined by a colon as UTF-8, in base64. The username holds no colon, and neither holds a control character; the password may be empty, as a vendor that takes its key as the username has it.
- `static Basic<TCredential>(Levee.Sealed<TCredential!>! credential, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! username, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! password) -> Levee.Http.ProviderCredential!`
- `static Bearer(string! connection, string! token) -> Levee.Http.ProviderCredential!`: A bearer token, sent as `Authorization: Bearer`.
- `static Bearer<TCredential>(Levee.Sealed<TCredential!>! credential, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! token) -> Levee.Http.ProviderCredential!`
- `static ClientCredentials<TCredential>(Levee.Sealed<TCredential!>! credential) -> Levee.Http.ProviderCredential!`
- `static Granted(Levee.OAuthGrant! grant) -> Levee.Http.ProviderCredential!`: The connection's OAuth grant, a user's consent at the vendor: Levee has its access token from where it keeps the grant, refreshes it on whichever node needs it, and sends it as a bearer token, on a provider registered with `AddLeveeAuthorizationCode`.
- `static Granted(Levee.OAuthGrant! grant, Levee.ConsentGeneration generation) -> Levee.Http.ProviderCredential!`: As `ProviderCredential.Granted`, sent only under the consent `generation` names (one the app kept something under, as it confirmed it): a newer consent, a disconnect, or another grant on the row answers `provider.consent_superseded`, nothing sent.
- `static Header(string! connection, string! name, string! value) -> Levee.Http.ProviderCredential!`: A key in a header of the vendor's (`X-Api-Key`, say).
- `static Header<TCredential>(Levee.Sealed<TCredential!>! credential, string! name, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! value) -> Levee.Http.ProviderCredential!`
- `static Headers(string! connection, params (string! Name, string! Value)[]! parts) -> Levee.Http.ProviderCredential!`: A credential the vendor reads from several headers together (an account's id and its key): one connection, every part held to the wire, kept out of every log, span and exception, refused and had again as a whole.
- `static Headers<TCredential>(Levee.Sealed<TCredential!>! credential, params (string! Name, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! Value)[]! parts) -> Levee.Http.ProviderCredential!`
- `const InPath = "{credential}" -> string!`: The segment of an action's path a `ProviderCredential.Path` credential is put in, `{credential}`, written into the path as it's interpolated: `ProviderRequest.Get($"{ProviderCredential.InPath}/info.json/{zip}")`.
- `static Path(string! connection, string! value) -> Levee.Http.ProviderCredential!`: A key in the URL's path, where the vendor takes it there alone: put where the action's path names `ProviderCredential.InPath`, once, escaped as a segment's data. The path Levee shows (a test's `VendorSend.Path`) keeps the placeholder.
- `static Path<TCredential>(Levee.Sealed<TCredential!>! credential, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! value) -> Levee.Http.ProviderCredential!`
- `static Pending(Levee.PendingConsent! pending) -> Levee.Http.ProviderCredential!`: The token of a consent waiting for the app's decision (`AuthorizationCode<TClient>.FinishPendingAsync`), sent from the operation that finished it to the actions that read who consented (`ProviderActionAttribute.ReadsWhoConsented`) of its grant's provider or those sharing it, each once: never sent again past the wire, nor after a 401, and nothing after the app decides on it.
- `static Query(string! connection, string! name, string! value) -> Levee.Http.ProviderCredential!`: A key in the query, where the vendor takes it there alone.
- `static Query<TCredential>(Levee.Sealed<TCredential!>! credential, string! name, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! value) -> Levee.Http.ProviderCredential!`
- `static Signed<TCredential>(System.Collections.Generic.IReadOnlyList<Levee.Sealed<TCredential!>?>! slots, System.Linq.Expressions.Expression<System.Func<TCredential!, string?>!>! secret) -> Levee.Http.ProviderCredential!`

**`Levee.Http.ProviderCredentialExchange`**: The app's own exchange for a call's credential (a token for one of its connections, which live in its database, so no registration's): had before the send, and had again, once, when the action's read answers `ProviderReply.CredentialRefused`, the request then sent once more and recorded as a retry of the refused send. `refused` is the credential the vendor refused, which the exchange never hands back; null for the call's first. A failure it answers is the call's, nothing sent.

- `virtual Invoke(Levee.Http.ProviderCredential? refused, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<Levee.Http.ProviderCredential!>>!`

**`Levee.Http.ProviderEvent`**: One server-sent event of a vendor's streamed answer, handed to its action's read: its name and its data, read only into one of the vendor's records, never as text, so the record is what the vendor is held to.

- `BrokeOff(string? why = null) -> Levee.Error!`: The vendor broke its answer off, saying so in an event (an `error` event of an overloaded model): `LeveeErrors.ProviderUnavailable`, transient, ending the stream as a connection that broke off does.
- `DataIs(string! sentinel) -> bool`: Whether its data is exactly `sentinel` (a vendor's `[DONE]`): compared, never read as text.
- `End() -> Levee.Http.EventRead`: The event is the answer's last word (a vendor's `[DONE]`): the stream ends there, whatever follows it.
- `Name { get; } -> string!`: The event's `event` field, or `message` where it names none, as the spec reads it.
- `Read<T>() -> Levee.Http.EventRead<T>`
- `Skip() -> Levee.Http.EventRead`: The event is passed over (a vendor's ping, metadata the action doesn't map): the stream reads on.
- `Unexpected(string? why = null) -> Levee.Error!`: An event the action doesn't read: `LeveeErrors.ProviderUnexpectedResponse`, ending the stream.

**`Levee.Http.ProviderKeeping`**: How a kept action's read keeps what it read: `reply.Read<T>().KeepFor(TimeSpan.FromDays(14))`.

- `static KeepFor<T>(this Levee.Result<T> result, System.TimeSpan time) -> Levee.Http.Kept<T>`

**`Levee.Http.ProviderKey`**: Where a provider's own key goes on each send that reaches its vendor, read from the provider's key record (`[Settings("Section", KeyOf = typeof(TheProvider))]`) by the members it names: Levee reads them itself, from the values the record was bound with, as the send is handed to the wire, so no code of the app's runs with the key and a send Development answers itself never has it. Handed to `AddLeveeKey`.

- `static Basic<TKey>(System.Linq.Expressions.Expression<System.Func<TKey!, string?>!>! username, System.Linq.Expressions.Expression<System.Func<TKey!, string?>!>! password) -> Levee.Http.ProviderKey!`
- `static Bearer<TKey>(System.Linq.Expressions.Expression<System.Func<TKey!, string?>!>! token) -> Levee.Http.ProviderKey!`
- `static Header<TKey>(string! name, System.Linq.Expressions.Expression<System.Func<TKey!, string?>!>! value) -> Levee.Http.ProviderKey!`
- `static Headers<TKey>(params (string! Name, System.Linq.Expressions.Expression<System.Func<TKey!, string?>!>! Value)[]! parts) -> Levee.Http.ProviderKey!`
- `static Query<TKey>(string! name, System.Linq.Expressions.Expression<System.Func<TKey!, string?>!>! value) -> Levee.Http.ProviderKey!`

**`Levee.Http.ProviderOptions`**: A provider's timeouts and retries: how a deployment tunes its calls. What the vendor's contract says is its typed client's.

- `AttemptTimeout { get; set; } -> System.TimeSpan`: One attempt's time, to its answer's last byte.
- `MaxAnswerBytes { get; set; } -> long`: The most of an answer's body Levee reads, from 1 KiB to 256 MiB: past it, the send is `LeveeErrors.ProviderUnexpectedResponse`, never read whole, never tried again.
- `MaxRequestBytes { get; set; } -> long`: The most of a document's body (`ProviderContent`) Levee sends, as written (a multipart's parts, headers and framing included), from 1 KiB to 256 MiB: it's kept whole, so every attempt sends the same bytes, never streamed. Past it, the send is `LeveeErrors.ProviderRequestTooLarge`, nothing recorded or sent.
- `MaxStreamBytes { get; set; } -> long`: The most of a streamed answer read, from 1 KiB to 1 GiB, in place of `ProviderOptions.MaxAnswerBytes`: past it, the stream is `LeveeErrors.ProviderUnexpectedResponse`.
- `ProviderOptions() -> void`
- `Retries { get; set; } -> int`: How many times an action is sent again within its call after a transient failure that names no wait: every action, since each is harmless to repeat by what it does (`Acts`), a keyed one with its one key; a billed one (`ProviderActionAttribute.Billed`) only after an attempt that failed before the wire.
- `RetryDelay { get; set; } -> System.TimeSpan`: The wait before the first retry, doubled for each one after it, with jitter.
- `StreamIdleTimeout { get; set; } -> System.TimeSpan`: The longest a streamed answer goes, once its first bytes are read, with nothing reaching its reader: a vendor gone quiet, or a reader that let go. Past it, the stream is `LeveeErrors.ProviderUnavailable`.
- `TotalTimeout { get; set; } -> System.TimeSpan`: A call's whole time, every attempt and the waits between them included, to its answer's last byte.
- `UnscopedKeys { get; set; } -> bool`: Whether a keyed action's key goes to the vendor as the send id itself, as before 0.11.0, rather than made of it and its scope. For the deploy that upgrades alone: a send made before it and sent again after would otherwise carry a new key, a new act at the vendor. Set off once nothing sent under the send id can be sent again (docs/providers.md).

**`Levee.Http.ProviderPart`**: One part of a multipart body (`ProviderContent.Related`, `ProviderContent.FormData`): one of the vendor's records as the provider's wire writes it (`ProviderPart.Json`), or a document's bytes (`ProviderPart.Bytes`).

- `static Bytes(string! mediaType, byte[]! bytes) -> Levee.Http.ProviderPart!`: A document's bytes under `mediaType`, copied as it's made. A document that's JSON is sent as it is here, beside its metadata.
- `static Json<TRecord>(TRecord record) -> Levee.Http.ProviderPart!`
- `Named(string! name, string? fileName = null) -> Levee.Http.ProviderPart!`: The part as a form's field (`ProviderContent.FormData`): its name, and a file's name where it's an upload.

**`Levee.Http.ProviderReply`**: A vendor's answer, handed to its action to read: whatever Levee doesn't answer itself (a rate limit, a refusal for now, a 5xx). Its body is read into one of the vendor's records, never as text, so the record is what the vendor is held to; a document that's no record (a PDF, an image) is read as its bytes, held to its media type.

- `Answer<T>(string? nulls = null) -> Levee.Result<T>`
- `Bytes(string! expectedMediaType) -> Levee.Result<byte[]!>`: The body as the vendor sent it, a document or an image that's no record, held to `expectedMediaType` (a bare `type/subtype`, `application/pdf`): an answer of another media type, or none, is `LeveeErrors.ProviderUnexpectedResponse`. Read whole within `ProviderOptions.MaxAnswerBytes`, only by an `Acts.Reads` action sent whole: read by another, it's `LeveeErrors.ProviderUnexpectedResponse` with its fix, the action's own misuse. An `expectedMediaType` that isn't one type and subtype (a wildcard, a parameter) is thrown. A JSON body the app reads is one of the vendor's records, `ProviderReply.Read`; bytes are for one it keeps as sent.
- `CredentialRefused(string? why = null) -> Levee.Error!`: The vendor refused the credential the call was sent with (a 401 for a key it doesn't know, a 403 for a client it disabled, as its documentation says): `LeveeErrors.ProviderCredentialRefused`, never transient, the call's span and its billed send's record saying so. Where the request's credential is had by an exchange (`ProviderRequest.WithCredential`), it's had again and the request sent once more, which this read then reads.
- `Events<TEvent>() -> Levee.Result<Levee.Http.ProviderStream<TEvent>!>`
- `Events<TEvent>(System.Func<Levee.Http.ProviderEvent!, Levee.Http.EventRead<TEvent>>! read, bool endsWithEvent = false) -> Levee.Result<Levee.Http.ProviderStream<TEvent>!>`
- `Header(string! name) -> string?`: The first value of a header the vendor sent (a `Location`, its request's id), or null.
- `Items<T>(string? nulls = null) -> Levee.Result<Levee.Http.ProviderStream<T>!>`
- `KeepFor<T>(T value, System.TimeSpan time) -> Levee.Http.Kept<T>`
- `Read<T>() -> Levee.Result<T>`
- `Status { get; } -> System.Net.HttpStatusCode`
- `Unexpected(string? why = null) -> Levee.Error!`: The answer isn't one the action reads (a status it doesn't expect, a record its values break): `LeveeErrors.ProviderUnexpectedResponse`, which repeating can't help.

**`Levee.Http.ProviderRequest`**: What an action sends: a method, a path under its provider's base address, a query, headers, a body that's one of the vendor's records, written by the provider's wire as JSON or as a form, or a document's bytes or parts (`ProviderContent`), for a keyed action the vendor's idempotency key, and the connection it's authenticated with, where the app has more than one.

- `static Delete(Levee.TenantEndpoint! endpoint) -> Levee.Http.ProviderRequest!`: A DELETE of a tenant's endpoint.
- `static Delete(Levee.TenantEndpoint! endpoint, Levee.Http.ProviderContent! content) -> Levee.Http.ProviderRequest!`: A DELETE carrying `content` to a tenant's endpoint, for one that requires a body on it.
- `static Delete(string! path) -> Levee.Http.ProviderRequest!`: A DELETE of `path`, relative to the provider's base address.
- `static Delete(string! path, Levee.Http.ProviderContent! content) -> Levee.Http.ProviderRequest!`: A DELETE carrying `content`, for a vendor whose API requires a body on one.
- `static Delete<TBody>(Levee.TenantEndpoint! endpoint, TBody body) -> Levee.Http.ProviderRequest!`
- `static Delete<TBody>(string! path, TBody body) -> Levee.Http.ProviderRequest!`
- `Fresh() -> Levee.Http.ProviderRequest!`: The same request asked of the vendor whatever's kept, where its action keeps its answer (`ProviderActionAttribute.Keeps`): this call skips the lookup, and an answer its read keeps replaces the one kept before, for every later call.
- `static Get(Levee.TenantEndpoint! endpoint) -> Levee.Http.ProviderRequest!`: A GET of a tenant's endpoint, the one on the connection the operation loaded: its URL whole, opened as it's sent, through a client registered with `AddLeveeEndpointProvider`.
- `static Get(string! path) -> Levee.Http.ProviderRequest!`: A GET of `path`, relative to the base address the provider was registered with.
- `static Patch(Levee.TenantEndpoint! endpoint, Levee.Http.ProviderContent! content) -> Levee.Http.ProviderRequest!`: A PATCH of `content` to a tenant's endpoint.
- `static Patch(string! path, Levee.Http.ProviderContent! content) -> Levee.Http.ProviderRequest!`: A PATCH of `content`, a document's bytes or a multipart body, to `path`.
- `static Patch<TBody>(Levee.TenantEndpoint! endpoint, TBody body) -> Levee.Http.ProviderRequest!`
- `static Patch<TBody>(string! path, TBody body) -> Levee.Http.ProviderRequest!`
- `static Post(Levee.TenantEndpoint! endpoint) -> Levee.Http.ProviderRequest!`: A POST with no body to a tenant's endpoint.
- `static Post(Levee.TenantEndpoint! endpoint, Levee.Http.ProviderContent! content) -> Levee.Http.ProviderRequest!`: A POST of `content`, a document's bytes or a multipart body, to a tenant's endpoint.
- `static Post(string! path) -> Levee.Http.ProviderRequest!`: A POST with no body to `path`, relative to the provider's base address.
- `static Post(string! path, Levee.Http.ProviderContent! content) -> Levee.Http.ProviderRequest!`: A POST of `content`, a document's bytes or a multipart body, to `path`.
- `static Post<TBody>(Levee.TenantEndpoint! endpoint, TBody body) -> Levee.Http.ProviderRequest!`
- `static Post<TBody>(string! path, TBody body) -> Levee.Http.ProviderRequest!`
- `static PostForm<TForm>(string! path, TForm form) -> Levee.Http.ProviderRequest!`
- `static Put(Levee.TenantEndpoint! endpoint, Levee.Http.ProviderContent! content) -> Levee.Http.ProviderRequest!`: A PUT of `content` to a tenant's endpoint.
- `static Put(string! path, Levee.Http.ProviderContent! content) -> Levee.Http.ProviderRequest!`: A PUT of `content`, a document's bytes or a multipart body, to `path`.
- `static Put<TBody>(Levee.TenantEndpoint! endpoint, TBody body) -> Levee.Http.ProviderRequest!`
- `static Put<TBody>(string! path, TBody body) -> Levee.Http.ProviderRequest!`
- `static Watch<TInput>(string! operation, TInput input) -> Levee.Http.ProviderRequest!`
- `WithCredential(Levee.Http.ProviderCredential! credential) -> Levee.Http.ProviderRequest!`: The same request authenticated by `credential`, chosen for this call (a tenant's own, the platform's): sent where the vendor reads it, held there to the last handler before the wire, never logged, and its connection named on a billed send's record, so the vendor's invoice for each credential is reconciled against the sends made with it. A request with none is authenticated the provider's own way, configured where it's registered.
- `WithCredential(Levee.Http.ProviderCredentialExchange! exchange) -> Levee.Http.ProviderRequest!`: The same request authenticated by what `exchange` has, the app's own exchange for the call's credential (a token per connection, its connections in its own database): had before the send, and when the action's read answers `ProviderReply.CredentialRefused`, had again and the request sent once more, the second recorded as a retry of the first. Each credential it has is held as `ProviderRequest.WithCredential` holds one.
- `WithHeader(string! name, string! value) -> Levee.Http.ProviderRequest!`: The same request with a header of the vendor's (a version, a request's id), never logged.
- `WithIdempotencyKey(string! key) -> Levee.Http.ProviderRequest!`: The same request sent under `key`, its send id: what makes every send of it one act at the vendor. For an `Acts.ByKey` action the vendor is sent a key Levee makes of the send id and the operation's scope under the installation's secret (the send id itself under `ProviderOptions.UnscopedKeys`), where the action names: its header, or its query parameter, which this adds; or its body's member, where the body carries the send id and Levee writes the key in its place. For an `Acts.Once` action, its marker's, sent nowhere. Taken from what the operation was asked (an order's id, the operation's own key), never made where it's sent: one made afresh is a new act each run. Well-formed text. The request it's called on is unchanged: send what it returns.
- `WithQuery(string! name, string! value) -> Levee.Http.ProviderRequest!`: The same request with `name`=`value` on its query, escaped.

**`Levee.Http.ProviderStream<TEvent>`**: A vendor's answer read as it arrives: its server-sent events, each read by its action as it comes, enumerated once. Its first bytes were read within the call's attempt, so a failure before them was retried; after them nothing is sent again, and a failure is thrown from the enumeration as `OperationFailedException` with Levee's code: the vendor broke off or went quiet past `ProviderOptions.StreamIdleTimeout` (`LeveeErrors.ProviderUnavailable`), the answer ran past `ProviderOptions.MaxStreamBytes` or sent an event its read refused (its read's error). The reader's cancellation is thrown. Its call ends once: at its last event, on a failure, or as it's let go of (an enumeration stopped early, the stream disposed, or nothing read for its idle timeout).

- `DisposeAsync() -> System.Threading.Tasks.ValueTask`: Lets go of the answer: its call ends as its content ended, or let go of, if nothing ended it before.
- `GetAsyncEnumerator(System.Threading.CancellationToken cancellationToken = default(System.Threading.CancellationToken)) -> System.Collections.Generic.IAsyncEnumerator<TEvent>!`

**`Levee.Http.SentPart`**: One part of a multipart body as it was sent (`ProviderContent.Related`, `ProviderContent.FormData`), read back by what the vendor would see: a stand-in's request, a faked wire's send.

- `Bytes { get; } -> System.ReadOnlyMemory<byte>`: Its bytes, as sent.
- `ContentType { get; } -> string!`: Its `Content-Type`, as sent.
- `FileName { get; } -> string?`: A form's upload's file name, or null.
- `Name { get; } -> string?`: A form's field name, or null for a part known by its place.
- `Read<T>() -> T!`

**`Levee.Http.StandInAnswer`**: A stand-in's answer as the wire carries it: a status and a body the action's own read takes, for an action whose answer Levee can't type from its send (its own read, an SDK's request, a stream).

- `static Body(System.Net.HttpStatusCode status, string! contentType, byte[]! body) -> Levee.Http.StandInAnswer!`: A body as the vendor writes it (an SDK's XML, say), under its media type.
- `static Empty(System.Net.HttpStatusCode status) -> Levee.Http.StandInAnswer!`: `status` with no body.
- `static Events(params string![]! frames) -> Levee.Http.StandInAnswer!`: A 200 of server-sent events, each a frame (`event: done\ndata: {}`, or a bare JSON data line), in order, then the stream's end.
- `static Json<TRecord>(System.Net.HttpStatusCode status, TRecord record) -> Levee.Http.StandInAnswer!`
- `static implicit operator Levee.Http.StandInAnswer!(Levee.Http.VendorFailure! failure) -> Levee.Http.StandInAnswer!`

**`Levee.Http.StandInAnswer<T>`**: A stand-in's answer to an action whose answer Levee reads as `T` (a vendor's `SendAsync<T>(request, ct)`, another Levee platform's `reply.Answer<T>()`): a value, sent as the 200 the action reads (a vendor's `Unit` with no body), or a vendor's failure. A value its conversion can't take (a list typed as its interface, a platform's null) is `StandInAnswer.Success`'s.

- `static Success(T value) -> Levee.Http.StandInAnswer<T>!`: `value` as the answer, null included where the platform's contract takes one: `StandInAnswer<InvoicesView?>.Success(null)`. A member that answers `null` itself answers nothing.
- `static implicit operator Levee.Http.StandInAnswer!(Levee.Http.StandInAnswer<T>! answer) -> Levee.Http.StandInAnswer!`
- `static implicit operator Levee.Http.StandInAnswer<T>!(Levee.Http.VendorFailure! failure) -> Levee.Http.StandInAnswer<T>!`
- `static implicit operator Levee.Http.StandInAnswer<T>!(T value) -> Levee.Http.StandInAnswer<T>!`

**`Levee.Http.StandInAttribute`**: On the class that answers for `StandInAttribute.Provider`'s vendor in Development: it implements the interface Levee generates beside the provider (`I<YourApi>StandIn`), one member per action but a delivery (`DeliversAttribute`, captured instead), so an action without an answer doesn't build. Each answer goes back through the provider's pipeline as the vendor's would. Registered by its project's generated registration; named by `StandInAttribute.Scenario`, an alternative a run chooses (`dotnet levee dev --scenario <provider>=<name>`).

- `Provider { get; } -> System.Type!`
- `Scenario { get; set; } -> string?`: The scenario it answers as, chosen per run; unset, the provider's stand-in every run uses unless one is chosen.
- `StandInAttribute(System.Type! provider) -> void`

**`Levee.Http.StandInItems<T>`**: A stand-in's answer to another Levee platform's subscription (`reply.Items<T>()`): its items, then its end or the failure it ended with, written as the platform writes them; or its refusal before it opened (`Vendor.Refuses(error)`).

- `static Of(params T[]! items) -> Levee.Http.StandInItems<T>!`: `items`, in order, then the subscription's end.
- `ThenFails(Levee.Error! error) -> Levee.Http.StandInItems<T>!`: The same items, then `error` as the platform would end with it, in place of its end.
- `static implicit operator Levee.Http.StandInAnswer!(Levee.Http.StandInItems<T>! items) -> Levee.Http.StandInAnswer!`
- `static implicit operator Levee.Http.StandInItems<T>!(Levee.Http.VendorFailure! failure) -> Levee.Http.StandInItems<T>!`

**`Levee.Http.StandInRegistry`**: Generated: a project's stand-ins, registered by its generated registration. Never called by hand (LEVEE020).

- `static Add<TClient>(Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Type! standIn, string? scenario, System.Func<object!, string!, Levee.Http.StandInRequest!, Levee.Http.StandInAnswer?>! answer) -> void`
- `static WatchInput<TInput>(Levee.Http.StandInRequest! request) -> TInput`

**`Levee.Http.StandInRequest`**: What a stand-in is asked: the request its action sent, as it reached the wire, its credentials left out (no header is shown, and a credential's place in the path reads `{credential}`).

- `Attempt { get; } -> int`: Which attempt of the call this is, from 1: a retry asks again.
- `Body<T>() -> T`
- `Bytes { get; } -> System.ReadOnlyMemory<byte>`: The body's bytes as it sent them (a document's, `ProviderContent.Bytes`), or empty for none.
- `ContentType { get; } -> string?`: The `Content-Type` its body was sent under, or null for none.
- `Method { get; } -> System.Net.Http.HttpMethod!`: The HTTP method it was sent with: `HttpMethod.Delete` for a `ProviderRequest.Delete`.
- `Parts { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Http.SentPart!>!`: A multipart body's parts as it sent them, in order (`ProviderContent.Related`, `FormData`); empty for any other body.
- `Path { get; } -> string!`: The path under the provider's base address, as the action wrote it (escaped), without its query.
- `Query(string! name) -> string?`: The query parameter's value, or null where it isn't sent; never a credential's.
- `Scenario { get; } -> string?`: The scenario the run chose, or null for the provider's stand-in.

**`Levee.Http.TokenEndpointAuthentication`**: How a client authenticates at a token endpoint (RFC 6749 §2.3.1).

- `Basic = 0 -> Levee.Http.TokenEndpointAuthentication`: HTTP Basic, the client id and secret as its user and password (`client_secret_basic`).
- `Body = 1 -> Levee.Http.TokenEndpointAuthentication`: The client id and secret as fields of the form (`client_secret_post`).

**`Levee.Http.Vendor`**: The vendor's failures a stand-in answers with, each what the wire would carry, so the action's own read takes it.

- `static BadAnswer() -> Levee.Http.VendorFailure!`: A 200 whose body isn't what the action reads: the vendor's answer unexpected.
- `static Down() -> Levee.Http.VendorFailure!`: A 503 naming no wait: tried again within the call, then the vendor unavailable.
- `static NotFound() -> Levee.Http.VendorFailure!`: A 404: the action's read says what none means.
- `static RateLimited(System.TimeSpan? retryAfter = null) -> Levee.Http.VendorFailure!`: A 429, naming its wait when `retryAfter` is given: the caller's to keep.
- `static Recorded() -> Levee.Http.VendorFailure!`: What `dotnet levee dev --record <provider>` saved for this request, replayed; nothing saved is refused, saying how to record it.
- `static Refuses(Levee.Error! error) -> Levee.Http.VendorFailure!`: Another Levee platform's refusal (`ProviderAttribute.Platform`), as it would answer `error`: `Vendor.Refuses(Error.NotFound(BillingErrors.CustomerUnknown, "No such customer."))`.
- `static Refuses(System.Net.HttpStatusCode status) -> Levee.Http.VendorFailure!`: The vendor's refusal: `status`, with no body.
- `static Refuses<TRecord>(System.Net.HttpStatusCode status, TRecord record) -> Levee.Http.VendorFailure!`
- `static Timeout() -> Levee.Http.VendorFailure!`: No answer: the attempt's timeout ends it, and the provider's retries try again.

**`Levee.Http.VendorFailure`**: A vendor's failure as a stand-in answers it (`Vendor`): sent back through the pipeline as the vendor's would be.

## Levee.Mcp

**`Levee.Mcp.LeveeMcpBuilderExtensions`**

- `static WithLeveeOperations(this Microsoft.Extensions.DependencyInjection.IMcpServerBuilder! builder, System.Action<Levee.Mcp.LeveeMcpOptions!>! configure) -> Microsoft.Extensions.DependencyInjection.IMcpServerBuilder!`: As the other overload, with bound inputs, rendered results or a remote catalog (`LeveeMcpOptions`).
- `static WithLeveeOperations(this Microsoft.Extensions.DependencyInjection.IMcpServerBuilder! builder, System.Func<ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams!>!, System.Threading.Tasks.ValueTask<Levee.Principal?>>! principal, System.Func<Levee.OperationDescriptor!, bool>? include = null) -> Microsoft.Extensions.DependencyInjection.IMcpServerBuilder!`: A tool for every operation a client may call (not internal, answering once), through the dispatcher's client path: authorized, scoped and audited like any call; listed to each caller as the access policy and the admissions list it (`IAccessPolicy.ListsAsync`, `IAdmission.ListsAsync`). A tool's name is its operation's with each dot an underscore (`notes.create` is `notes_create`); two operations that would share one fail at startup.

**`Levee.Mcp.LeveeMcpOptions`**: How the catalog is projected as MCP tools.

- `Bind { get; set; } -> System.Func<ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams!>!, Levee.OperationDescriptor!, System.Threading.Tasks.ValueTask<System.Collections.Generic.IReadOnlyDictionary<string!, System.Text.Json.JsonElement>!>>?`: The values of `LeveeMcpOptions.BoundInputs` for a call: asynchronous, so it can look them up itself rather than rely on `LeveeMcpOptions.Principal` having run first.
- `BoundInputs { get; set; } -> System.Collections.Generic.IReadOnlyCollection<string!>!`: Inputs the server supplies rather than the model (a turn's id), by their name on the wire: taken out of every tool's schema, and filled from `LeveeMcpOptions.Bind` on each call, over anything the model sent.
- `Catalog { get; set; } -> Levee.OperationCatalog?`: The catalog to project, when the process has none of its own (a remote server: a Contracts project's `LeveeCatalog`).
- `Include { get; set; } -> System.Func<Levee.OperationDescriptor!, bool>?`: Narrows the tools further, by an operation's metadata, say.
- `LeveeMcpOptions() -> void`
- `List { get; set; } -> System.Func<ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams!>!, System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<System.Text.Json.JsonElement>>!>?`: How a `tools/list` asks the app what its caller is shown, required with `LeveeMcpOptions.Send`: the app's `GET /ops` answer, over the same wire, for the same request a call's `LeveeMcpOptions.Send` is handed (with no `RequestContext.Params`). The tools it doesn't name are left out; its failure fails the listing.
- `Principal { get; set; } -> System.Func<ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams!>!, System.Threading.Tasks.ValueTask<Levee.Principal?>>?`: Who a call runs as, in-process (the request's user, a turn's agent), or null for no one. Required unless `LeveeMcpOptions.Send` is set. It's who a `tools/list` is for too, asked with that request and no `RequestContext.Params`, and listed as `GET /ops` lists them: what the access policy and the admissions list (`IAccessPolicy.ListsAsync`), within their credential's access words.
- `Render { get; set; } -> System.Func<Levee.OperationDescriptor!, System.Text.Json.JsonElement, System.Collections.Generic.IList<ModelContextProtocol.Protocol.ContentBlock!>?>?`: A result as content other than its JSON (an image the model should see), or null for the JSON.
- `Send { get; set; } -> System.Func<ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams!>!, string!, System.Text.Json.JsonElement, System.Threading.CancellationToken, System.Threading.Tasks.Task<Levee.Result<System.Text.Json.JsonElement>>!>?`: How a call is sent when this process has no dispatcher: to the app over the wire (its `/ops`), for an MCP server that runs beside the client. The default sends in-process through the `Dispatcher`'s client path. Such a server projects no operation a module of Levee's own contributes for staff alone: those are the Host's own MCP server's, in-process, where the staff it serves are judged.

## Levee.Oxbow

**`Levee.Oxbow.LeveeJobsSchema`**: Oxbow's side of Levee's schema, as `LeveeSchema` gives Levee's own: Oxbow's tables, what holds the app's role to enqueuing on them, and the two roles' grants, for the owner's migrations or a Tool to run. The one definition `dotnet levee db` prints, so an app's Tool runs this rather than a copy of what the tool once printed, which a Levee upgrade wouldn't refresh.

- `static Create(string! schema = "public") -> string!`: Oxbow's tables, Levee's guard on them, and the job table named for processes' keys: run by the owner after `LeveeSchema.Create(schema)`, in the same migration, as `dotnet levee db schema --jobs` prints both. Safe to run again, as `LeveeSchema.Create` is: each of Oxbow's migrations runs only where the version Oxbow records is below it, so tables already installed are kept, and older ones are migrated to this release's version.
- `static Grants(string! app, string! jobs, string! schema = "public") -> string!`: What `app`, the runtime role, may do on the queue (enqueue, and see only what its own transaction enqueued) and what `jobs`, the role that works it, may: run right after `LeveeSchema.Grants(app, schema)`, which resets the app's role and would revoke these, in the same transaction.
- `static Upgrade(string! schema = "public") -> string!`: Levee's guard on Oxbow's tables, and the job table named for processes' keys, brought up to this release: safe to run again, after `LeveeSchema.Upgrade(schema)` and before the grants. Oxbow's own tables move by Oxbow's migrations (`OxbowSchema.GetMigrations`), run before this.

**`Levee.Oxbow.LeveeOxbowServiceCollectionExtensions`**

- `static AddLeveeJobs(this Microsoft.Extensions.DependencyInjection.IOxbowBuilder! oxbow, bool sealSecrets = false) -> Microsoft.Extensions.DependencyInjection.IOxbowBuilder!`: `IJobs`: an operation enqueued as a job, authorized as its caller, run later through the pipeline for them. With `sealSecrets`, an operation with `SecretAttribute` inputs may be enqueued too, its whole input encrypted at rest by Oxbow's args encryption (`AddArgsEncryption`, Oxbow.DataProtection), which the app registers with a key ring every node shares and a `UniqueKeySecret` (a unique job's key is a keyed hash of its sealed input; every process is sealed then, so a process started `Unique` is keyed by it), both checked as the Host starts. Without it, such an operation is refused.
- `static AddLeveeOxbow(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Func<System.IServiceProvider!, Npgsql.NpgsqlDataSource!>? jobs, System.Action<Oxbow.OxbowOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IOxbowBuilder!`: Oxbow, enlisted in Levee's unit of work: every insert through Levee's `IJobs` joins the current operation's transaction, as the app's role, so a job commits or rolls back with the data it belongs to, and an insert outside an operation is refused. The app's role only enqueues, and sees only what its own transaction enqueued; Oxbow works the queue as the jobs role, on `jobs`. `LeveeOxbowServiceCollectionExtensions.AddLeveeJobs` adds operations as jobs.

## Levee.Pages

**`Levee.Web.ConsentFormState`**: The page whose form begins a consent at a vendor: the form, its token for the session the begin acts for; or, where the browser came here from another site and its one same-site step didn't hold, a link to take it.

- `Connect { get; } -> Levee.Web.PostTarget?`: The form that begins it, `<PostForm To="@State.Connect"><button>Connect</button></PostForm>`; null where `ConsentFormState.Continue` is the way on.
- `Continue { get; } -> string?`: The page's same-site step, for the person to take (a link, never followed by itself: a browser that keeps no cookie would follow it forever); null where `ConsentFormState.Connect` is the form.

**`Levee.Web.ConsentRefusal`**: Why a consent's begin or callback refused the browser.

- `FormExpired = 1 -> Levee.Web.ConsentRefusal`: The begin's form no longer holds (rendered before a sign-in, or for someone else), 400: the page again renders one that does.
- `NotBegun = 2 -> Levee.Web.ConsentRefusal`: The app's begin operation refused it, with its own status.
- `NotFinished = 4 -> Levee.Web.ConsentRefusal`: The app's finish operation refused it, with its own status.
- `NotThisBrowsers = 3 -> Levee.Web.ConsentRefusal`: The vendor sent back a browser that began no such consent, or whose consent ended or was begun again since, 400: begin again.
- `SignInRequired = 0 -> Levee.Web.ConsentRefusal`: No one is signed in for the consent to act for, 401: they sign in, and begin again.

**`Levee.Web.ConsentRefusedState`**: A consent that refused the browser, and the way back from it: a page of links alone.

- `Back { get; } -> string!`: Where the browser goes on from here: the return the app gave the consent's begin (its query and fragment as given, so a return carries nothing the page mayn't show), held beneath its mount as the way back from a finished consent is; else the mount's root, as where the browser began no such consent.
- `Reason { get; } -> string?`: In Development alone, the code and message of the operation's refusal (`scope.member: …`), so the person building the app sees why without the log; null in any other environment, and where no operation refused.
- `Refusal { get; } -> Levee.Web.ConsentRefusal`: Why it refused.
- `Retryable { get; } -> bool`: A callback whose finish the key ring or the store didn't answer just now: the same address again in a moment (a reload) finishes it where nothing was spent, and where its code was spent already answers that it begins again. Otherwise `ConsentRefusedState.Back` begins again.
- `TraceId { get; } -> string!`: The request's trace id, as the log has it.

**`Levee.Web.LeveePage<TState>`**: A page of the app's that Levee answers with: `@inherits LeveePage<SignOutState>`, in the app's own layout, saying what `LeveePage.State` holds.

- `LeveePage() -> void`
- `State { get; set; } -> TState!`: What the page says, and where its forms and links go.

**`Levee.Web.PostForm`**: A form posting to one of Levee's (`PostForm.To`): its action and what it carries are Levee's, everything inside it and its other attributes the app's. `<PostForm To="@State.SignOut" class="..."><button>Sign out</button></PostForm>`.

- `AdditionalAttributes { get; set; } -> System.Collections.Generic.IReadOnlyDictionary<string!, object!>?`: The element's other attributes (`class`); never its method, its action or one Levee's script reads, which are Levee's.
- `ChildContent { get; set; } -> Microsoft.AspNetCore.Components.RenderFragment?`: The form's own content: its fields and its button.
- `PostForm() -> void`
- `To { get; set; } -> Levee.Web.PostTarget!`: Where it posts, as a page's state gives it.

**`Levee.Web.PostTarget`**: Where one of Levee's forms posts, with what it carries (its antiforgery token, the fields its handler reads back): `PostForm` renders it.

## Levee.S3

**`Levee.S3.S3EventDrain`**: Levee's drain for object storage: each batch one JSON Lines object at `{prefix}{source}/{EventBatch.Id}.jsonl` (`committed` or `observed`), its lines as `JsonLinesEventDrain` writes them. Keyed by the batch, so a retry overwrites the object with the same events or more rather than adding another; a PUT that fails throws, so the batch is delivered again. A store that speaks S3's API (R2, MinIO) is reached through the client's own `ServiceURL` and `ForcePathStyle`.

- `DeliverAsync(Levee.EventBatch! batch, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`
- `S3EventDrain(Amazon.S3.IAmazonS3! s3, string! bucket, string! prefix = "events/") -> void`

## Levee.Testing

**`Levee.Testing.AccessRequests`**: What the dispatcher asks an app's `IAccessPolicy`, for the policy's own tests: the policy is the app's, so no rule of Levee's can know what it grants, and its tests are what fail when a grant widens.

- `static For(string! access, Levee.Principal! principal, Levee.WorkScope! scope) -> Levee.AccessRequest!`: A request for an operation declaring `access`, sent by `principal` in `scope`: a tenant's (`new WorkScope("acme", ReadOnly: true)`), every tenant's (`new WorkScope(null, ReadOnly: true)`), no one's (`new WorkScope(null, ReadOnly: true) { Unscoped = true }`) or, for a caller held to a parent, its parent's level (`new WorkScope(null, ReadOnly: true) { Parent = "org-1" }`). A read-only scope is a read's, any other a write's.
- `static For(string! access, Levee.Principal! principal, Levee.WorkScope! scope, Levee.Join joins) -> Levee.AccessRequest!`: As `AccessRequests.For`, for a write that makes its caller a member as it opens (`joins`): its caller's roles there are the ones it joins with, so none of theirs is checked.

**`Levee.Testing.AdapterOperation`**: An operation's handler, as a test of an adapter alone runs one: what an adapter's keyed or state-changing vendor actions are sent from in production (an `Effects.External` operation's handler), so its test sends them over a `VendorWire` as production does, its key held as there and on each `VendorSend`. Levee.Testing is a test's alone (LEVEE002), so nothing that ships runs code this way.

- `static Enter(Levee.Effects effects = Levee.Effects.Write | Levee.Effects.External) -> System.IDisposable!`: Runs what follows, until disposed, as the handler of an operation declaring `effects`, sent by the system in no tenant's scope: a billed send is recorded under it by `AddLeveeBilledSendRecorder`'s recorder.
- `const Name = "adapter.test" -> string!`: The operation the adapter's test runs as, by its name in a billed send's record.

**`Levee.Testing.BilledSendRecorder`**: The billed vendor sends a test made, recorded in memory where the app records them in its database: what a test of an adapter alone, outside any operation, asserts instead of a database. A send from an operation's handler is recorded under that operation and its caller, one from a process's long step under the process and its caller; one from outside both, under `(none)`.

- `Sends { get; } -> System.Collections.Generic.IReadOnlyList<Levee.BilledSend!>!`: Every send recorded, oldest first, each with its outcome once it ended.

**`Levee.Testing.BilledSendRecorderServiceCollectionExtensions`**

- `static AddLeveeBilledSendRecorder(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.BilledSendRecorder!`: Records the billed vendor sends of what `services` composes in memory, in place of the database's record, and returns the recorder to assert: for a test of an adapter alone, whose billed sends are otherwise refused outside any operation's handler.

**`Levee.Testing.EndpointResolver`**: What a tenant's endpoint's host resolves to, as a test says, in place of DNS: each connection asks it, as each does in production, so a test can show an endpoint refused for the address it resolves to now (a private one, the cloud's metadata), whatever it resolved to when it was saved. A host it hasn't been told is thrown, never looked up.

- `Lookups(string! host) -> int`: How many times `host` was resolved: once per connection made to it.
- `Resolves(string! host, params string![]! addresses) -> Levee.Testing.EndpointResolver!`: `host`'s next lookup answers `addresses`; told again, the lookup after that answers the next, and the last answer told repeats: `Resolves(host, "203.0.113.7").Resolves(host, "10.0.0.7")` is a host that rebinds to a private address after its first connection.

**`Levee.Testing.EndpointResolverServiceCollectionExtensions`**

- `static AddLeveeEndpointResolver(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.EndpointResolver!`: Resolves tenants' endpoints' hosts as the test says (`EndpointResolver.Resolves`), for production's own transport and for a faked wire (`AddLeveeVendorWire`), which vets each send's destination as production's connection would.

**`Levee.Testing.GrantStoreFault`**: One fault set on the grant store: how many calls it failed, and, disposed, it fails no more.

- `Dispose() -> void`
- `Failed { get; } -> int`: How many calls it failed.

**`Levee.Testing.GrantStoreFaults`**: The grant store failing on demand, as a store that doesn't answer does, for the sends of one scope: what a test of a tool's unavailable path sets, in a Host every test shares, each on a tenant of its own. A send failed here answers what production's would (`store.unavailable`, the store's and never the vendor's, its handler's own mapping after it), and nothing reaches the vendor's wire.

- `Fail(string! scope, Levee.Testing.GrantStoreStep? step = null) -> Levee.Testing.GrantStoreFault!`: Every call a send in `scope` makes of the store (at `step`, or any) fails, until the fault is disposed.
- `FailNext(string! scope, Levee.Testing.GrantStoreStep? step = null) -> Levee.Testing.GrantStoreFault!`: The next call a send in `scope` (a partition's key; a send in no one's scope isn't one) makes of the store (at `step`, or any) fails, once.

**`Levee.Testing.GrantStoreFaultsServiceCollectionExtensions`**

- `static AddLeveeGrantStoreFaults(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.GrantStoreFaults!`: The grant store's faults, set by a test on the sends of its own scope; none is set until a test sets one. The store itself, and every check of it as the Host starts, is the one the Host composes.

**`Levee.Testing.GrantStoreStep`**: Where a send asks the grant store, to fail it there: whether its token may be sent, or the token's handoff to the wire.

- `Decision = 0 -> Levee.Testing.GrantStoreStep`: Whether a grant's token may be sent now (or what a consent waiting holds, or which consent stands).
- `Handoff = 1 -> Levee.Testing.GrantStoreStep`: A token handed to the wire, checked against the consent it was sent under (a refresh's too).

**`Levee.Testing.InboundCallers`**: The callers a webhook's delivery runs as, which in production Levee alone makes from the connection a route names: for a test that sends a delivery's operation through the dispatcher as its connection would, so what it declares is asserted on the send (LEVEE127) and the access policy's grant to the connection is what admits it.

- `static InScope(string! source, string! table, System.Guid connection, string! scope) -> Levee.ConnectionInScope!`: A delivery to a connection a scope owns, as `source`'s route resolves it: in that scope. Its `table` is the root's table as the database names it, schema first (`public.tenant_connections`), never the entity's name: with the source and the key it's the caller's subject, as Levee makes it.
- `static InScope(string! source, string! table, System.Guid connection, string! scope, string! holder) -> Levee.ConnectionInScope!`: A delivery to a connection whose row is held by `holder` in its scope (`EnableScopeHolderIsolation`): in that scope, as that holder. Its `table` is the root's table as `InboundCallers.InScope`'s is.
- `static UnderParent(string! source, string! table, System.Guid connection, string! parent) -> Levee.ConnectionUnderParent!`: A delivery to a connection a parent owns (an organization's): its writes run in partitions under that parent. Its `table` is the root's table as `InboundCallers.InScope`'s is.

**`Levee.Testing.InboundHoldEnd`**: How a hold a test drove ended.

- `Ended = 0 -> Levee.Testing.InboundHoldEnd`: Its term ended, or the test cancelled it: its claim released, and what it kept is processed on the Host's worker.
- `Failed = 3 -> Levee.Testing.InboundHoldEnd`: The adapter answered a failure or threw.
- `Held = 1 -> Levee.Testing.InboundHoldEnd`: Not taken: another holder holds the connection, or its root is gone or left out by `where`.
- `Superseded = 2 -> Levee.Testing.InboundHoldEnd`: Another holder took over, or its connection changed while it held it.

**`Levee.Testing.InboundPollEnd`**: How a poll a test drove ended.

- `Failed = 4 -> Levee.Testing.InboundPollEnd`: A failure that may pass: nothing kept, polled again from the same cursor.
- `Gone = 1 -> Levee.Testing.InboundPollEnd`: No root, or one the source's `where` leaves out: nothing to poll.
- `Held = 2 -> Levee.Testing.InboundPollEnd`: Another poll holds the connection, it's backing off after a refusal, or, for a child polled by its age, its age's step since its last kept poll hasn't passed, on the database's clock.
- `Kept = 0 -> Levee.Testing.InboundPollEnd`: Its page kept and its cursor advanced; what it kept is processed on the Host's worker.
- `Lapsed = 3 -> Levee.Testing.InboundPollEnd`: Its lease ran out while it read: nothing kept.
- `Lost = 6 -> Levee.Testing.InboundPollEnd`: Its lease, cursor or root changed while it read: nothing kept.
- `Refused = 5 -> Levee.Testing.InboundPollEnd`: Refused, or the poll threw: backed off.

**`Levee.Testing.JobBarrier`**: Holds a job's run at the point it's about to run (authorized, before its unit of work opens and before it sends anything), for one operation in one scope, until the test releases it: what a test of a state mid-flight (a reply queued, not yet sent) reads deterministically, where a timed wait would guess. Jobs of other operations or scopes run untouched.

- `Hold<TOperation>(string! scope) -> Levee.Testing.JobHold!`

**`Levee.Testing.JobBarrierServiceCollectionExtensions`**

- `static AddLeveeJobBarrier(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.JobBarrier!`: The barrier a test holds a job's run at, in the Host that works the queue; it holds nothing until a test says what.

**`Levee.Testing.JobHold`**: A job's run held at the barrier: reached once it waits there, released by the test, and released as it's disposed.

- `Dispose() -> void`
- `ReachedAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: Done once the job's run waits at the barrier: what the test asserts mid-flight after.
- `Release() -> void`: Lets the held run go on.

**`Levee.Testing.LeveeDevelopmentToken`**: A Development token, as a web's Development sign-in makes one, for a test that calls the Host over HTTP or MCP as a signed-in caller: `Authorization: Bearer` it, and the Host's `AddLeveeDevelopment()` makes each value a claim of its name, the first who signed in, so its principal is made by the same delegate production's token goes through. Outside a test, `dotnet levee token sub=ada` prints one.

- `static For(params (string! Claim, string! Value)[]! claims) -> string!`: A token carrying `claims`, each named as the app's identity provider names it (`("sub", "ada")`, `("tenant", "acme")`), in order: at least one, each named once, none blank.

**`Levee.Testing.LeveeEd25519Webhook`**: A delivery signed as a vendor that signs with Ed25519 signs it (Telnyx, Discord), for a test that posts to a Host's webhook route (`o.Webhook<TSource>` in `AddLeveeHost`) at the Host's own time: verified by `InboundSignatures.Ed25519` as production's is. .NET signs no Ed25519, and a vector kept from the vendor is outside the five-minute window minutes after it was signed. For a test's own key only: it isn't constant time.

- `static Delivery(string! path, byte[]! privateKey, string! body, string! signatureHeader, Levee.InboundSignatureText signatureText, string! timestampHeader, string! separator, System.DateTimeOffset? at = null) -> System.Net.Http.HttpRequestMessage!`: A POST of `body` (JSON) to `path`, signed with `privateKey` over `{timestamp}{separator}{body}`, as `InboundSignatures.Ed25519` verifies it with the same headers, encoding and separator, the timestamp in seconds as sent at `at` (now when null).
- `static PublicKey(byte[]! privateKey) -> byte[]!`: The public key (32 bytes) of `privateKey`, a 32-byte seed: what the connection is given, as the vendor publishes its own.

**`Levee.Testing.LeveeHostPlan`**: What the app's owner grants (`LeveeOwnerPlan`), read from its registration over the settings the Host a pipeline test runs reads: a `WebApplicationFactory<TEntry>`'s, which is the Host's own `WebApplication.CreateBuilder` in Development (its appsettings, its user secrets, the environment's variables, `ASPNETCORE_`-prefixed ones among them). So a drain the Host's settings select is the one the fixture's database grants: `LeveePostgresOptions.Plan`.

- `static Of<TEntry>(System.Action<Microsoft.Extensions.DependencyInjection.IServiceCollection!, Microsoft.Extensions.Configuration.IConfiguration!, Microsoft.Extensions.Hosting.IHostEnvironment!>! register) -> Levee.LeveeOwnerPlan!`

**`Levee.Testing.LeveePostgres`**: Postgres for pipeline tests as production has it. The dispatcher's guarantees (row-level security, the guard on the context, the audit) live in the database, so a test of the pipeline runs against one, not a fake.

- `App { get; } -> string!`: The app's connection string, as the role it runs as.
- `BilledSendsAsync(string! scope, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.BilledSend!>!>!`: The billed vendor sends recorded under `scope` (a tenant's key; `""` for an unscoped operation's), oldest first: what a pipeline test asserts of the sends its operations made, read as the app's role, held to that scope by row-level security as `IBilledSends` is in a handler, never as the owner past it. Read as a call holding no holder; a held call's are read by `LeveePostgres.BilledSendsHoldingAsync`.
- `BilledSendsHoldingAsync(string! scope, string! holder, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Levee.BilledSend!>!>!`: The billed vendor sends recorded under `scope` as a call holding `holder` reads them (`agent:42`; its `Holding`): that holder's own and those no holder's call made, never another holder's, oldest first, read as the app's role.
- `DisposeAsync() -> System.Threading.Tasks.ValueTask`: A shared start's database dropped, its server left to the run; a fixture's own container stopped.
- `Drain { get; } -> string?`: The drains' connection string, as `LeveePostgresOptions.DrainRole` or the first drain's role of `LeveePostgresOptions.Plan`; null without either.
- `ExecuteAsync(string! sql, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task!`: Runs `sql` as the owner.
- `Jobs { get; } -> string?`: With `LeveePostgresOptions.Jobs`, the jobs role's connection string, the login `AddLeveeOxbow`'s data source connects as (`Postgres:Logins:jobs` in `LeveePostgres.Settings`); otherwise null.
- `Owner { get; } -> string!`: The owner's connection string: schema, seeds, and reading past row-level security. Every connection string here is verified TLS, as production's is: the container serves a certificate its own CA (`LeveePostgres.RootCertificate`) signed.
- `RootCertificate { get; } -> string!`: The path of the CA the container's certificate is signed by: each connection string's Root Certificate.
- `Settings { get; } -> System.Collections.Generic.IReadOnlyDictionary<string!, string?>!`: The settings `LeveeDataSource.Create` reads, for every login here: `Postgres:Host`, `Postgres:Port`, `Postgres:Database`, `Postgres:RootCertificate` and `Postgres:SslMode` (VerifyFull, in Development too), and `Postgres:Logins:<login>` for `owner`, `app`, and `jobs` and `drain` where there are those roles. A test sets them where its Host reads its configuration (`UseSetting`, an in-memory source), as a deployment's environment does.
- `static StartAsync(Levee.Testing.LeveePostgresOptions? options = null, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<Levee.Testing.LeveePostgres!>!`

**`Levee.Testing.LeveePostgresOptions`**: What `LeveePostgres.StartAsync` sets up, beyond Levee's own schema and grants.

- `CredentialLeads { get; init; } -> Levee.CredentialLeads?`: The app's credential leads, the declaration its Host composes with (`o.CredentialLeads(...)`), written after `LeveePostgresOptions.Modules` installs API access (`Levee.ApiAccess`) and before the grants, as the owner's Tool writes them. Null writes none: a Host that declares none composes no API access.
- `Database { get; init; } -> string!`: The database, by the name the app's own owner SQL uses for it (`grant connect on database app`).
- `DrainRole { get; init; } -> string?`: A drain's role granted by hand (`LeveeSchema.DrainGrants`), for a drain kept on a connection string of its own: its connection string is `LeveePostgres.Drain` and its login (`Postgres:Logins:drain`) is in `LeveePostgres.Settings`. Made with the other roles before `LeveePostgresOptions.Migrate`, so a migration may name it; granted after Levee's grants. Unset, there is none: a drain the app declares is made and granted from `LeveePostgresOptions.Plan`, never from the modules it composes. Ignored with `LeveePostgresOptions.Plan`.
- `Grants { get; init; } -> string?`: SQL the owner runs after Levee's grants: another package's (Oxbow's), or the app's own narrowing.
- `Image { get; init; } -> string!`: The image: the one `dotnet levee dev` runs, the app's `<LeveeDevPostgresImage>` as its Test project evaluates it (an extension's, `pgvector/pgvector:pg17`), else `postgres:17-alpine`. Postgres 16 or later.
- `Jobs { get; init; } -> bool`: For an app that registers `AddLeveeOxbow`: Oxbow's tables unless `LeveePostgresOptions.JobsSchema` is off, and the grants `dotnet levee db grants <role> --jobs-role <jobs_role>` prints: the app's role enqueues, and `LeveePostgresOptions.JobsRole`, a login of its own (`LeveePostgres.Jobs`), works the queue.
- `JobsRole { get; init; } -> string!`: With `LeveePostgresOptions.Jobs`, the role Oxbow's worker connects as: no superuser, owning nothing, reaching none of the app's tables.
- `JobsSchema { get; init; } -> bool`: With `LeveePostgresOptions.Jobs`, whether Oxbow's tables are run before `LeveePostgresOptions.Migrate`, as `dotnet levee db schema --jobs` prints them. Off when the app's own migrations or Tool install them, whichever installs Levee's.
- `LeveePostgresOptions() -> void`
- `LeveeSchema { get; init; } -> bool`: Whether Levee's schema is run before `LeveePostgresOptions.Migrate`, as `dotnet levee db schema` prints it. Off when the app's own migrations add it (`migrationBuilder.AddLeveeSchema()`), as they do in production; on, they still may, since it's made again harmlessly.
- `Migrate { get; init; } -> System.Func<string!, System.Threading.CancellationToken, System.Threading.Tasks.Task!>?`: The app's schema, run as the owner after Levee's: its migrations (`Database.MigrateAsync`), given the owner's connection string.
- `Modules { get; init; } -> System.Collections.Generic.IReadOnlyList<Levee.LeveeModule!>!`: The modules of Levee's own the app composes (`LeveeComposition.Modules`), installed after `LeveePostgresOptions.Sql` and before the grants, as the owner's deploy step installs them (`LeveeSchema.Modules`).
- `Plan { get; init; } -> Levee.LeveeOwnerPlan?`: What the app's owner grants, read from the registration its Hosts compose with (`LeveeOwnerPlan.Of(services)` after the Composition's `services.Add<YourApp>(configuration, environment)`): each drain's login made a role of that name and granted as the Tool grants it (`LeveeSchema.Drains`), in place of `LeveePostgresOptions.DrainRole`'s, its login in `LeveePostgres.Settings`; none where the app declares no drain.
- `Role { get; init; } -> string!`: The role the app connects as: no superuser, no bypassing row-level security, owning nothing.
- `Schema { get; init; } -> string!`: The schema Levee's objects are in, as production has them (`LeveeSchema.Create(schema)`): its grants follow.
- `Shared { get; init; } -> bool`: Whether the database is one of its own, named by Levee.Testing, on a server the run's other shared starts of the same `LeveePostgresOptions.Image` share, rather than on a container of the fixture's own: a container started once, not once a fixture. Roles are the server's, so what a start does to one (made, granted a role, its settings, and Levee's grants taking back what it held on any database but connecting) every database on that server sees: a fixture whose roles must be its own leaves it off. The database is made from `template1`, so an image that installs what the app needs only into its own database (`POSTGRES_DB`) leaves it off too. Owner SQL names the database as `current_database()`, and `LeveePostgresOptions.Database` is left as it is.
- `Sql { get; init; } -> string?`: SQL the owner runs after `LeveePostgresOptions.Migrate`: each table's isolation policy, seed rows.

**`Levee.Testing.LeveeRefusals`**: Levee's own failures as Levee makes them, for a test's fake (a port's, a drain's, a stream's) to hand back: each code of `LeveeErrors` with the kind it always fails as, and the dispatcher's bug answer, which no app's code can make. Levee.Testing alone, which nothing that ships references, so production code still can't forge what the dispatcher decides.

- `static Failed(Levee.Error! error) -> Levee.OperationFailedException!`: `error` thrown where no result carries it (a stream's end, a drain's delivery), as Levee throws one told from elsewhere.
- `static Internal(string? trace = null, bool repeats = false) -> Levee.Error!`: What a caller is answered for a bug: `ErrorKind.Internal`, its `trace` (a fresh one where none is given), transient unless the same call meets it every time (`repeats`).
- `static Of(string! code, string? message = null) -> Levee.Error!`: `code`, one of `LeveeErrors` an operation fails with, as the kind Levee always answers it as, so a fake never hands back a shape production doesn't. `LeveeErrors.Internal` is `LeveeRefusals.Internal`'s.

**`Levee.Testing.LeveeStandardWebhook`**: A delivery signed as a Standard Webhooks vendor signs it, for a test that posts to a Host's webhook route (`o.Webhook<TSource>` in `AddLeveeHost`): verified by `InboundSignatures.StandardWebhooks` as production's is, kept and processed as production's is.

- `static Delivery(string! path, byte[]! key, string! body, string? eventId = null, System.DateTimeOffset? at = null) -> System.Net.Http.HttpRequestMessage!`: A POST of `body` (JSON) to `path`, signed with `secret` as the vendor issued it (`whsec_`, then base64), the text the connection is given and `VendorSend.SignedWith` takes, under `eventId` (a new one when null), as sent at `at` (now when null).
- `static Delivery(string! path, string! secret, string! body, string? eventId = null, System.DateTimeOffset? at = null) -> System.Net.Http.HttpRequestMessage!`: A POST of `body` (JSON) to `path`, signed with `secret` as the vendor issued it (`whsec_`, then base64), the text the connection is given and `VendorSend.SignedWith` takes, under `eventId` (a new one when null), as sent at `at` (now when null).

**`Levee.Testing.LeveeWebSession`**: A web's signed-in session, for a test of a web whose sign-in is `AddLeveeSignIn`: a session whole in the web's own cookie (its name, its key ring, its chunks), holding an access token of the test's, which the web reads as it is with no provider and no session store. Sent as the request's `Cookie` header, the web's pages run as that caller, and every platform call carries it as the bearer. Only code holding the web's services makes one; a sign-in keeps its session in the store instead.

- `static CookieAsync(System.IServiceProvider! web, string! accessToken, params (string! Claim, string! Value)[]! claims) -> System.Threading.Tasks.Task<string!>!`: A `Cookie` header value signing a test's requests in to the web whose services are `web` (`WebApplicationFactory.Services`), as the identity provider would have: `claims` the identity token's (`("sub", "ada")`, `("levee_caller", "person")`, at least `sub`), `accessToken` the session's, good for an hour. It holds no refresh token, so it's the session's until the web's `Recheck` (five minutes by default), as long as a test runs.

**`Levee.Testing.ObservedEventCapture`**: Every observed product event the Host built (`usage`, `provider.attempt`, an operation's, a stream's), as Levee built it, whatever the app's drains take: what a test asserts attribution on without widening the app's own drain. One per Host, shared by every test on it, so a test reads its own tenant's (`ProductEvent.Scope`).

- `Events { get; } -> System.Collections.Generic.IReadOnlyList<Levee.ProductEvent!>!`: Every event captured, oldest first.
- `OfKind(string! kind) -> System.Collections.Generic.IReadOnlyList<Levee.ProductEvent!>!`: Those of `kind` (`usage`, `provider.attempt`, `operation`, ...), oldest first.
- `WaitForAsync(string! kind, System.Func<Levee.ProductEvent!, bool>! match, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.ProductEvent!>!`: The first event of `kind` that `match` takes, captured already or once it is: an observed event is published as its call ends, which a test's own await may not have waited for.

**`Levee.Testing.ObservedEventCaptureServiceCollectionExtensions`**

- `static AddLeveeObservedEvents(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.ObservedEventCapture!`: Captures every observed product event of the Host `services` composes, and returns the capture to assert; it holds nothing up and changes nothing a drain receives.

**`Levee.Testing.OnceMark`**: A once marker as the recorder holds it: its effect, its key, and its state (`pending`, `landed` or `unsent`).

- `Connection { get; init; } -> string?`
- `Effect { get; init; } -> string!`
- `Id { get; init; } -> System.Guid`
- `Key { get; init; } -> string!`
- `OnceMark(System.Guid Id, string! Effect, string! Key, string! State, string? Connection, string? Origin) -> void`
- `Origin { get; init; } -> string?`
- `State { get; init; } -> string!`

**`Levee.Testing.OnceRecorder`**: The once markers a test made, kept in memory where the app keeps them in its database: what a test of an adapter alone, inside `AdapterOperation.Enter`, sends an `Acts.Once` action against, and asserts. Claimed, handed over, reconciled and ended as the database's are, by the composition's `TimeProvider`.

- `Marks { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Testing.OnceMark!>!`: Every marker, oldest first, as it stands.

**`Levee.Testing.OnceRecorderServiceCollectionExtensions`**

- `static AddLeveeOnceRecorder(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.OnceRecorder!`: Keeps the once markers of what `services` composes in memory, in place of the database's, and returns the recorder to assert: for a test of an adapter alone, whose `Acts.Once` actions are sent inside `AdapterOperation.Enter`.

**`Levee.Testing.Outcomes`**: What a test asserts an operation answered, as the build reads it: a code asserted here on the result of the dispatcher's send counts for that operation's declared code (LEVEE127), where one compared by hand counts for nothing.

- `static Failed<T>(Levee.Result<T> result, Levee.ErrorKind kind, string! code) -> Levee.Error!`

**`Levee.Testing.RunningClock`**: The Host's clock for a test that moves it ahead: it runs at the system's pace, so a Worker's drains and queues, which wait on the same clock, keep running, and `RunningClock.Advance` or `RunningClock.AdvanceTo` moves it ahead, firing every timer and delay made through it that the skip passes, in the order they're due (those due together in the order they were set). A timer fires when real time or a skip reaches its due time, never before. `RunningClock.GetUtcNow` and `RunningClock.GetTimestamp` move together and never back.

- `Advance(System.TimeSpan by) -> void`: Moves the clock ahead `by`, firing every timer it passes, in due order, before it returns.
- `AdvanceTo(System.DateTimeOffset at) -> void`: Moves the clock ahead to `at`, firing every timer it passes, in due order, before it returns.
- `override CreateTimer(System.Threading.TimerCallback! callback, object? state, System.TimeSpan dueTime, System.TimeSpan period) -> System.Threading.ITimer!`
- `override GetTimestamp() -> long`
- `override GetUtcNow() -> System.DateTimeOffset`
- `override TimestampFrequency { get; } -> long`

**`Levee.Testing.RunningClockServiceCollectionExtensions`**

- `static AddLeveeRunningClock(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.RunningClock!`: The Host's `TimeProvider`, made a `RunningClock` a test moves ahead: composed where the fixture composes its test services, on the pipeline whose tests skip.

**`Levee.Testing.SignInCallers`**: The callers Levee's identity provider sends the app's sign-in operations as, which in production it alone makes: for a test that sends one through the dispatcher as the provider would, so the access policy's grant to it is what admits it.

- `static ParentClientAdmission(string! parent) -> Levee.ParentClientAdmitter!`: A parent's client's admission (`AdmitsParentClients`), held to `parent`.
- `static ParentNaming<TOperation>(string! parent) -> Levee.ParentNamer!`

**`Levee.Testing.TestOutputLogs`**: A Host's logs in the output of the test whose call wrote them. A pipeline test sees a failure as a client does, `internal` and a trace to quote, so the exception behind it is in the Host's logs alone: the scaffold's fixture adds this to the Host it composes, and a failing test's output holds them.

- `CreateLogger(string! categoryName) -> Microsoft.Extensions.Logging.ILogger!`
- `Dispose() -> void`
- `TestOutputLogs(System.Action<string!>! write) -> void`: Each line the Host logs, to `write`: the running test's output, as its framework names it (xunit's `line => TestContext.Current.TestOutputHelper?.WriteLine(line)`), and nowhere outside a test. Work the test didn't start (a job the Host's worker runs) has no test to write to.

**`Levee.Testing.VendorEvents`**: A streamed answer as a test writes it (`VendorWire.Streams`): its events in order, then how it stops. Each send it answers reads it afresh, so one queued `EveryTime()` streams the same events to each.

- `BreaksOff() -> Levee.Testing.VendorEvents!`: After its events, the connection breaks off, as a transport's does mid-answer.
- `Event<TRecord>(TRecord! record, string? name = null) -> Levee.Testing.VendorEvents!`
- `EventData(string! data, string? name = null) -> Levee.Testing.VendorEvents!`: An event whose data is `data` as it's written: the vendor's JSON as its documentation shows it, or a sentinel (`[DONE]`).
- `GoesIdle() -> Levee.Testing.VendorEvents!`: After its events, nothing more: neither an end nor a byte, until the reader lets go of it (its idle timeout).

**`Levee.Testing.VendorSend`**: One send the wire was handed, as it reached it. What arrived as its action sent it is read (its path, its query, its headers, its body); a value a handler of the provider's added, changed or appended to (its authentication, a credential chosen for the call) is only compared, so no assertion's message, and nothing this prints, holds a credential.

- `Action { get; } -> string!`: The action sent, as its `[ProviderAction("name")]` names it.
- `Attempt { get; } -> int`: The call's attempt it was, from 1: a retry is the same call's next.
- `Body { get; } -> string!`: The body as it was sent, or empty for none; a client-credentials exchange's with its client secret left out.
- `Bytes { get; } -> System.ReadOnlyMemory<byte>`: The body's bytes exactly as they were sent, what a signature covers: a signed send verified by hand, as its receiver does. A client-credentials exchange's are its form with the client secret left out, as `VendorSend.Body` is.
- `Carries(Levee.Http.ProviderCredential! credential) -> bool`: Whether it was sent with `credential`, where the vendor reads it: every header of one in several.
- `Carries(string! header, string! value) -> bool`: Whether it was sent with `header` of exactly `value`: an authentication's header compared, never printed.
- `Connection { get; } -> string?`: The connection of the credential chosen for the call (`WithCredential`), or null for the provider's own.
- `Header(string! name) -> string?`: A header as it arrived, when it's what its action set (`WithHeader`, its key, its send id, Levee's own `Accept` and `Content-Type`), or a signed send's `webhook-id`, `webhook-timestamp` and `webhook-signature` (`ProviderCredential.Signed`); null when it arrived without it. One a handler of the provider's added, changed or appended to is its authentication's, compared with `VendorSend.Carries` and never read.
- `Key { get; } -> string?`: The idempotency key the vendor read where its action sends it (a header, the query, a body's member): made of `VendorSend.SendId` and the operation's scope; null for an action that isn't keyed.
- `Method { get; } -> System.Net.Http.HttpMethod!`: The HTTP method it was sent with: `HttpMethod.Delete` for a `ProviderRequest.Delete`.
- `Operation { get; } -> string!`: The operation whose handler sent it (`AdapterOperation.Name` inside `AdapterOperation.Enter`), or `(none)`.
- `Parts { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Http.SentPart!>!`: A multipart body's parts as they arrived, in order (`ProviderContent.Related`, `FormData`), each its `Content-Type`, a form's name, and its bytes; empty for any other body.
- `Path { get; } -> string!`: The path under the provider's base address, as it arrived (escaped): `prices/941`; a credential sent in the path (`ProviderCredential.Path`) as its placeholder, `{credential}/info.json/941`, compared with `VendorSend.Carries`.
- `Query(string! name) -> string?`: A query value as it arrived, unescaped, when it's what its action put there (`WithQuery`); null when it arrived without it. One a handler added or changed, or a credential's, is compared, never read.
- `Read<T>() -> T!`
- `SendId { get; } -> string?`: The key the action was handed, `WithIdempotencyKey(...)` (its send id), or null for an action that isn't keyed.
- `SignedWith(string! secret) -> bool`: Whether it was signed as Standard Webhooks sign one under `secret` (`whsec_` and base64): one of its `webhook-signature`'s signatures is that secret's over its `webhook-id`, `webhook-timestamp` and the body as it was sent. Compared, never printed.

**`Levee.Testing.VendorSocket`**: A vendor's push socket, faked on this machine's loopback: the app's adapter connects to `VendorSocket.Url` as it would to the vendor (its own `ClientWebSocket`, its own framing and acknowledgements), and the test plays the vendor on each connection it opened (`VendorSocket.ConnectedAsync`). Started alone (`VendorSocket.StartAsync`), the Host's holders run as in production; registered (`services.AddLeveeVendorSocket()`), they're held for the test to drive (`VendorSocket.HoldAsync`).

- `ConnectedAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Testing.VendorSocketConnection!>!`: The next connection the adapter opens, or one it opened and the test hasn't taken yet, in the order they opened.
- `DisposeAsync() -> System.Threading.Tasks.ValueTask`
- `HoldAsync(string! source, System.Guid connection, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Testing.InboundHoldEnd>!`: One holder's term on `connection` of `source`, now, in the Host the socket is registered in: its claim taken, the adapter run as production runs it (its credential handed, the vendor connected), each envelope it accepts kept and processed on the Host's worker. Ends as the term does or as `ct` is cancelled, its claim released; so a test starts it, plays the vendor, then cancels it and awaits how it ended.
- `HoldsInBackground() -> Levee.Testing.VendorSocket!`: The Host's holders run on their own after all, its supervisor starting one for each connection as in production, for a fixture of its own whose tests play the vendor on whatever connects. Told during composition, where the schedule is made.
- `static StartAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Testing.VendorSocket!>!`: A fake vendor socket listening on loopback, apart from any Host: the Host's own supervisor starts its holders.
- `Url { get; } -> System.Uri!`: Where the adapter connects, `ws://127.0.0.1:<port>/`: what the vendor's handshake would answer, or its gateway's address.

**`Levee.Testing.VendorSocketConnection`**: One connection the adapter opened to a `VendorSocket`: the test plays the vendor on it.

- `CloseAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: The vendor ends the connection, as it does to refresh one: the adapter connects again.
- `Closed { get; } -> bool`: Whether the adapter or the test has closed it.
- `Header(string! name) -> string?`: A header the adapter's handshake sent (`Authorization`); null when it sent none.
- `Path { get; } -> string!`: The path and query the adapter connected to.
- `ReceiveAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<string?>!`: The next frame the adapter sent (an acknowledgement, an identify, a heartbeat), as text; null once it closed. A frame it never sends (an envelope it didn't acknowledge) is a wait that ends with `ct`.
- `SendAsync(System.ReadOnlyMemory<byte> bytes, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: A binary frame, as a vendor that compresses or encodes its frames sends one.
- `SendAsync(string! text, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task!`: A text frame, as the vendor sends one: an envelope, a hello, a request to reconnect.

**`Levee.Testing.VendorSocketServiceCollectionExtensions`**

- `static AddLeveeVendorSocket(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.VendorSocket!`: A fake vendor socket for this Host's held sources, listening on loopback, returned to play the vendor on: the Host's holders are held for the test to drive (`VendorSocket.HoldAsync`) unless told otherwise (`VendorSocket.HoldsInBackground`), so one never takes answers another test queued.
- `static AddLeveeVendorSocket(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, Levee.Testing.VendorSocket! socket) -> Levee.Testing.VendorSocket!`: `socket`, started before the Host was built so its `VendorSocket.Url` could be set as the adapter's setting, registered as `VendorSocketServiceCollectionExtensions.AddLeveeVendorSocket` registers one.

**`Levee.Testing.VendorWire`**: One provider's wire, faked: its primary handler, beneath everything production runs above it (the typed client, Levee's timeouts and retries, the provider's own handlers, the record's reading, the adapter's mapping). Each send it's handed takes the next answer the test queued, in order, and is kept to assert. A send with no answer left is thrown, never answered: an answer that repeated unasked would stand in for a send nobody meant (a retry the test didn't count, a billed action sent twice), and the test would pass on an answer queued for another. One that's to repeat says so, `VendorWire.EveryTime`.

- `Answers(System.Net.HttpStatusCode status, System.TimeSpan? retryAfter = null, System.Collections.Generic.IReadOnlyDictionary<string!, string!>? headers = null) -> Levee.Testing.VendorWire!`: The next send is answered `status` with no body (a 5xx, a 429, a 204), `retryAfter` as its `Retry-After` in seconds, and any other headers the vendor answers with.
- `Answers<TRecord>(System.Net.HttpStatusCode status, TRecord! record) -> Levee.Testing.VendorWire!`
- `AnswersBody(System.Net.HttpStatusCode status, string! contentType, byte[]! body) -> Levee.Testing.VendorWire!`: The next send is answered `status` with `body` under `contentType`: a document that's no record (a PDF, an image), which its action reads as bytes, as a stand-in's `StandInAnswer.Body` answers one. The array is the answer, read at each send: left unchanged while queued.
- `AnswersJson(System.Net.HttpStatusCode status, string! json, System.TimeSpan? retryAfter = null, System.Collections.Generic.IReadOnlyDictionary<string!, string!>? headers = null) -> Levee.Testing.VendorWire!`: The next send is answered `status` with `json` as it's written: the vendor's answer as its documentation shows it, for an adapter whose records the test can't name, or one its records wouldn't read.
- `EveryTime() -> Levee.Testing.VendorWire!`: The answer queued last answers every send after it too, however many attempts the provider's retries make: a vendor down for the whole call (`Answers(HttpStatusCode.ServiceUnavailable).EveryTime()`) without the test counting them. It's the last answer the wire gives, so nothing is queued after it.
- `PollAsync(string! source, System.Guid connection, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Testing.InboundPollEnd>!`: One poll of `connection` by `source`, now: its lease, the vendor's read as the connection (answered as this test queued it), and its page kept with its cursor. What it keeps is processed on the Host's worker as a webhook's delivery is, so the test waits for what that commits. A Host with a faked wire polls only when a test says so.
- `PollAsync(string! source, System.Guid connection, string? root, string? child, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Testing.InboundPollEnd>!`: One poll of `connection` of the root named `root` (null: the source's only root), whole or its `child` (null: whole), now, as the source's poll job runs it: `InboundPollEnd.Gone`, with no vendor read, for a root, connection or child that isn't one now.
- `PollsInBackground() -> Levee.Testing.VendorWire!`: This Host polls its sources on their schedule after all, each poll taking the next answer queued here, for a fixture of its own whose tests share the poll's answers (`EveryTime()` on its page). Told during composition, where the schedule is made.
- `Reset() -> void`: Drops every answer still queued, an `VendorWire.EveryTime` included, and what the wire was sent: called first by a test of a Host its collection shares, so an answer an earlier test queued and never had taken (it failed before its send) answers none of this test's sends, and `VendorWire.Sent` is this test's.
- `Sent { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Testing.VendorSend!>!`: Every send it was handed, oldest first: each attempt of each call, as it reached the wire.
- `Streams(System.Net.HttpStatusCode status, System.Action<Levee.Testing.VendorEvents!>! events) -> Levee.Testing.VendorWire!`: The next send is answered `status` with a stream of server-sent events (`text/event-stream`), as `events` writes them: each record as the provider's wire writes it, in the order written, then the stream's end, its break or its silence.
- `TimesOut() -> Levee.Testing.VendorWire!`: The next send is never answered: it waits until the attempt's timeout (`Calls:AttemptTimeout`, set short in the test's configuration) or its caller gives up.
- `Unreachable() -> Levee.Testing.VendorWire!`: The next send never reaches the vendor's answer: the connection fails, as a transport's does.

**`Levee.Testing.VendorWireServiceCollectionExtensions`**

- `static AddLeveeVendorWire(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, string! provider) -> Levee.Testing.VendorWire!`: Fakes `provider`'s wire, by its typed client's `[Provider("name")]`, and returns it to queue answers on and assert what it was sent: its primary handler alone, so every other client (another vendor's, a token endpoint's) keeps its own, and everything above it is what production runs.

**`Levee.Testing.VerifiedAddressBook`**: The verified addresses a test gives each subject, in place of the provider's: what a pipeline test of an invitation's acceptance (`Joins = Join.Invited`), of `IInvitations.MineAsync` or of `ICallerAddresses.MineAsync` sends through, with no provider and no request.

- `Verify(string! subject, params string![]! addresses) -> Levee.Testing.VerifiedAddressBook!`: `subject` holds `addresses` confirmed on their account, as a code confirms one, in place of any confirmed before.
- `Vouch(string! subject, params string![]! addresses) -> Levee.Testing.VerifiedAddressBook!`: A provider the app trusts vouches for `addresses` as `subject`'s, in place of any vouched for before: another person may be vouched for the same one.

**`Levee.Testing.VerifiedAddressBookServiceCollectionExtensions`**

- `static AddLeveeVerifiedAddressBook(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services) -> Levee.Testing.VerifiedAddressBook!`: Answers the verified addresses of what `services` composes from a book the test fills, in place of any provider's (Levee.Identity's, which its sign-in matches staff grants and invitations against, too), and returns the book.

## Levee.Web

**`Levee.Web.AddressProof`**: An address the code sent to it proved, for this web and this browser: no account made, no one signed in. Redeemed at most once, by `SignInWithProofAsync` in the browser that verified it, until `AddressProof.Expires`. A plain record the web may keep server-side between its pages (an onboarding that verifies a phone, then signs in later): what signs in is the provider's challenge `AddressProof.Token` names, never `AddressProof.Address`, so a copy made with another address signs in the address proved, and a web reading `AddressProof.Address` reads what it was handed.

- `Address { get; init; } -> string!`
- `AddressProof(string! Address, Levee.AddressKind Kind, System.DateTimeOffset VerifiedAt, System.DateTimeOffset Expires, string! Flow, string! Token) -> void`
- `Expires { get; init; } -> System.DateTimeOffset`
- `Flow { get; init; } -> string!`
- `Kind { get; init; } -> Levee.AddressKind`
- `Token { get; init; } -> string!`: The provider's signed verification, the web's alone: never sent to a browser or logged.
- `VerifiedAt { get; init; } -> System.DateTimeOffset`

**`Levee.Web.ComponentImage`**: An image beside a component, as the build names it: `TicketCard.Images.EmptyState`, its key and its intrinsic size. The web's Vite builds it (a few widths in AVIF and WebP, hashed); `Picture` renders it.

- `static FromBuild(string! key, int width, int height) -> Levee.Web.ComponentImage!`: The image the build lists at `key`: what the generated member of a component's `Images` is made of. Written by hand, it's refused (LEVEE042): use the component's member.
- `Height { get; } -> int`: Its intrinsic height, in CSS pixels.
- `Key { get; } -> string!`: Its project's assembly name and its path in the project: `Acme.Web/Features/Tickets/empty-state.png`.
- `Width { get; } -> int`: Its intrinsic width, in CSS pixels.

**`Levee.Web.DevelopmentSignInField`**: One value Development's sign-in asks for, the app's to name: `DevelopmentSignInField.Name` is the claim the Host's mapping reads, as the identity provider's token carries it (`sub`, `tenant`, `org`), and the form's field.

- `DevelopmentSignInField(string! name, string? label = null, string? value = null) -> void`
- `Label { get; } -> string!`: What the form calls it.
- `Name { get; } -> string!`: The claim the Host's mapping reads, and the form field's name.
- `Value { get; } -> string?`: What the form holds before anyone types.

**`Levee.Web.DevelopmentSignInState`**: Development's sign-in: who you are, by the fields the app names, no password.

- `Error { get; } -> string?`: Why the form came back (none of the fields given), 422; null otherwise.
- `Fields { get; } -> System.Collections.Generic.IReadOnlyList<Levee.Web.DevelopmentSignInField!>!`: What to ask, in order, each an input named `DevelopmentSignInField.Name` inside `DevelopmentSignInState.SignIn`'s form, holding `DevelopmentSignInField.Value` before anyone types.
- `SignIn { get; } -> Levee.Web.PostTarget!`: The form that signs in.
- `SignOut { get; } -> Levee.Web.PostTarget?`: The form that signs out, for someone signed in; null for no one.
- `SignedInAs { get; } -> System.Collections.Generic.IReadOnlyList<System.Collections.Generic.KeyValuePair<string!, string!>>!`: Who's signed in now: each field's label and the value the caller was signed in with, in order; empty for no one.

**`Levee.Web.FormRefusal`**: Why a form was refused, for the form rendered again: `FormRefusal.For` a field's error, beside it (`aria-invalid="@(Refused?.For("text") is null ? "false" : "true")"`), and `FormRefusal.Message` what the refusal says of the whole.

- `Fields { get; } -> System.Collections.Generic.IReadOnlyCollection<string!>!`: The fields it names, as it names them: a form's field names, or its operation's members, camelCase.
- `For(string! field) -> string?`: `field`'s errors, joined, matched whatever its case (the form's `text` is the operation's `Text`) and however the platform names it: as its handler does, or as the path its input was read at (`$.text`); null when the refusal names it not.
- `Message { get; } -> string!`: What the refusal says, whichever field it names.

**`Levee.Web.FragmentAttribute`**: Marks a Razor component as a fragment, rendered alone at `FragmentAttribute.Route`: `MapLeveeWeb` maps it, its route's values bound to the [Parameter]s of the same names (and a post's other [Parameter]s to its form's fields), and the build writes its URL, `ProductList.For(team)`, which `HxRegion`, `HxForm` and `HxButton` take. What it shows of the platform it loads before it renders, deriving `Fragment`; a fragment that sends nothing is a plain component.

- `FragmentAttribute(string! route) -> void`
- `Method { get; set; } -> Levee.Web.FragmentMethod`: How it's asked for: `FragmentMethod.Get` by a region, `FragmentMethod.Post` by a form or a button.
- `Route { get; } -> string!`: A route template of literal and `{name}` segments (`/{team}/products/list`), each name a [Parameter] of the component.

**`Levee.Web.FragmentFailure`**: What a fragment does with an operation's result as it renders: shows its value, refuses its form, or fails as an endpoint would.

- `static OrFail<T>(this Levee.Result<T> result) -> T`
- `static OrFail<T>(this System.Threading.Tasks.Task<Levee.Result<T>>! result) -> System.Threading.Tasks.Task<T>!`
- `static Refuse(this Microsoft.AspNetCore.Http.HttpContext! http, Levee.Error! error) -> Levee.Web.FormRefusal!`: The form a post fragment answers, refused by `error`: the response is 422, which htmx swaps where the form is, and what this returns is what the form shows again, each error by its field. Only a validation failure (`ErrorKind.Validation`) refuses a form; any other fails the render as `FragmentFailure.OrFail` does.
- `static Refuse(this Microsoft.AspNetCore.Http.HttpContext! http, string! field, string! message) -> Levee.Web.FormRefusal!`: As the other overload, for the web's own check of a field (`Http.Refuse("text", "Write something first.")`).

**`Levee.Web.FragmentMethod`**: How a fragment is asked for.

- `Get = 0 -> Levee.Web.FragmentMethod`: Fetched by an `HxRegion`: it shows what is.
- `Post = 1 -> Levee.Web.FragmentMethod`: Sent by an `HxForm` or an `HxButton`: it does something, then shows what's so after it.

**`Levee.Web.FragmentUrl`**: Where a fragment is, and how it's asked for: what the build writes for each component marked [Fragment] (`ProductList.For(team)`), and what `HxRegion`, `HxForm` and `HxButton` take, so a URL in a page is always one a fragment answers. Its text is its path (`data-url="@ProductList.For(Team)"`).

- `FragmentUrl() -> void`
- `static FromRoute(System.Type! component, string! route, Levee.Web.FragmentMethod method, params object?[]! values) -> Levee.Web.FragmentUrl`: The URL the build writes for `component`, a fragment, its `route`'s `{name}` segments filled in order from `values`. Written by hand, it's refused (LEVEE035): call the fragment's own `For`.
- `Method { get; } -> Levee.Web.FragmentMethod`
- `Path { get; } -> string?`: The path, its route's values in it, escaped (`/acme/products/list`); null when it was never made.

**`Levee.Web.Fragment<TData>`**: A component that loads what it shows before it renders: `Fragment.LoadAsync` runs first, and the markup renders once, reading `Fragment.Data`, loaded and never null. Static rendering renders a component that awaits in `OnInitializedAsync` once before the await ends, so markup reading what it loads would read it unloaded; here no render starts until the load has ended, which is why the async lifecycle methods are sealed. A failed load ends the render as `FragmentFailure.OrFail` does; a post fragment's validation failure is its form's `Fragment.Refused`, answered 422. What a live page's stream pushes renders through the same load.

- `Data { get; } -> TData`: What `Fragment.LoadAsync` answered, for the markup to read: it renders only once it's loaded.
- `Fragment() -> void`
- `Http { get; set; } -> Microsoft.AspNetCore.Http.HttpContext!`: The request it renders for, as a component rendered statically has it: its caller, its response, its cancellation.
- `abstract LoadAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Result<TData>>!`: Gets what the markup shows, before it renders: sent through the `LeveeClient` as the page's caller, its route's values and a post's fields already set. A failure ends the render as `.OrFail()` does; in a post fragment (`FragmentMethod.Post`) a validation failure refuses its form instead (`Fragment.Refused`).
- `override sealed OnInitializedAsync() -> System.Threading.Tasks.Task!`: Sealed: an await here would render the markup before it ended, which `Fragment.LoadAsync` is for.
- `override sealed OnParametersSetAsync() -> System.Threading.Tasks.Task!`: Sealed, as `Fragment.OnInitializedAsync` is.
- `static Refuse(string! field, string! message) -> Levee.Error!`: The web's own refusal of a post's field, for `Fragment.LoadAsync` to return (`return Refuse("text", "Write something first.");`): the form's `Fragment.Refused`, as the platform's validation failure is.
- `Refused { get; } -> Levee.Web.FormRefusal?`: The form a post fragment was refused for, answered 422 (as `FragmentFailure.Refuse` answers it): its load's validation failure, the platform's or `Fragment.Refuse`'s. Null otherwise, and then `Fragment.Data` is loaded.
- `override sealed SetParametersAsync(Microsoft.AspNetCore.Components.ParameterView parameters) -> System.Threading.Tasks.Task!`: Sets the parameters, loads once, and only then runs the lifecycle that renders: a parameter set again (a parent that rendered twice) waits for the same load rather than send again or render before it.

**`Levee.Web.Fragments`**: A component rendered to HTML outside an endpoint's own response: what a live page streams as it's made. A component rendered here reads no cascading `HttpContext` and no `NavigationManager`; a form in it posts with htmx, whose header carries the page's antiforgery token.

- `Fragments(System.IServiceProvider! services, Microsoft.Extensions.Logging.ILoggerFactory! logs) -> void`
- `RenderAsync<TComponent>(object? parameters = null) -> System.Threading.Tasks.Task<string!>!`

**`Levee.Web.GuestKey`**: The key a form that starts a guest (`SignInAsGuestAsync`) carries, fresh as the page renders: the guest is made under it, so the form sent again after its answer was lost is answered with the same guest, not a second one. Inside a plain form, beside `<AntiforgeryToken />`; inside an `HxForm` it writes nothing, the form's own key serving.

- `const Field = "idempotency-key" -> string!`: The field it posts: an endpoint reads the form's key from it, to send the guest's first write under the same key.
- `GuestKey() -> void`

**`Levee.Web.HtmxRequestExtensions`**: What htmx says about the request it sent, read from its headers.

- `static HtmxCurrentUrl(this Microsoft.AspNetCore.Http.HttpRequest! request) -> string?`: The URL the browser showed when htmx sent it (`HX-Current-URL`).
- `static HtmxTarget(this Microsoft.AspNetCore.Http.HttpRequest! request) -> string?`: The id of the element the response is swapped into (`HX-Target`), if it has one.
- `static HtmxTrigger(this Microsoft.AspNetCore.Http.HttpRequest! request) -> string?`: The id of the element that sent the request (`HX-Trigger`), if it has one.
- `static HtmxTriggerName(this Microsoft.AspNetCore.Http.HttpRequest! request) -> string?`: The name of the element that sent the request (`HX-Trigger-Name`), if it has one.
- `static IsHtmx(this Microsoft.AspNetCore.Http.HttpRequest! request) -> bool`: htmx sent it (`HX-Request`).
- `static IsHtmxBoosted(this Microsoft.AspNetCore.Http.HttpRequest! request) -> bool`: An `hx-boost` navigation: htmx asked, but for a whole page.
- `static IsHtmxHistoryRestore(this Microsoft.AspNetCore.Http.HttpRequest! request) -> bool`: Back or forward to a page htmx doesn't hold (its history cache is off): a whole page.
- `static WantsFragment(this Microsoft.AspNetCore.Http.HttpRequest! request) -> bool`: An htmx request that swaps a fragment, not a boosted navigation or a history restore, which want the page.

**`Levee.Web.HtmxResponseExtensions`**: What the response tells htmx: events to fire, where to swap, where to go.

- `static HxLocation(this Microsoft.AspNetCore.Http.HttpResponse! response, string! url) -> Microsoft.AspNetCore.Http.HttpResponse!`: Goes to `url` the way a boosted link does, without a full reload (`HX-Location`).
- `static HxPushUrl(this Microsoft.AspNetCore.Http.HttpResponse! response, string! url) -> Microsoft.AspNetCore.Http.HttpResponse!`: Puts `url` in the address bar and the history (`HX-Push-Url`).
- `static HxRedirect(this Microsoft.AspNetCore.Http.HttpResponse! response, string! url) -> Microsoft.AspNetCore.Http.HttpResponse!`: Goes to `url` with a full page load (`HX-Redirect`).
- `static HxRefresh(this Microsoft.AspNetCore.Http.HttpResponse! response) -> Microsoft.AspNetCore.Http.HttpResponse!`: Reloads the page the request came from (`HX-Refresh`).
- `static HxReplaceUrl(this Microsoft.AspNetCore.Http.HttpResponse! response, string! url) -> Microsoft.AspNetCore.Http.HttpResponse!`: Replaces the address bar's URL, adding no history (`HX-Replace-Url`).
- `static HxReswap(this Microsoft.AspNetCore.Http.HttpResponse! response, string! swap) -> Microsoft.AspNetCore.Http.HttpResponse!`: Swaps the response as `swap` (`outerHTML`, `morph`) instead of the request's own (`HX-Reswap`).
- `static HxRetarget(this Microsoft.AspNetCore.Http.HttpResponse! response, string! selector) -> Microsoft.AspNetCore.Http.HttpResponse!`: Swaps the response into `selector` instead of the request's target (`HX-Retarget`).
- `static RefreshRegion(this Microsoft.AspNetCore.Http.HttpResponse! response, Levee.Web.FragmentUrl region) -> Microsoft.AspNetCore.Http.HttpResponse!`: Has every `HxRegion` on the page showing `region` fetch itself again once the response arrives (`Http.Response.RefreshRegion(NoteActivity.For(Tenant))`): what a write elsewhere on the page changed, whatever the answer swaps, a 204's included. A page showing no such region does nothing, and a pushed region, which its stream keeps, isn't refreshed. Calls add up, and add up with `HtmxResponseExtensions.Trigger`'s.
- `static Trigger(this Microsoft.AspNetCore.Http.HttpResponse! response, Levee.Web.HxEvent! event) -> Microsoft.AspNetCore.Http.HttpResponse!`: As the other overload, for an event that carries no detail.
- `static Trigger<TDetail>(this Microsoft.AspNetCore.Http.HttpResponse! response, Levee.Web.HxEvent<TDetail>! event, TDetail detail) -> Microsoft.AspNetCore.Http.HttpResponse!`

**`Levee.Web.HxButton`**: A button that sends one thing (its fragment's route says what) and morphs the `HxRegion` it's in with the answer, which is that region's content as it is after it: an archive, a vote, a retry.

- `AdditionalAttributes { get; set; } -> System.Collections.Generic.IReadOnlyDictionary<string!, object!>?`: The button's other attributes (`class`, `disabled`); never htmx's, which are the button's.
- `ChildContent { get; set; } -> Microsoft.AspNetCore.Components.RenderFragment?`
- `Confirm { get; set; } -> string?`: A question the browser asks first (`hx-confirm`); sent only when it's answered yes.
- `HxButton() -> void`
- `Post { get; set; } -> Levee.Web.FragmentUrl`: The fragment it posts to, marked `[Fragment(..., Method = FragmentMethod.Post)]`: `Post="@ArchiveNote.For(Tenant, note.Id)"`.

**`Levee.Web.HxEvent`**: An event a response fires in the browser (`HX-Trigger`) with no detail: declared once, a static field of the web's or its shared Web project's, raised with `HtmxResponseExtensions.Trigger`, and typed for an element by the `ui/.levee/events.d.ts` the build writes (`addEventListener('notes-cleared', ...)`).

- `HxEvent(string! name) -> void`
- `Name { get; } -> string!`: The DOM event's name, as an element listens for it.

**`Levee.Web.HxEvent<TDetail>`**: An event a response fires in the browser (`HX-Trigger`), carrying a `TDetail` as its `detail`: declared once, a static field of the web's or its shared Web project's (`public static readonly HxEvent<NoteSaved> Saved = new("note-saved");`), raised typed with `HtmxResponseExtensions.Trigger`, and typed for an element by the `ui/.levee/events.d.ts` the build writes, so `this.on(document, 'note-saved', (e) => e.detail.text)` type-checks. The detail is a record of what TypeScript reads as it is (text, numbers, true or false, lists, records of the same), its members camelCase as they're sent; anything else, the build refuses (LEVEE035).

- `HxEvent(string! name) -> void`
- `Name { get; } -> string!`: The DOM event's name, as an element listens for it.

**`Levee.Web.HxFeed`**: An element that HTML made as its live page's stream goes (a reply as it's written, `LiveEvent.Html`) is added to the end of (`beforeend`), each event's as it comes. Its content is what the page has so far.

- `AdditionalAttributes { get; set; } -> System.Collections.Generic.IReadOnlyDictionary<string!, object!>?`: The element's other attributes (`class`, `id`, `role="log"`); never htmx's, which are the feed's.
- `ChildContent { get; set; } -> Microsoft.AspNetCore.Components.RenderFragment?`
- `Html { get; set; } -> Levee.Web.SseEvent`: The live page's event whose HTML it adds: `Html="@ReplyEvents.Written"`.
- `HxFeed() -> void`

**`Levee.Web.HxForm`**: A form that posts to a fragment and is answered in its own place: the answer replaces it (`outerHTML`), a refusal (422, the form again, each error by its field, `aria-invalid="true"`) as a success is, and focus goes to the first field the new form marks invalid. It carries an idempotency key, fresh as it's shown and kept across its refusal, which its post fragment's write is sent under by whoever is signed in as it's sent: sent again after its answer was lost, it gets the first.

- `AdditionalAttributes { get; set; } -> System.Collections.Generic.IReadOnlyDictionary<string!, object!>?`: The form's other attributes (`class`, `id`); never htmx's, which are the form's.
- `ChildContent { get; set; } -> Microsoft.AspNetCore.Components.RenderFragment?`
- `HxForm() -> void`
- `On { get; set; } -> string?`: The event that sends it, when it isn't its submit: one an element inside fires (`htmx.trigger(form, 'sorted')` on a drop).
- `Post { get; set; } -> Levee.Web.FragmentUrl`: The fragment it posts to, marked `[Fragment(..., Method = FragmentMethod.Post)]`: `Post="@SaveNote.For(Tenant)"`.

**`Levee.Web.HxLink`**: A link to a page of the web's that keeps the reader's place: a tab (`/orders?tab=billing`) whose page the server renders whole, swapped in as a boosted navigation (its address pushed, its title taken) with the window left where it was, never scrolled to the top. Without script it's a plain link; back and forward load the page as they always do.

- `AdditionalAttributes { get; set; } -> System.Collections.Generic.IReadOnlyDictionary<string!, object!>?`: The link's other attributes (`class`, `aria-current`); never htmx's, which are the link's.
- `ChildContent { get; set; } -> Microsoft.AspNetCore.Components.RenderFragment?`
- `Href { get; set; } -> string!`: The page's path and query in the web, written from its root as its route is (`/orders?tab=billing`); the mount is added.
- `HxLink() -> void`

**`Levee.Web.HxLive`**: A live page's one stream: the element whose `sse-connect` opens `HxLive.Stream`, the endpoint answering `LeveeClient.Live(...)`, which every `HxRegion` and `HxFeed` inside it follows. Its URL carries what each pushed region's first paint loaded, so the stream sends it again as it opens only if it changed since.

- `AdditionalAttributes { get; set; } -> System.Collections.Generic.IReadOnlyDictionary<string!, object!>?`: The element's other attributes (`class`, `id`); never htmx's, which are the stream's.
- `ChildContent { get; set; } -> Microsoft.AspNetCore.Components.RenderFragment?`
- `HxLive() -> void`
- `Stream { get; set; } -> string!`: The stream's path, the page's own route's values in it: `Stream="@($"/{Tenant}/notes/live")"`.

**`Levee.Web.HxRegion`**: An element that shows a fragment (`HxRegion.Get`) and morphs what comes for it into its children (`morph:innerHTML`), so it stays the element that fetches and follows, and the one an `HxButton` inside answers into; what the client owns inside survives the morph. What it shows first is one of three. A placeholder, its content (`HxRegion.ChildContent`), until the fragment it fetches once it's shown arrives. On a live region, what the page already has, its content: the HTML its page's stream pushes for `HxRegion.Push` replaces it, sent again as the stream opens only when what it loaded changed since, and a region following the signal `HxRegion.Live` names fetches itself again on it, once as the stream follows and on each change. Or the fragment itself (`HxRegion.Rendered`), rendered with the page, which it never fetches again as it's shown. With none, it fetches its fragment once it's shown, but for a pushed region, which its stream fills as it opens. Any but a pushed one fetches itself again on purpose, on Levee's `levee:refresh`: fired on it or inside it (`htmx.trigger(this, 'levee:refresh')`), or by a write's answer (`Http.Response.RefreshRegion(NoteActivity.For(Tenant))`); a click inside never fetches it.

- `AdditionalAttributes { get; set; } -> System.Collections.Generic.IReadOnlyDictionary<string!, object!>?`: The element's other attributes (`class`, `id`); never htmx's, which are the region's.
- `ChildContent { get; set; } -> Microsoft.AspNetCore.Components.RenderFragment?`: What it shows first: a placeholder, or on a live region what the page already has.
- `Get { get; set; } -> Levee.Web.FragmentUrl`: The fragment it shows: `Get="@NoteList.For(Tenant)"`.
- `HxRegion() -> void`
- `Live { get; set; } -> Levee.Web.SseEvent?`: The live page's event it fetches itself again on (`LiveEvent.Changed(NoteEvents.Changed)`), where the stream can't render its fragment as it is; the stream is its `HxLive`'s.
- `Push { get; set; } -> Levee.Web.SseEvent?`: The live page's event whose HTML it morphs in, the fragment rendered by the stream as it changes (`LiveEvent.Push(NoteEvents.Changed, NoteList.For(tenant))`); the stream is its `HxLive`'s.
- `Rendered { get; set; } -> bool`: Whether its first paint is its fragment, rendered with the page: `HxRegion.Get`'s component, given the values its `For` was given, loading as the page's caller inside the page's request (its failure is the page's), so it's given no content. A plain region then fetches itself only when it's refreshed (`levee:refresh`); with `HxRegion.Push` or `HxRegion.Live`, it's that live region's first paint.

**`Levee.Web.IWebSessionStore`**: Where a web keeps its browsers' sessions, which every replica of it shares: a record per key, replaced only over the version the web read, so a response a browser receives late can't put back what a later one replaced. A web whose identity provider is Levee.Identity keeps them there with nothing registered; a web over another provider registers one of its own (`services.AddSingleton<IWebSessionStore, YourStore>()`) over anything with an atomic compare-and-swap its replicas share. Levee seals what it keeps: the store never reads a session.

- `ReadAsync(string! key, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<Levee.Web.WebSessionRecord?>!`: The record kept under `key`, or null for none: every write acknowledged before the read is seen, and a record past its `WebSessionRecord.Expires` is none. A store that can't answer throws.
- `RevokingAsync(System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<string!>!>!`: The keys of the records whose latest write is `WebSessionRecord.Revoking`, unexpired: tokens the provider hasn't acknowledged revoking, or a refresh claimed and not yet published, which every replica asks about again, whether or not the browser comes back. A store that can't answer throws.
- `WriteAsync(string! key, string? expected, Levee.Web.WebSessionRecord! record, System.Threading.CancellationToken ct) -> System.Threading.Tasks.Task<bool>!`: Keeps `record` under `key` only while the record kept there is still the version `expected` (null: none is kept, or it expired), atomically: false when another write came first. A store that can't answer throws, whether or not it kept the record.

**`Levee.Web.LeveeAntiforgery`**: Every request that isn't a GET carries the page's antiforgery token: htmx sends it as a header (the runtime reads it from `<ViteAssets>`'s meta), a plain form as Blazor's `<AntiforgeryToken />` field.

- `static RotateAntiforgery(this Microsoft.AspNetCore.Http.HttpContext! http, System.Security.Claims.ClaimsPrincipal! signedIn) -> Microsoft.AspNetCore.Http.HttpContext!`: After a sign-in (or out) mid-page, the token the page holds names the caller before it: this makes the signed-in caller's and hands it to the page (a `levee:antiforgery` event the runtime reads, into htmx's header and every form's field), so the next request isn't refused.

**`Levee.Web.LeveeConsentBuilder`**: A consent `LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent` mapped: a convention added to it holds for each of its endpoints, its forms' included.

- `Form<TPage>(string! path, System.Delegate! begin) -> Levee.Web.LeveeConsentBuilder!`

**`Levee.Web.LeveeConsentEndpointRouteBuilderExtensions`**: Maps a user's consent at a vendor in a web, by one call: the form's page, its begin and the vendor's callback. The authorization request, the attempt and its PKCE verifier are the platform's; this web only binds the browser to the attempt.

- `static MapLeveeConsent<TPage>(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints, string! path, System.Delegate! begin, string! callback, System.Func<Levee.OAuthConsentCallback!, Levee.IOperation<Levee.Unit>!>! finish) -> Levee.Web.LeveeConsentBuilder!`

**`Levee.Web.LeveeDevelopmentSignIn`**: Development's sign-in for a web, before the app's identity provider is wired: the app's page at `LeveeWebPaths.SignIn` asks who you are, by the fields the app names (no password), and signs you in with a cookie holding the token a Host's Development authentication reads, the one `ForwardCredentials` forwards, as it does the access token the app's own sign-in saves. What the fields are is the app's: each is a claim the Host's own mapping reads, as it reads its identity provider's. The web refuses to start outside Development with it registered.

- `static AddLeveeDevelopmentSignIn(this Microsoft.AspNetCore.Authentication.AuthenticationBuilder! authentication, params Levee.Web.DevelopmentSignInField![]! fields) -> Microsoft.AspNetCore.Authentication.AuthenticationBuilder!`: The cookie a Development sign-in holds, the default scheme unless the app names one, its sign-in page at `LeveeWebPaths.SignIn` asking for `fields`, in their order, each a claim of its name on the caller the Host makes. Named for the web and its checkout (`.Levee.DevelopmentSignIn.Acme.Admin.<checkout>`), so the app's webs on localhost, and two checkouts of one, each keep their own. Map its endpoints with `LeveeDevelopmentSignIn.MapLeveeDevelopmentSignIn`.
- `static MapLeveeDevelopmentSignIn(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints) -> Microsoft.AspNetCore.Routing.IEndpointRouteBuilder!`: `GET` at `LeveeWebPaths.SignIn`, the app's page (`LeveeWebPages.DevelopmentSignIn`); `POST` there signs in as what it was given (a field left empty is left out, none at all is the page again, 422) and goes back to `returnUrl` (a path of this web's, else its root); `POST` at `LeveeWebPaths.SignOut` signs out. Refuses to start without the page, or with a path that isn't a literal one of the web's own.
- `const Scheme = "LeveeDevelopmentSignIn" -> string!`: The cookie scheme's name, the default one in Development unless the app names another.

**`Levee.Web.LeveeEvents`**: The events Levee's own runtime and layout elements listen for.

- `static readonly Toast -> Levee.Web.HxEvent<Levee.Web.ToastDetail!>!`: A toast, shown by the layout's `<levee-toasts>`: `Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail("Saved."))`.

**`Levee.Web.LeveeLive`**: A page that follows a subscription, as the page's caller, over one stream of server-sent events.

- `static Live<TItem>(this Levee.Client.LeveeClient! client, Levee.ISubscription<TItem>! subscription, System.Func<TItem, Levee.Web.LiveEvent>! each) -> Microsoft.AspNetCore.Http.IResult!`
- `static Live<TItem>(this Levee.Client.LeveeClient! client, Levee.ISubscription<TItem>! subscription, System.Func<TItem, System.Threading.CancellationToken, System.Threading.Tasks.ValueTask<Levee.Web.LiveEvent>>! each) -> Microsoft.AspNetCore.Http.IResult!`
- `static Live<TItem>(this Levee.Client.LeveeClient! client, Levee.ISubscription<TItem>! subscription, params Levee.Web.LiveEvent[]! onChange) -> Microsoft.AspNetCore.Http.IResult!`

**`Levee.Web.LeveeResults`**: What a web's endpoint answers: a component as a fragment for htmx to swap, the form again when its input was refused, or an operation's failure as the browser should see it.

- `static Answer<T>(Levee.Result<T> result, System.Func<T, Microsoft.AspNetCore.Http.IResult!>! ok, System.Func<Levee.Error!, Microsoft.AspNetCore.Http.IResult!>? invalid = null) -> Microsoft.AspNetCore.Http.IResult!`
- `static Failure(Levee.Error! error) -> Microsoft.AspNetCore.Http.IResult!`: An operation's failure, at its kind's status. To htmx it's the problem, which the layout's `<levee-failure>` shows (signed out, the browser goes to the web's sign-in and back to its page); to a whole page it's the status alone, so the app's status pages (`UseStatusCodePagesWithReExecute`) render it.
- `static Fragment<TComponent>(object? parameters = null) -> Microsoft.AspNetCore.Http.IResult!`
- `static Invalid<TForm>(object? parameters = null) -> Microsoft.AspNetCore.Http.IResult!`

**`Levee.Web.LeveeSignIn`**: A web's sign-in, composed: a session over the app's identity provider (OpenID Connect, the authorization code with PKCE, the tokens kept in the web's session store, the browser holding a credential for them), the access token refreshed as the session goes on so it outlives the first, and revoked as it signs out. The web keeps the session; the platform still decides who it is, from the token each call carries. The web's: the Host's `LeveeSignIn`, which makes the caller from that token, is generated in `Levee.Generated`.

- `static AddLeveeSignIn(this Microsoft.AspNetCore.Authentication.AuthenticationBuilder! authentication, Microsoft.Extensions.Configuration.IConfiguration! configuration, System.Action<Levee.Web.LeveeSignInOptions!>? configure = null) -> Microsoft.AspNetCore.Authentication.AuthenticationBuilder!`: The web's cookie (the default scheme) over OpenID Connect (the challenge), configured from `Identity:Authority`, `Identity:ClientId` and `Identity:ClientSecret`: the code flow with PKCE, `offline_access` for a refresh token, the tokens saved, the claims keeping their names; the provider over http in Development alone. The session is kept in the web's session store (`IWebSessionStore`: Levee.Identity's, unless the app registers its own), the browser holding a credential for it. Each request refreshes the access token past `LeveeSignInOptions.Recheck` or near its expiry, published to the store over the generation it refreshed; a refresh the provider refuses ends the session, and that request is answered as signed out rather than sent on as no one.
- `static LeveeCaller(this System.Security.Claims.ClaimsPrincipal! user) -> Levee.Caller?`: Which kind of caller the session signed in (`Caller.Person`, `Caller.Staff` or `Caller.Guest`), as the provider's identity token named it (`levee_caller`); null for no one, or a sign-in that doesn't name it. A page renders a guest's or staff's view from it with no call to the platform, which still decides what the caller may do.
- `static MapLeveeSignIn(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder! endpoints) -> Microsoft.AspNetCore.Routing.IEndpointRouteBuilder!`: The web's sign-in, at the web's paths (`LeveeWebOptions.Paths`, each the app's to move), under its path base. `POST` at `LeveeWebPaths.SignOut`, its antiforgery token checked: the refresh token revoked at the provider (ending the session's every token there), the session ended, and the browser sent to end the provider's own session, then back to `returnUrl`; `GET` there, the app's sign-out page (`LeveeWebPages.SignOut`). `GET` at `LeveeWebPaths.SignIn` signs in, and back, unless it's null (the app's own page alone, which it then requires); at `LeveeWebPaths.Guest` starts a guest by a link (`LeveeSignIn.SignInAsGuest`); at `LeveeWebPaths.Continue` goes on with a sign-in's same-site step. A `returnUrl` that isn't a path of this web's is its root, never refused: it's the caller's input, and a link that carries a bad one still signs in. Refuses to start without each page it answers with, or with a path that isn't a literal one of the web's own, or that another answers.
- `static SendSignInCodeAsync(this Microsoft.AspNetCore.Http.HttpContext! http, string! address, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<Levee.Result<Levee.Web.SignInCodeSent!>>!`: Sends a sign-in code to `address` (an email, or a phone number in international form), which the web's own page collected, server-to-server: no redirect, no page of the provider's. The first of a first-party sign-in's three steps, each callable alone; the web's client is registered first-party (`LeveeIdentitySetup.WebClientAsync(..., firstParty: true, ct)`). The answer is the same whether the address has an account, has had its hour's codes, or the send failed. The flow is this browser's: kept in a cookie of the web's, with the session the browser had as it was sent, so only this browser verifies it and a sign-in from it holds only while that session does. Posted from a page of the web's (its antiforgery token held).
- `static SignInAsGuest(string? returnUrl = null) -> Microsoft.AspNetCore.Http.IResult!`: Starts a guest's session for whoever has none, as an endpoint's result: the provider makes a guest (no page), held to a partition of its own, which signing in later promotes, and the browser comes back to `returnUrl`. It's a challenge, which owns the response, so it's what the endpoint returns. A `returnUrl` that isn't a path of this web's is its root. Someone already signed in stays who they are.
- `static SignInAsGuestAsync(this Microsoft.AspNetCore.Http.HttpContext! http, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<Levee.Result<Levee.Caller>>!`: Makes this request's visitor a guest, the first time it needs a caller (its first write, the funnel's first answer): the web asks the provider for one server-to-server, the browser sent to no page of the provider's, and signs this browser in with the web's own cookie, as a sign-in would, so this same request's platform calls already carry the guest's token. Someone signed in already (a person, staff, a guest) stays who they are, and nothing is asked. Browsing creates nothing: call it from the one action that needs a caller, never from several at once, since two calls from a browser with no cookie yet are two visitors. Signing in later carries what the guest made to the person who signs in, merged server-to-server; the guest has no link back, held by this browser's cookie alone. The web's client is registered for guests (`LeveeIdentitySetup.WebClientAsync(..., guests: true, ct)`), and the visitor's address the provider counts by is `Connection.RemoteIpAddress`, so behind a proxy the web runs `UseForwardedHeaders` first.
- `static SignInWithCodeAsync(this Microsoft.AspNetCore.Http.HttpContext! http, string! code, string? flow = null, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<Levee.Result<Levee.Caller>>!`: `LeveeSignIn.VerifySignInCodeAsync` then `LeveeSignIn.SignInWithProofAsync`, for a page that signs in as soon as the code is right: either step's answer, as each gives it.
- `static SignInWithProofAsync(this Microsoft.AspNetCore.Http.HttpContext! http, Levee.Web.AddressProof! proof, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<Levee.Result<Levee.Caller>>!`: Signs this browser in as the person `proof` proved the address of, server-to-server: the provider finds the account holding the address or makes it, asks the app's sign-in decision (`Decides`), and issues the person's tokens; the browser's guest, if it has one, is merged into them (the provider's merge: one move, its receipt the app's claim, never promoted in place); and the web's session is written, so this same request's platform calls are the person's. The third of a first-party sign-in's steps, and the only one that signs anyone in. The proof is redeemed once, in the browser that verified it, only while the browser's session is still the one the code was sent from. Someone signed in already is answered, not replaced.
- `static SignOut(string? returnUrl = null) -> Microsoft.AspNetCore.Http.IResult!`: Signs this browser's caller out, as an endpoint's result, and sends it to `returnUrl`: the session's refresh token revoked at the provider, the web's cookie cleared, and the provider's own session ended, so the next sign-in doesn't come straight back as the same person (a guest, which has none there, goes straight back, as does a browser with no one signed in). It's the app's decision on its own check, after the sign-in callback's landing page finds someone it doesn't sign in (a verified person with no household, say); it checks no antiforgery token, so the endpoint that returns it is the app's to protect: a GET a link reaches signs anyone out who follows the link. htmx is answered with `HX-Redirect`. A `returnUrl` that isn't a path of this web's is its root. Under Development's sign-in, its cookie is cleared and the browser goes straight back. Recorded as the web's own sign-out is, the person's (a first-party session's end tells the app's `SignsOut`): an app that needs its own rule's sign-outs told apart records them itself.
- `static VerifySignInCodeAsync(this Microsoft.AspNetCore.Http.HttpContext! http, string! code, string? flow = null, System.Threading.CancellationToken ct = default(System.Threading.CancellationToken)) -> System.Threading.Tasks.Task<Levee.Result<Levee.Web.AddressProof!>>!`: Checks the `code` the person typed into the web's own page against the code sent in this browser's flow (`flow`, else its newest), server-to-server: a success proves the address, and only that. It makes no account and signs no one in (a wrong guess at a live code counts towards the lockout of the account holding the address, which the provider reads for it), so a web may verify an address with no account ever existing (a phone checked in onboarding, before a credit pull) and anyone signed in may verify one. The second of a first-party sign-in's three steps.

**`Levee.Web.LeveeSignInOptions`**: What of a web's sign-in is the app's to choose; the rest is composed by `AddLeveeSignIn`.

- `LeveeSignInOptions() -> void`
- `ProviderRevokesRotatedTokens { get; set; } -> bool`: Over a session store of the web's own (a provider other than Levee.Identity), required: the app's word that its provider, asked to revoke a refresh token at its revocation endpoint, ends every refresh token rotated from it too (OAuth 2.0's refresh token family, RFC 9700 §4.14.2), or never rotates one. A rotation whose answer a replica received and lost before the store kept it (the replica stopped) is ended only so: another replica revokes the token it replaced. A web over Levee.Identity needs none; its store's own write ends a sign-in.
- `Recheck { get; set; } -> System.TimeSpan`: How often a session's access token is refreshed, however long the provider lets it live: the longest a session goes on after the provider ended it (a sign-out elsewhere, a revoked session). A token is refreshed sooner once it's near its expiry: the last quarter of its lifetime, at most its last minute. A live page's stream pushes with its opening token no longer than this either: it ends, to be opened again by a request that refreshes.
- `SessionLifetime { get; set; } -> System.TimeSpan`: How long the session lasts at most: its refresh token's lifetime at the provider ends it sooner.

**`Levee.Web.LeveeTheme`**: A brand, as the roles every page's markup is styled by: set here, emitted by the server as CSS variables (`<ThemeVariables>`, `--theme-color-primary`), which Levee's theme.css maps onto Tailwind's (`bg-primary`). One stylesheet serves every brand; a brand is this object. Every role is required, so a brand that leaves one out doesn't compile. A role of the app's own goes in `LeveeTheme.Colors`, mapped in its main.css's `@theme` as theme.css maps these. A record, so a web's brand that differs in a role derives it: `Brand.Theme with { Primary = "#0f766e" }`.

- `Accent { get; init; } -> Levee.Web.ThemeColor!`
- `AccentForeground { get; init; } -> Levee.Web.ThemeColor!`
- `Background { get; init; } -> Levee.Web.ThemeColor!`
- `Border { get; init; } -> Levee.Web.ThemeColor!`
- `Card { get; init; } -> Levee.Web.ThemeColor!`
- `CardForeground { get; init; } -> Levee.Web.ThemeColor!`
- `Colors { get; init; } -> System.Collections.Generic.IReadOnlyDictionary<string!, Levee.Web.ThemeColor!>!`: The app's own color roles, by name (`chart-1`): `--theme-color-chart-1`.
- `Css { get; } -> string!`: The theme as CSS: its roles on `:root`, and what changes in dark mode.
- `Destructive { get; init; } -> Levee.Web.ThemeColor!`
- `DestructiveForeground { get; init; } -> Levee.Web.ThemeColor!`
- `FontHeading { get; init; } -> string?`: Headings' font; the sans font's when it's the same.
- `FontSans { get; init; } -> string!`
- `Foreground { get; init; } -> Levee.Web.ThemeColor!`
- `Input { get; init; } -> Levee.Web.ThemeColor!`
- `LeveeTheme() -> void`
- `Muted { get; init; } -> Levee.Web.ThemeColor!`
- `MutedForeground { get; init; } -> Levee.Web.ThemeColor!`
- `Primary { get; init; } -> Levee.Web.ThemeColor!`
- `PrimaryForeground { get; init; } -> Levee.Web.ThemeColor!`
- `RadiusCard { get; init; } -> string!`: A card's corners, a dialog's.
- `RadiusControl { get; init; } -> string!`: A control's corners: a button, an input.
- `Ring { get; init; } -> Levee.Web.ThemeColor!`
- `Secondary { get; init; } -> Levee.Web.ThemeColor!`
- `SecondaryForeground { get; init; } -> Levee.Web.ThemeColor!`
- `ShadowCard { get; init; } -> string!`

**`Levee.Web.LeveeWebApplicationExtensions`**

- `static MapLeveeWeb<TApp>(this Microsoft.AspNetCore.Builder.WebApplication! app) -> Microsoft.AspNetCore.Builder.RazorComponentsEndpointConventionBuilder!`

**`Levee.Web.LeveeWebOptions`**: A web's settings. Its `LeveeWebOptions.Pages` are the app's to name; every other has the conventional default, a path a plain one of the web's, which a web sets only to move away from it.

- `LeveeWebOptions() -> void`
- `LiveCoalesce { get; set; } -> System.TimeSpan`: How long a live page's stream waits after a change for others that come with it (a burst of writes), so the page is sent one push or one signal for them all.
- `LiveKeepAlive { get; set; } -> System.TimeSpan`: How often an idle live page's stream sends something, so a proxy doesn't close it.
- `LiveRecheck { get; set; } -> System.TimeSpan`: How often a live page's stream asks the browser who's signed in there now, as the platform rechecks the stream's own caller (`LeveeOptions.SubscriptionRecheck`): signed out, or signed in as someone else, the stream ends and the page loads again as whoever is. A browser that doesn't answer before the next has its stream ended, to open again as it is. It asks who, and never replaces the stream's token: the token a push is rendered with is held to `LeveeSignInOptions.Recheck`, whatever an answer here says.
- `LiveRetry { get; set; } -> System.TimeSpan`: How long a browser waits to open a live page's stream again after it ended for a reason that may pass.
- `Pages { get; } -> Levee.Web.LeveeWebPages!`: The pages a person reads that Levee.Web answers with, each the app's own component: none has a default.
- `Paths { get; } -> Levee.Web.LeveeWebPaths!`: Where the web answers what Levee.Web maps for it: plain paths of the web's, each the app's to move.
- `Prefetch { get; set; } -> Levee.Web.Prefetch`: How early the browser fetches the page a same-origin link goes to, before it's followed (Speculation Rules). Never a link marked `data-no-prefetch` (or inside one), nor one htmx sends or boosts.
- `RunVite { get; set; } -> bool`: Whether the host runs the web's Vite in Development. Off, it proxies a Vite you run yourself on `LeveeWebOptions.VitePort`.
- `Ui { get; set; } -> string!`: The web's Vite project, relative to its content root.
- `ViewTransitions { get; set; } -> bool`: Whether a swap (a morph, a boosted navigation) and a navigation between pages animate as a view transition, where the browser has them and the reader hasn't asked for less motion. Off, every page and swap changes at once.
- `VitePort { get; set; } -> int`: The port Vite's dev server listens on, which the host proxies; 0 picks a free one as the host starts.
- `ViteStartTimeout { get; set; } -> System.TimeSpan`: How long the host waits for Vite to listen, a first install included, before it refuses to start.

**`Levee.Web.LeveeWebPages`**: The pages a person reads that Levee.Web answers with, each the app's own component, rendered in its own layout: Levee gives it what to say (`LeveePage.State`), where its form posts and the form's antiforgery token. Each is named where the web composes (`AddLeveeWeb(o => o.Pages.SignOut<SignOut>())`), and the call that maps what answers with it refuses to start without it.

- `ConsentRefused<TPage>() -> void`
- `DevelopmentSignIn<TPage>() -> void`
- `SessionUnavailable<TPage>() -> void`
- `SignInFailed<TPage>() -> void`
- `SignOut<TPage>() -> void`

**`Levee.Web.LeveeWebPaths`**: Where the web answers what Levee.Web maps for it, under the web's path base: each a plain path of the web's, never one branded Levee's, and each the app's to move where the web composes (`AddLeveeWeb(o => o.Paths.SignIn = "/login")`). The call that maps one refuses to start with it where it isn't a literal path of the web's own, or another answers it.

- `Assets { get; set; } -> string!`: Where the web's built scripts, styles and images are served outside Development, every path beneath it the build's (it's written to `wwwroot/dist` whatever this is). `/dist` unless the app moves it.
- `Continue { get; set; } -> string!`: Where a sign-in begun from another site takes its one same-site step on, its challenge protected in the address. `/sign-in/continue` unless the app moves it.
- `DevelopmentAssets { get; set; } -> string!`: Where pages reach Vite's dev server in Development, its HMR websocket included, every path beneath it Vite's. `/_vite` unless the app moves it.
- `Guest { get; set; } -> string!`: Where a page links to start a guest (`?returnUrl=` a path of the web's): the provider makes one, with no page. `/guest` unless the app moves it.
- `LiveRecheck { get; set; } -> string!`: Where a live page's browser answers who it's signed in as now. `/live/recheck` unless the app moves it.
- `SignIn { get; set; } -> string?`: Where a browser signs in (`?returnUrl=` a path of the web's, back to it once signed in), and where Levee sends one whose session ended, a live page's included, unless the app names its own page (`LeveeWebPaths.SignInAgain`): the provider's sign-in, or Development's form. `/sign-in` unless the app moves it. Null for a web that signs people in only on its own page (first-party sign-in): no provider sign-in is mapped, and everywhere Levee would send a browser here it sends it to `LeveeWebPaths.SignInAgain`, which `MapLeveeSignIn` then refuses to start without.
- `SignInAgain { get; set; } -> string?`: The app's own sign-in page, where Levee sends a browser whose session ended, or htmx refused as no one (`?returnUrl=` the page it was on, its path base and query with it), in place of the provider's sign-in at `LeveeWebPaths.SignIn`, which stays mapped for the page to link to unless the app sets it null. A browser whose session just ended is no one at the page and every path beneath it, any method, so its steps are laid out as the app's are; anywhere else it's answered as ended. Null, the default, sends the browser to the provider. Read only where the web signs in through a provider (`AddLeveeSignIn`).
- `SignOut { get; set; } -> string!`: Where a web's sign-out posts (the session ended, its tokens revoked, the provider's session ended), and the page whose form posts it, the app's `LeveeWebPages.SignOut`, for a link to reach. `/sign-out` unless the app moves it.

**`Levee.Web.LeveeWebServiceCollectionExtensions`**

- `static AddLeveeWeb(this Microsoft.Extensions.DependencyInjection.IServiceCollection! services, System.Action<Levee.Web.LeveeWebOptions!>? configure = null) -> Microsoft.Extensions.DependencyInjection.IServiceCollection!`: A web: Razor components rendered on the server, statically; antiforgery on every request that isn't a GET, sent by htmx as a header; fragments; and Vite, run by the host in Development and checked at start everywhere else. The platform is reached through `AddLeveeClient`, as the page's caller.

**`Levee.Web.LiveEvent`**: What a live page's stream sends as something changes: a fragment rendered as the page's caller and pushed, which the region following it swaps in (`LiveEvent.Push`); a signal, on which a region fetches itself again (`LiveEvent.Changed`); or HTML made as it streams, which a feed adds to its end (`LiveEvent.Html`).

- `static Changed(Levee.Web.SseEvent event, string? key = null) -> Levee.Web.LiveEvent`: Something changed: a region following `event` (`Live="@NoteEvents.Changed"`) fetches itself again. For a region whose fragment the stream can't render as it is (below).
- `Data { get; } -> string?`: What a signal or HTML carries; null for a push, whose HTML is rendered as it's sent.
- `Event { get; } -> Levee.Web.SseEvent`: The stream's event it's sent as.
- `Fragment { get; } -> Levee.Web.FragmentUrl`: The fragment a push renders; unset for the others.
- `static Html(Levee.Web.SseEvent event, string! html) -> Levee.Web.LiveEvent`: HTML made as the stream goes (a reply as it's written), added to the end of the `HxFeed` following `event`.
- `LiveEvent() -> void`
- `static Push(Levee.Web.SseEvent event, Levee.Web.FragmentUrl fragment) -> Levee.Web.LiveEvent`: `fragment`, a fragment a region fetches (`NoteList.For(tenant)`), rendered on the server as the page's caller each time something changes and sent as `event`'s HTML, which the region following it (`<HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed">`) morphs in: no fetch of its own.

**`Levee.Web.Picture`**: A component's image, as its `<picture>`: AVIF and WebP at the widths the build made, the browser choosing by `Picture.Sizes`, and an `<img>` in its own format with its intrinsic `width` and `height`, so the page keeps its place as it loads. In Development, Vite serves the file as it is, at the same size.

- `AdditionalAttributes { get; set; } -> System.Collections.Generic.IReadOnlyDictionary<string!, object!>?`: The `<img>`'s other attributes (`class`, `id`); never those it writes itself.
- `Alt { get; set; } -> string!`: What it shows, said for a reader who can't see it; `""` for an image that only decorates.
- `Attach(Microsoft.AspNetCore.Components.RenderHandle renderHandle) -> void`
- `Image { get; set; } -> Levee.Web.ComponentImage!`: The image: its component's generated member, `TicketCard.Images.EmptyState`.
- `Picture() -> void`
- `Priority { get; set; } -> bool`: Loaded first, as the page's largest paint (a hero): fetched eagerly, at high priority. Otherwise it loads as it nears the view.
- `SetParametersAsync(Microsoft.AspNetCore.Components.ParameterView parameters) -> System.Threading.Tasks.Task!`
- `Sizes { get; set; } -> string!`: How wide it shows, as `sizes` says it (`(min-width: 40rem) 20rem, 100vw`): the page's width unless it says otherwise.

**`Levee.Web.Prefetch`**: How early a page's links are fetched before they're followed, as Speculation Rules' eagerness says it.

- `Conservative = 1 -> Levee.Web.Prefetch`: As the link is pressed (a pointer down or a touch).
- `Eager = 3 -> Levee.Web.Prefetch`: As soon as the browser judges the link likely to be followed, before any pointer reaches it.
- `Moderate = 2 -> Levee.Web.Prefetch`: As the pointer rests on the link, or it's pressed.
- `None = 0 -> Levee.Web.Prefetch`: Never: a link is fetched as it's followed.

**`Levee.Web.SessionUnavailableState`**: A request whose session couldn't be checked just now, 503, nothing of it lost, and the ways on from it.

- `FinishSignIn { get; } -> string?`: Where a sign-in carrying the browser's guest, still to be answered, finishes, back to the page; null when there's none.
- `SignOut { get; } -> string?`: The sign-out's page, beside `SessionUnavailableState.FinishSignIn`, to start again; null otherwise.
- `TraceId { get; } -> string!`: The request's trace id, as the log has it.
- `TryAgain { get; } -> string?`: The page again, for a GET whose session may answer in a moment; null otherwise.

**`Levee.Web.SignInCodeSent`**: A code sent to an address for a first-party sign-in: the address as sign-in keeps it, until when the code works, and the flow it belongs to.

- `Address { get; init; } -> string!`
- `Expires { get; init; } -> System.DateTimeOffset`
- `Flow { get; init; } -> string!`: The browser's flow the code belongs to: a page with codes for several addresses open names it as it verifies.
- `Kind { get; init; } -> Levee.AddressKind`
- `PerHour { get; init; } -> int`: How many codes an address is sent an hour, to tell everyone alike (never whether this one had its hour's).
- `SignInCodeSent(string! Address, Levee.AddressKind Kind, System.DateTimeOffset Expires, int PerHour, string! Flow) -> void`

**`Levee.Web.SignInFailedState`**: A sign-in that didn't finish, and the ways on from it.

- `FinishSignIn { get; } -> string?`: Where the browser finishes the sign-in of the person who signed in on it before, whose answer never arrived and who now holds what was made here: until they sign in again, or the browser signs out (`SignInFailedState.SignOut`), any other sign-in is refused. Null otherwise.
- `Refused { get; } -> bool`: Refused (the provider's answer, or a browser that came back without its state), 400; else the provider failed, 502.
- `SignOut { get; } -> string?`: The sign-out's page, beside `SignInFailedState.FinishSignIn`; null otherwise.
- `TraceId { get; } -> string!`: The request's trace id, as the log has it.
- `TryAgain { get; } -> string?`: Where the sign-in starts again as it began (an app's own start from its page, a guest's as a guest's); null where the browser's work went to whoever signed in on it before, whose sign-in is `SignInFailedState.FinishSignIn`.

**`Levee.Web.SignOutState`**: The sign-out's page: a form that signs the browser out, whoever is signed in and any sign-in still to finish; or, where the browser was carried here from another site and its one same-site step didn't hold, a link to take it.

- `Continue { get; } -> string?`: The sign-out's same-site step, for the person to take (a link, never followed by itself: a browser that keeps no cookie would follow it forever); null where `SignOutState.SignOut` is the form.
- `SignOut { get; } -> Levee.Web.PostTarget?`: The form that signs out, `<PostForm To="@State.SignOut"><button>Sign out</button></PostForm>`; null where `SignOutState.Continue` is the way on.

**`Levee.Web.SseEvent`**: An event of a live page's stream, by its name: what the stream sends (`LiveEvent.Push(NoteEvents.Changed, ...)`) and what an `HxRegion` follows (`Push="@NoteEvents.Changed"`, or `Live="@NoteEvents.Changed"`). Declare each once, so the page and the stream name the same one.

- `Name { get; } -> string!`
- `SseEvent() -> void`
- `SseEvent(string! name) -> void`

**`Levee.Web.ThemeColor`**: A color role: its value, and its value in dark mode when it changes there.

- `Dark { get; init; } -> string?`
- `Light { get; init; } -> string!`
- `ThemeColor(string! Light, string? Dark = null) -> void`
- `static implicit operator Levee.Web.ThemeColor!(string! light) -> Levee.Web.ThemeColor!`

**`Levee.Web.ThemeVariables`**: The brand's roles as CSS variables, in the layout's `<head>` before `ViteAssets`, so the first paint already has every role.

- `Attach(Microsoft.AspNetCore.Components.RenderHandle renderHandle) -> void`
- `SetParametersAsync(Microsoft.AspNetCore.Components.ParameterView parameters) -> System.Threading.Tasks.Task!`
- `Theme { get; set; } -> Levee.Web.LeveeTheme!`
- `ThemeVariables() -> void`

**`Levee.Web.ToastDetail`**: What a toast says: its `Message`, and its `Kind` as the toast's `data-kind` (info, success, error).

- `Kind { get; init; } -> string!`
- `Message { get; init; } -> string!`
- `ToastDetail(string! Message, string! Kind = "info") -> void`

**`Levee.Web.ViteAssets`**: The web's scripts and styles, in the layout's `<head>`: Vite's dev server in Development, the build's hashed files from its manifest everywhere else. Stylesheets are linked, never injected by a script, so the first paint is styled; an element's module isn't preloaded, since a page loads it only when it shows the tag. It also carries the page's antiforgery token, which htmx sends on every request that isn't a GET, and the browser's speculation rules, which fetch the page a link goes to before it's followed (`LeveeWebOptions.Prefetch`).

- `Attach(Microsoft.AspNetCore.Components.RenderHandle renderHandle) -> void`
- `SetParametersAsync(Microsoft.AspNetCore.Components.ParameterView parameters) -> System.Threading.Tasks.Task!`
- `ViteAssets() -> void`

**`Levee.Web.WebSessionRecord`**: A browser's session as a store keeps it: the version the web chose for it, its sealed state, when it can be dropped, and whether it holds tokens still to revoke, or a refresh's claim (`IWebSessionStore.RevokingAsync`).

- `Expires { get; init; } -> System.DateTimeOffset`
- `Revoking { get; init; } -> bool`
- `State { get; init; } -> System.ReadOnlyMemory<byte>`
- `Version { get; init; } -> string!`
- `WebSessionRecord(string! Version, System.ReadOnlyMemory<byte> State, System.DateTimeOffset Expires, bool Revoking = false) -> void`

**`~override Levee.Web.LiveEvent`**

- `ToString() -> string`

**`~override Levee.Web.SseEvent`**
