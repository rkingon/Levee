# Needs

<!-- generated from each [Brief] in Levee's packages and the tool by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What `dotnet levee brief` prints, as a page: each need an app meets, what to write for it, and where it's documented.
Inside an app, the pinned tool's `dotnet levee brief` is the version the app is on.

The brief lists Levee's shapes, not the app's features: build everything the app needs. A feature the index doesn't
name in its own words (an email, a text message, a payment) is most often a need it does name (a vendor's API over
HTTP, work after a commit); one with no shape at all is still built, from the shapes there are (an operation, a port
and its adapter, a job), and its missing shape named as Levee's gap. Never leave a feature out because the brief
doesn't name it, nor build a framework's kind of shape (a pipeline, a ledger, a dispatcher) around it.

Write each need in the shape it names, as Levee's own code writes it: its types, its names, the project it lives in
and how it's wired, never an equivalent of your own. The build refuses many wrong shapes, not all, so one that
compiles isn't the shape for that. Every public type and member, with its signature and summary, is on the API
page, [API](api.md). Where a page shows too little, read the code it's compiled from before inventing:
`docs/Examples` (an app, a project per role; `Wrong/` is what the build refuses), at this version's tag of https://github.com/rkingon/Levee.

## Index

- [A brand's look (colors, fonts, corners), for one web or several](#a-brands-look-colors-fonts-corners-for-one-web-or-several) → a `LeveeTheme`, rendered by `<ThemeVariables>`
- [A button on each row of a live list (archive it, mark it done, set its status)](#a-button-on-each-row-of-a-live-list-archive-it-mark-it-done-set-its-status) → `dotnet levee generate action`
- [A caller authenticated for a parent (an organization's webhook) that hands work to one of its partitions](#a-caller-authenticated-for-a-parent-an-organizations-webhook-that-hands-work-to-one-of-its-partitions) → an `IParentScopedPrincipal`, its routing read `Level = ScopeLevel.Parent`, `IPartitionClaims`
- [A caller bound to one tenant by its credentials (an API key issued to it)](#a-caller-bound-to-one-tenant-by-its-credentials-an-api-key-issued-to-it) → `IApiKeys` in the scope's write; an `IScopedPrincipal`, its operations `CallerScoped = true`; `.AddLeveeApiKeys()` on the Host's authentication
- [A capability: anything a caller, an agent or a job does](#a-capability-anything-a-caller-an-agent-or-a-job-does) → an `[Operation(name, access)]` record and its handler: `dotnet levee generate operation`
- [A change to an operation clients or queued jobs were built against](#a-change-to-an-operation-clients-or-queued-jobs-were-built-against) → `[Retired("name")]` on the record; `dotnet levee diff`
- [A check that needs the database (a membership row, a lease)](#a-check-that-needs-the-database-a-membership-row-a-lease) → an `IAdmission`, declaring `[Refuses]`: in Application over a port, registered by Composition
- [A drain whose receiver acts on what it's sent (a workflow), or a second destination beside a warehouse](#a-drain-whose-receiver-acts-on-what-its-sent-a-workflow-or-a-second-destination-beside-a-warehouse) → `AddLeveeEvents(name, EventsFrom.Now, ...)` with `o.Filter.On<T>()`
- [A fact the operation itself doesn't say (a trial converted, a quota crossed)](#a-fact-the-operation-itself-doesnt-say-a-trial-converted-a-quota-crossed) → a `[ProductEvent]` record, `context.Track(...)`
- [A form whose input may be refused](#a-form-whose-input-may-be-refused) → `<HxForm Post="@SaveNote.For(tenant)">` to a post fragment answering the form again, 422; `dotnet levee generate form`
- [A job or a process that runs longer than a minute (a search, a report, a backfill's page)](#a-job-or-a-process-that-runs-longer-than-a-minute-a-search-a-report-a-backfills-page) → `new JobOptions(...) { Timeout = ... }`, and `ProcessContext.HeartbeatAsync` in a long step
- [A job that runs as its enqueuer is now (their roles today, not at enqueue)](#a-job-that-runs-as-its-enqueuer-is-now-their-roles-today-not-at-enqueue) → an `IJobPrincipals` in Composition
- [A job whose failure must be recorded (a message marked failed once its sends are spent, a hold released when the work never happened)](#a-job-whose-failure-must-be-recorded-a-message-marked-failed-once-its-sends-are-spent-a-hold-released-when-the-work-never-happened) → `IDiscardedAs<TDiscard>` on the job's operation
- [A job whose vendor send is worthless after a time (a reminder that lands after the appointment)](#a-job-whose-vendor-send-is-worthless-after-a-time-a-reminder-that-lands-after-the-appointment) → `new JobOptions(...) { Deadline = ... }` on `IJobs.EnqueueAsync`
- [A key, a password, a token, or an identifier only the handler reads (a tax id)](#a-key-a-password-a-token-or-an-identifier-only-the-handler-reads-a-tax-id) → `[Secret]` on the property
- [A later query in the same operation must see its own pending writes, or a handler answers what the save writes (a root's new Version)](#a-later-query-in-the-same-operation-must-see-its-own-pending-writes-or-a-handler-answers-what-the-save-writes-a-roots-new-version) → `IFlush.FlushAsync`, never `SaveChanges`
- [A library that keeps tables of its own (OpenIddict, an identity store)](#a-library-that-keeps-tables-of-its-own-openiddict-an-identity-store) → `[SeparateContext("Library")]`, registered with `AddLeveeSeparateContext<T>`
- [A limit on how often something is done (lookups per hour, invitations per day)](#a-limit-on-how-often-something-is-done-lookups-per-hour-invitations-per-day) → `[Quota(name, By, Limit, WindowSeconds)]` on the operation, `Member = nameof(...)` to count by an input's value
- [A live screen](#a-live-screen) → `IChangeSignals.RaiseAsync` in the write, `WatchAsync` in the subscription; an `ISubscription<TItem>` and its `ISubscriptionHandler`; in a web, `LeveeClient.Live(subscription, LiveEvent.Push(...))` and `<HxLive>`
- [A nightly run over thousands of rows](#a-nightly-run-over-thousands-of-rows) → Oxbow's `AddPeriodicJob`, sending an operation that starts an `IProcess<TInput>` per tenant
- [A page or route reached by a link that carries its own token (a note's share link, a receipt opened from an email)](#a-page-or-route-reached-by-a-link-that-carries-its-own-token-a-notes-share-link-a-receipt-opened-from-an-email) → a Projection route whose delegate makes the token a principal; never a `SystemPrincipal` with the token in the input
- [A part of a page that shows what the platform answers, which htmx fetches, posts to or refreshes](#a-part-of-a-page-that-shows-what-the-platform-answers-which-htmx-fetches-posts-to-or-refreshes) → `@inherits Fragment<TData>`, `LoadAsync`, the markup reading `Data`; `[Fragment("/{tenant}/notes/list")]` on a component; `<HxRegion Get="@NoteList.For(tenant)">`
- [A public API of the app's own design (routes, versions)](#a-public-api-of-the-apps-own-design-routes-versions) → `MapLeveeApi` in a Projection, each route returning its operation; `AddLeveeOpenApi`
- [A read that's costly to answer and asked again (a dashboard, a price list, a report)](#a-read-thats-costly-to-answer-and-asked-again-a-dashboard-a-price-list-a-report) → `[Cached(Seconds = n)]` on the read's operation
- [A record of how every operation ended, a refusal included](#a-record-of-how-every-operation-ended-a-refusal-included) → an `IOperationOutcome`, keeping what it keeps through an operation
- [A record that outlives the operation's rollback (an attempt kept when what it tried fails)](#a-record-that-outlives-the-operations-rollback-an-attempt-kept-when-what-it-tried-fails) → an internal operation a Composition class sends through the `Dispatcher`, behind an interface the handler takes
- [A rule across several rows that concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer](#a-rule-across-several-rows-that-concurrent-changes-mustnt-break-a-team-keeps-a-lead-or-work-split-across-workers-where-a-row-lock-looks-like-the-answer) → the rule a method of the one `IAggregateRoot` whose child rows those are, whose version every change moves; one job per item through `IJobs.EnqueueAsync(..., new JobOptions(Unique: true))`, its handler checking what's persisted, not a row lock
- [A tenant's server that takes OAuth tokens, registered by the tenant (a client issued and revoked in its scope)](#a-tenants-server-that-takes-oauth-tokens-registered-by-the-tenant-a-client-issued-and-revoked-in-its-scope) → `IRegisteredClients` in the scope's write
- [A test of a vendor's webhook, posting what the vendor would](#a-test-of-a-vendors-webhook-posting-what-the-vendor-would) → `LeveeStandardWebhook.Delivery(path, secret, body, eventId)` with the Host's test client
- [A test of the pipeline as production runs it](#a-test-of-the-pipeline-as-production-runs-it) → `LeveePostgres.StartAsync` (Levee.Testing)
- [A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format: a serial number, a registration)](#a-value-with-rules-of-its-own-an-email-address-a-postcode-a-typed-id-a-code-or-identifier-with-a-fixed-format-a-serial-number-a-registration) → `[ValueObject(typeof(string), Pattern = ...)]` in Kernel, its converter the check
- [A vendor call that acts once per send the app decides on (a charge each billing period, a message each event that calls for one)](#a-vendor-call-that-acts-once-per-send-the-app-decides-on-a-charge-each-billing-period-a-message-each-event-that-calls-for-one) → `IExternalEffects`; `[ProviderAction("name", Acts.ByKey)]` keyed `WithIdempotencyKey(sendId)`: each intended send its own stable key in the job's input (the subscription and its billing period, the event's id); the entity's id alone only for an action meant once per entity, ever; `[SendId]` where it's carried
- [A vendor call that's billed per request, and a record of each to reconcile against the vendor's invoice](#a-vendor-call-thats-billed-per-request-and-a-record-of-each-to-reconcile-against-the-vendors-invoice) → `IBilledSends.ListAsync(from, to, ct)` in a handler: Levee.Http records each billed send itself; `[ProviderAction(..., Billed = true)]`: each send recorded before it leaves
- [A vendor credential chosen per call (a tenant's own key, the platform's), where the vendor reads it: a bearer token, a header or several together, the query, or a segment of the URL's path](#a-vendor-credential-chosen-per-call-a-tenants-own-key-the-platforms-where-the-vendor-reads-it-a-bearer-token-a-header-or-several-together-the-query-or-a-segment-of-the-urls-path) → `WithCredential(ProviderCredential.Bearer(connection, token))`, `.Header`, `.Query`, or `.Path`; `.Headers(connection, (name, value), ...)`; a tenant's own: `Sealed<TCredential>` on the app's aggregate
- [A vendor that reads an action's idempotency key from a query parameter or a member of the body, not a header](#a-vendor-that-reads-an-actions-idempotency-key-from-a-query-parameter-or-a-member-of-the-body-not-a-header) → `[ProviderAction(..., Acts.ByKey, KeyQuery = "...")]` or `KeyMember = "..."`
- [A vendor token the app exchanges itself, per connection (its connections in its own database, so not one registration's client credentials), had again when the vendor refuses it](#a-vendor-token-the-app-exchanges-itself-per-connection-its-connections-in-its-own-database-so-not-one-registrations-client-credentials-had-again-when-the-vendor-refuses-it) → `WithCredential(exchange)` and `reply.CredentialRefused()`: Levee refetches and resends once, linked
- [A vendor whose API takes a bearer token the app's own client id and secret are exchanged for (OAuth 2.0 client credentials)](#a-vendor-whose-api-takes-a-bearer-token-the-apps-own-client-id-and-secret-are-exchanged-for-oauth-20-client-credentials) → `AddLeveeClientCredentials<TSettings>(settings => new ClientCredentials(...))` on the provider
- [A vendor's API over HTTP](#a-vendors-api-over-http) → a URL a tenant gives: `TenantEndpoint` on the connection, sent through `AddLeveeEndpointProvider`; a `[Provider("name")]` class taking `ProviderClient<itself>`; `dotnet levee generate adapter`
- [A vendor's callback answered with what an operation returns (a synchronous webhook)](#a-vendors-callback-answered-with-what-an-operation-returns-a-synchronous-webhook) → the caller delegate verifying `Request.LeveeRawBodyAsync(maxBytes, ct)`, the route's `LeveeBody<T>` the same bytes
- [A vendor's deliveries kept before they're answered, processed as the connection, each write once, and replayed when they didn't process](#a-vendors-deliveries-kept-before-theyre-answered-processed-as-the-connection-each-write-once-and-replayed-when-they-didnt-process) → `IInboundDeliveries.ListAsync` and `ReplayAsync` in a handler; `o.PolledBy<TPoll>(every)`; `AddLeveeInbound<TSource, TRecord>(name, o => o.Connect = ...)` where the app composes
- [A vendor's webhook (a signed callback: an inbound text, a payment's event)](#a-vendors-webhook-a-signed-callback-an-inbound-text-a-payments-event) → `o.ConnectFrom<TRoot, TKey>(...)`: the webhook key sealed on the connection's root; an `IInboundSource<TRecord>`, registered with `AddLeveeInbound`; `MapLeveeWebhook<TSource>("/webhooks/<vendor>/{connection}")` in the Host
- [A webhook's delivery written once across an organization's projects, and its conversation kept in the project it began in](#a-webhooks-delivery-written-once-across-an-organizations-projects-and-its-conversation-kept-in-the-project-it-began-in) → `IPartitionClaims` in the partition's write, `FindAsync` in the parent-level read
- [A write a client may send again (a lost answer, a retry)](#a-write-a-client-may-send-again-a-lost-answer-a-retry) → its `Idempotency` on `[Operation]`, an `Idempotency-Key` on the send
- [A write derived from a root it only read (a summary, a recompute), which an older one mustn't land over](#a-write-derived-from-a-root-it-only-read-a-summary-a-recompute-which-an-older-one-mustnt-land-over) → `IReadVersionedOperation<TId>` (`ReadRootId`, `ReadVersion`, `ReadInputs` with `HasInputs`)
- [Agents calling the platform's operations as tools](#agents-calling-the-platforms-operations-as-tools) → `.WithLeveeOperations()` on the app's MCP server builder
- [An adapter's own setup (a provider's typed client, its options, a vendor's SDK)](#an-adapters-own-setup-a-providers-typed-client-its-options-a-vendors-sdk) → an internal static `[AdapterSetup]` method in the Adapter project
- [An agent's tools, or a client's list of operations, showing only what its caller may call](#an-agents-tools-or-a-clients-list-of-operations-showing-only-what-its-caller-may-call) → `ListsAsync` on the app's `IAccessPolicy`
- [An edit two people may make at once](#an-edit-two-people-may-make-at-once) → `IVersionedOperation<TId>` (`RootId`, `ExpectedVersion`)
- [An event a response raises in the browser, which an element listens for](#an-event-a-response-raises-in-the-browser-which-an-element-listens-for) → `HxEvent<TDetail>` declared once, raised with `Response.Trigger(...)`
- [Another service, a CLI or a web calling the platform](#another-service-a-cli-or-a-web-calling-the-platform) → `AddLeveeClient(...)`, then `LeveeClient.SendAsync(operation)`; `LeveeDeviceSignIn` on a device
- [Data about a person (a name, a phone number, an email)](#data-about-a-person-a-name-a-phone-number-an-email) → `[Personal]` on the property
- [Data that belongs to one tenant (a team, an account)](#data-that-belongs-to-one-tenant-a-team-an-account) → `IScopedOperation.ScopeKey`, each table under `LeveeSchema.Isolation`
- [Everything since a client last asked (a sync, an export, a partner's poll), none of it missed, even a row whose transaction commits late](#everything-since-a-client-last-asked-a-sync-an-export-a-partners-poll-none-of-it-missed-even-a-row-whose-transaction-commits-late) → `HasFeed()` on the entity, `query.AfterAsync(cursor, take, ct)`
- [Field descriptions kept in one vocabulary, not repeated on each member, and a number's unit](#field-descriptions-kept-in-one-vocabulary-not-repeated-on-each-member-and-a-numbers-unit) → `[property: Unit("USD")]` on a number or a list of numbers, `[Unit("USD")]` on a numeric value object; `[assembly: Vocabulary(typeof(Terms))]` in Contracts
- [One of several adapters, chosen at run time by name (a launcher per workbench)](#one-of-several-adapters-chosen-at-run-time-by-name-a-launcher-per-workbench) → `[Port(Many = true)]`, taken as `IAdapters<TPort>`
- [Pages a browser shows (a marketing site, the app, an admin)](#pages-a-browser-shows-a-marketing-site-the-app-an-admin) → a Web project: `AddLeveeWeb()`, `MapLeveeWeb<App>()`, its endpoints sending through `LeveeClient`
- [Product analytics: what every caller did, without instrumenting each screen](#product-analytics-what-every-caller-did-without-instrumenting-each-screen) → `AddLeveeEvents(name, EventsFrom.Beginning, sp => drain, o => ...)` with an `IEventDrain`
- [Recompute or migrate every row, without flooding the queue](#recompute-or-migrate-every-row-without-flooding-the-queue) → `context.EachPageAsync(...)` in a process, each page an operation answering an `IPageQueued<TCursor>`
- [Rows that belong to something above the tenant (an organization's members and vendor connections, read by each of its projects)](#rows-that-belong-to-something-above-the-tenant-an-organizations-members-and-vendor-connections-read-by-each-of-its-projects) → `EnableScopeParents` and `EnableScopeParentIsolation`, in a migration
- [Script a page runs in the browser (a picker, a relative time, a menu)](#script-a-page-runs-in-the-browser-a-picker-a-relative-time-a-menu) → `ui/src/elements/x-name.ts`: `export default class XName extends LeveeElement`
- [Seeing what the platform serves (every operation, its input, result and errors)](#seeing-what-the-platform-serves-every-operation-its-input-result-and-errors) → `dotnet levee catalog`
- [Settings: a vendor's address and key, a limit, a feature's switch](#settings-a-vendors-address-and-key-a-limit-a-features-switch) → `[Settings("Section")]` on a sealed record, taken by constructor
- [Signing in while developing, before the app's identity provider is wired: a web, curl, an MCP client, a test over HTTP](#signing-in-while-developing-before-the-apps-identity-provider-is-wired-a-web-curl-an-mcp-client-a-test-over-http) → `AddLeveeDevelopment()` on the Host, `AddLeveeDevelopmentSignIn(fields)` on a web, Development only; `dotnet levee token sub=... tenant=...`, or `LeveeDevelopmentToken.For(...)` in a test
- [Signing people in, in production (staff, members, customers: a password, a passkey, an external login)](#signing-people-in-in-production-staff-members-customers-a-password-a-passkey-an-external-login) → a guest: `o.SignIn.Guests(...)`; an external provider: OpenID Connect in a web, `AddJwtBearer` in the Host; `AddLeveeIdentity` and `MapLeveeIdentity` in the Host; `LeveeIdentitySetup` in the Tool; `AddLeveeSignIn` and `MapLeveeSignIn` in a web; `[SignedIn]` on the app's principal records
- [Something from outside the application (data, a vendor, a store)](#something-from-outside-the-application-data-a-vendor-a-store) → `[Port]` on an interface in Application, `[Adapter("name")]` on each implementation
- [State with rules of its own (an order, an account)](#state-with-rules-of-its-own-an-order-an-account) → an `IAggregateRoot` in Domain, saved through an `IRepository<TAggregate>` port
- [The app's database (the app's role, the jobs role, a Tool's owner), over verified TLS](#the-apps-database-the-apps-role-the-jobs-role-a-tools-owner-over-verified-tls) → `LeveeDataSource.Create(configuration, environment, "app")` where the app composes
- [The app's own facts about an operation (which agent may call it, a feature it belongs to)](#the-apps-own-facts-about-an-operation-which-agent-may-call-it-a-feature-it-belongs-to) → an attribute of the app's own, marked `[OperationMetadata]`
- [Third-party apps (an MCP connector) acting for a member, with their consent](#third-party-apps-an-mcp-connector-acting-for-a-member-with-their-consent) → `o.ThirdPartyClients()`, `.LeveeResource(...)`, `IConsents`
- [Who changed a record, and when](#who-changed-a-record-and-when) → `IAggregateHistory.OfAsync(id, ct)` in a handler
- [Who may do what](#who-may-do-what) → the app's one `IAccessPolicy`, in Composition; `IInvitations` in the partition's write, `Joins = Join.Invited` on the invitee's; an `IMemberPrincipal`, its roles in `LeveeOptions.Membership`; `IMemberships` in the partition's write; an `IParentScopedOperation`, `Level = ScopeLevel.Parent`; `[Operation(..., Joins = Join.Found)]` on the founding write
- [Work after a commit (an email, a vendor call, an integration event)](#work-after-a-commit-an-email-a-vendor-call-an-integration-event) → `IJobs.EnqueueAsync(operation, ...)` from the handler; `AddLeveeOxbow(jobs, o => ...).AddLeveeJobs()` where the app composes
- [Work that runs for minutes, or resumes where it stopped (an agent's turn, a backfill)](#work-that-runs-for-minutes-or-resumes-where-it-stopped-an-agents-turn-a-backfill) → an `IProcess<TInput>`, started with `IJobs.StartAsync`

## Every need

### A brand's look (colors, fonts, corners), for one web or several

- `LeveeTheme`: A LeveeTheme, every role required, rendered by &lt;ThemeVariables Theme="..." /> in the layout's head before &lt;ViteAssets />. Markup names a thing's role (bg-primary, text-muted-foreground, rounded-card), never a palette color or raw value; one stylesheet serves every brand, each a LeveeTheme. An app's own role goes in Colors, mapped in its main.css. ([Webs: Styles and the theme](../web.md#styles-and-the-theme))

### A button on each row of a live list (archive it, mark it done, set its status)

- `dotnet levee generate action`: Start from dotnet levee generate action Archive --on Notes --operation ArchiveNote, over a page generate live wrote: a post fragment sending the operation as the page's caller, its input from the route, the row (its id, and the Version the reader saw, into whichever member an IVersionedOperation's ExpectedVersion reads) and --set, answering the list read again, as the stream pushes it; a stale version or refusal answers that list, 422, why above it. The &lt;HxButton Post="@Archive.For(Tenant, item.Id, item.Version)"> goes in the list's row, so each push renders the row's current version. ([Webs: Actions on a live list's rows](../web.md#actions-on-a-live-lists-rows))

### A caller authenticated for a parent (an organization's webhook) that hands work to one of its partitions

- `IParentScopedPrincipal`: An IParentScopedPrincipal (ParentKey from authentication, never the input), made where the app authenticates: the database holds its partition's operations to partitions under that parent (scope.parent otherwise), its routing read [Operation(..., Level = ScopeLevel.Parent)], and IPartitionClaims dedupes and routes across its partitions. ([Security: Work handed from a parent to one of its partitions](../security.md#work-handed-from-a-parent-to-one-of-its-partitions))

### A caller bound to one tenant by its credentials (an API key issued to it)

- `IApiKeys`: IApiKeys in a scope's write (Effects.Write, Idempotency.Conflicts): IssueAsync(operation.Id, access words, expiresAt) answers the key once, as the contract's result, the key [property: Secret]; RevokeAsync(id) from a scope's write, ListAsync() from its read, never [Cached]. Its caller is a [SignedIn(Caller.Client)] record (string Subject, string ScopeKey, IReadOnlySet&lt;string> Access), an IAccessLimitedPrincipal held to its access words and scope key. ([Sign-in: API keys](../sign-in.md#api-keys))
- `IScopedPrincipal`: An IScopedPrincipal, made where the app authenticates, and operations declared CallerScoped = true: they run in its scope, so the input can't name another. ([LEVEE106](../rules.md#levee106-every-operation-declares-its-scope))
- `LeveeApiKeys`: AddLeveeIdentity(...).AddLeveeApiKeys(), or AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys() without Levee.Identity; app.UseAuthentication() before MapLeveeOperations(http => LeveeSignIn.Principal(http.User)). ([Sign-in: API keys](../sign-in.md#api-keys))

### A capability: anything a caller, an agent or a job does

- `[Operation]`: An operation: a record in Contracts marked [Operation(name, access)], implementing IOperation&lt;TResult>, handled by one internal IOperationHandler in Application. `dotnet levee generate operation` writes both, and its test. ([Operations & the pipeline: An operation](../operations.md#an-operation))

### A change to an operation clients or queued jobs were built against

- `[Retired]`: A member removed from a contract's record leaves its name retired on it, [Retired("score")], so nothing takes it again with another shape; a new shape is a new member under a new name. ([Clients, catalog & MCP: A retired name](../clients.md#a-retired-name))
- `dotnet levee diff`: Keep the old shape beside the new rather than strand them (a member added with a default, a new operation beside the one it replaces). `dotnet levee diff` (and `check`) fails on every change catalog.json doesn't record, naming each stranding a client, queued job or kept answer, with its fix; record the change with `dotnet levee catalog --write`, in the same change, where it's reviewed. ([Clients, catalog & MCP: What strands whom](../clients.md#what-strands-whom))

### A check that needs the database (a membership row, a lease)

- `IAdmission`: An IAdmission, run in the operation's transaction before its handler, declaring its refusals with [Refuses]: in Application when it reads through a port (internal, registered by Composition, named in Application's InternalsVisibleTo), in Composition when it reads nothing of the app's. It decides; it sends, enqueues or calls nothing. ([LEVEE117](../rules.md#levee117-a-check-decides-it-doesnt-act))

### A drain whose receiver acts on what it's sent (a workflow), or a second destination beside a warehouse

- `LeveeEventsOxbowBuilderExtensions`: Another AddLeveeEvents(name, EventsFrom.Now, ...) with a filter of its own (o.Filter.Committed().On&lt;CreateInvoice>()): each drain has its own cursor, buffer and losses, starts where told, and takes what its filter selects. ([Product events: Several drains](../events.md#several-drains))

### A fact the operation itself doesn't say (a trial converted, a quota crossed)

- `[ProductEvent]`: A [ProductEvent] record in Contracts, its members in the contract language, tracked from the handler with context.Track(new TrialConverted(...)): in a write it commits with the audit; a rollback sends nothing. Only for what no operation says: never one restating its operation (InvoiceIssued beside invoices.issue), nor a first (First Invoice Sent), which the warehouse reads as a subject's earliest event of that kind, with no table of milestones; never a name and a bag of properties. ([LEVEE119](../rules.md#levee119-a-product-event-is-declared-never-improvised))

### A form whose input may be refused

- `LeveeResults`: &lt;HxForm Post="@SaveNote.For(Tenant)"> around the fields, posting to a post fragment (its [Parameter]s the route's values and the form's fields) sending the operation in LoadAsync: refused by the platform (ErrorKind.Validation) or the web (return Refuse("text", "Write something first.")), it renders the form again under @if (Refused is not null), 422, each error beside its field (Refused.For("text"), aria-invalid="true", aria-describedby), swapped in place, focused; any other failure fails the render (the layout's &lt;levee-failure>). A post sending nothing refuses with Http.Refuse("text", "..."). An app's own endpoint answers LeveeResults.Invalid&lt;TForm>(...) alike. ([Webs: Failures and 422](../web.md#failures-and-422))
- `dotnet levee generate form`: Start from dotnet levee generate form NewNote --operation CreateNote --on Notes: a post fragment, NewNote (Fragment&lt;TResult>), sending the operation as the page's caller, its input from the route, --set and a field per member the reader types (refused beside it if it doesn't parse), each named by the platform's key for its member; refused, it answers its form again, 422, input kept, each error beside its field, &lt;levee-focus> on the first; done, it raises NewNoteEvents.Sent (an HxEvent&lt;NewNoteSent> for an element) and a toast, and answers a fresh form. The page holds &lt;NewNoteForm Tenant="@Tenant" />. ([Webs: Failures and 422](../web.md#failures-and-422))

### A job or a process that runs longer than a minute (a search, a report, a backfill's page)

- `JobOptions`: new JobOptions(...) { Timeout = TimeSpan.FromMinutes(&lt;n>) } on IJobs.StartAsync or IJobs.EnqueueAsync, and context.HeartbeatAsync(ct) inside a step computing for minutes without sending. Never Oxbow's JobTimeout raised for every job on the node. ([Jobs & processes: A job's timeout](../jobs.md#a-jobs-timeout))

### A job that runs as its enqueuer is now (their roles today, not at enqueue)

- `IJobPrincipals`: An IJobPrincipals in Composition, turning each job's stored JobPrincipal back into the app's principal; one restored as someone else cancels the job. ([Jobs & processes: An operation as a job](../jobs.md#an-operation-as-a-job))

### A job whose failure must be recorded (a message marked failed once its sends are spent, a hold released when the work never happened)

- `IDiscardedAs<TDiscard>`: IDiscardedAs&lt;TDiscard> on the job's operation (Effects.Write), Discarded(JobDiscarded discarded) making an internal Effects.Write operation of its scope kind from the input and end codes (discarded.End, discarded.ErrorCode, discarded.MayHaveReached): Levee records the end and sends it once, as the job's caller in its scope. Never a catch in the handler or the app's own sweep over stuck rows. ([Jobs & processes: A job that ends unfinished](../jobs.md#a-job-that-ends-unfinished))

### A job whose vendor send is worthless after a time (a reminder that lands after the appointment)

- `JobOptions`: new JobOptions(...) { Deadline = &lt;when> } on IJobs.EnqueueAsync: past it the job doesn't run and Levee.Http hands the transport nothing that changes the vendor (job.deadline_passed), checked before the billed record and every attempt. Never the handler's own time check before the send, which a backoff or slow record outlasts. ([Jobs & processes: A job's deadline](../jobs.md#a-jobs-deadline))

### A key, a password, a token, or an identifier only the handler reads (a tax id)

- `[Secret]`: [Secret] on the property ([property: Secret] on a positional record), on an input of any type, value objects included: the handler reads it as sent; write-only in every schema, [secret] in the audit, outcomes and events, no unkeyed digest kept, a job or step carrying one sealed (AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = ...), over a key ring every node shares, UniqueKeySecret 32+ random bytes from a [Secret] setting: the Host won't start without it), and answered only by the write issuing it. Its value object's converter is unchanged; the mark is the member's. ([Security: Redaction](../security.md#redaction))

### A later query in the same operation must see its own pending writes, or a handler answers what the save writes (a root's new Version)

- `IFlush`: IFlush, taken by the handler or the adapter: pending writes go out in the open transaction, which the dispatcher still commits. A handler answering what the database writes (a versioned edit answering the root's new Version, which the caller's next edit is held to) flushes before reading it: unflushed, it answers the starting version and the next edit is refused store.stale. Never SaveChanges. ([LEVEE004](../rules.md#levee004-only-the-dispatcher-saves-and-commits))

### A library that keeps tables of its own (OpenIddict, an identity store)

- `[SeparateContext]`: A separate context marked [SeparateContext("Library")], registered with AddLeveeSeparateContext&lt;T>: outside every operation, mapping only that library's entities, so two libraries (OpenIddict's, ASP.NET Core Identity's) are two contexts. The app's code never holds one: what it needs of the store is a port. ([Postgres & RLS: Outside an operation](../postgres.md#outside-an-operation))

### A limit on how often something is done (lookups per hour, invitations per day)

- `[Quota]`: [Quota("lookups", By = QuotaBy.Subject, Limit = 100, WindowSeconds = 3600)] on the operation: counted atomically with its write, refused quota.exceeded past the limit; By = QuotaBy.Member, Member = nameof(Address) counts by an input's value (sign-ups per address), kept under a keyed digest. Never a count then an insert, nor a reservation in an admission. ([Operations & the pipeline: A quota](../operations.md#a-quota))

### A live screen

- `IChangeSignals`: The changing operation raises a signal (RaiseAsync), delivered only if it commits; the subscription's handler watches (WatchAsync) and reads again. A signal is a kind and a key, never the data. ([Subscriptions: Following changes](../subscriptions.md#following-changes))
- `ISubscription<TItem>`: A subscription: an ISubscription&lt;TItem> declared like an operation, its ISubscriptionHandler streaming items as they change, as server-sent events. Holding no transaction, it reads through operations. ([Subscriptions](../subscriptions.md))
- `LeveeLive`: Start from dotnet levee generate live &lt;Page> --from &lt;Subscription> (given a list operation taking its input), which writes it all with its test. One stream per page: an endpoint answering LeveeClient.Live(subscription, LiveEvent.Push(NoteEvents.Changed, NoteList.For(tenant))), rendering the fragment as the page's caller on each change and pushing it; the page's &lt;HxLive Stream="..."> wraps a &lt;HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed"> holding its first paint (&lt;NoteList Tenant="@Tenant" />), morphing in each push, one SseEvent (new("notes")) for both. LiveEvent.Changed and Live="@..." instead where the stream can't render the region's fragment (it reads the page's query). ([Webs: Live pages](../web.md#live-pages))

### A nightly run over thousands of rows

- `IProcess<TInput>`: An Oxbow periodic job (AddPeriodicJob, in Composition) whose worker sends an internal, platform operation as a SystemPrincipal; that operation starts an IProcess&lt;TInput> per tenant, so each retries and resumes on its own. Never a hosted loop, which runs on every node. ([Jobs & processes: Scheduled work](../jobs.md#scheduled-work))

### A page or route reached by a link that carries its own token (a note's share link, a receipt opened from an email)

- `LeveeProblems`: A Projection route whose caller is a delegate the Host or Composition supplies (MapSharedNote(http => ...)): it verifies the token and makes a principal scoped to what it opens (an IScopedPrincipal naming that one record), which the policy grants that one thing. Never a route sending an operation as a SystemPrincipal or AnonymousPrincipal with the token in its input for its handler (LEVEE045 in a Host): only sign-in, declared [Operation(..., SignsIn = true)], sends a credential in its input. ([LEVEE021](../rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes))

### A part of a page that shows what the platform answers, which htmx fetches, posts to or refreshes

- `Fragment<TData>`: A Razor component: @inherits Fragment&lt;IReadOnlyList&lt;NoteView>>, protected override Task&lt;Result&lt;IReadOnlyList&lt;NoteView>>> LoadAsync(CancellationToken ct) => Platform.SendAsync(new ListNotes(Tenant), ct); the markup reads Data, loaded before the one render, never null. A failure is answered as .OrFail() is; a post fragment's validation failure (or return Refuse("text", "...")) is its form's Refused, 422. Never an awaiting OnInitializedAsync (LEVEE036); a component that sends nothing works in OnInitialized. ([Webs: Fragments](../web.md#fragments))
- `[Fragment]`: A Razor component marked @attribute [Fragment("/{tenant}/notes/list")] (Method = FragmentMethod.Post for a form's or button's), each {name} a [Parameter] of that name; it loads before rendering, as Fragment&lt;TData> above, through an @inject'ed LeveeClient Platform; MapLeveeWeb maps it. Levee.Web's components wire it to the build's URL, NoteList.For(tenant): &lt;HxRegion Get="@NoteList.For(Tenant)" Live="@NoteEvents.Changed"> fetches into itself, &lt;HxForm Post="@SaveNote.For(Tenant)"> posts, answered in place, &lt;HxButton Post="@..."> sends one thing, morphing its region. No hx-get, hx-post, hx-target, hx-trigger or hx-swap by hand. ([Webs: Fragments](../web.md#fragments))

### A public API of the app's own design (routes, versions)

- `LeveeApiEndpointRouteBuilderExtensions`: A Projection project: MapLeveeApi(prefix, caller, document) groups the routes, each a minimal-API handler returning the operation it sends, built from its path, query and LeveeBody&lt;T>, answered by the dispatcher (.Created(...) for a 201, .Translates(...) for a code kept for old clients); the caller a delegate the Host or Composition supplies (MapX(http => ...)); AddLeveeOpenApi(document) documents it. A route sending several operations is hand-written, through the Dispatcher, failing through LeveeProblems. ([Clients, catalog & MCP: A public API](../clients.md#a-public-api))

### A read that's costly to answer and asked again (a dashboard, a price list, a report)

- `[Cached]`: [Cached(Seconds = 60)] on the read's [Operation] record: the dispatcher keeps its result per caller in the scope's partition until a write there commits or the seconds pass; Shared = true where it doesn't depend on who asks; AcrossScopes = true too on an Unscoped read no tenant owns (a market rate): one result for all, kept its seconds. No cache, key or invalidation in the handler. ([Caching: You write](../caching.md#you-write))

### A record of how every operation ended, a refusal included

- `IOperationOutcome`: An IOperationOutcome, told after each operation's unit of work commits or rolls back, the input and a success's Result redacted as in the audit, within LeveeOptions.OutcomeTimeout; it keeps anything by dispatching its own operation. ([Operations & the pipeline: How an operation ended](../operations.md#how-an-operation-ended))

### A record that outlives the operation's rollback (an attempt kept when what it tried fails)

- `Dispatcher`: An internal operation, sent through the Dispatcher by a Composition class implementing an Application interface the handler takes, as a SystemPrincipal it makes there, who caused it (context.Principal.Subject) a field of its input: it commits in its own unit of work, whether or not its caller does. A billed vendor send's record is Levee's (Billed = true), never this. ([Operations & the pipeline: A record that outlives its operation's rollback](../operations.md#a-record-that-outlives-its-operations-rollback))

### A rule across several rows that concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer

- `IAggregateRoot`: The rows the rule is about are child rows of one aggregate (a team's members, HasMany(t => t.Members) on the team), the rule a method of its root that refuses the change (Team.StepDown: Error.Conflict when no other lead is left). A change to any child writes the root's row, so of two concurrent changes to two members one is refused as store.stale, and tried again it reads the first's result and the rule refuses it. Not a `for update` in an adapter, raw SQL that a renamed column breaks only at run time; with each row an aggregate of its own, two changes to two rows both commit. ([Aggregates: A rule across rows, without a row lock](../aggregates.md#a-rule-across-rows-without-a-row-lock))
- `IJobs`: One job per item, enqueued by the run's operation, its result checked (var enqueued = await jobs.EnqueueAsync(new IssueBill(tenant, id), new JobOptions(Unique: true), ct); if (!enqueued.IsSuccess) return enqueued.Error;), each a transaction changing one aggregate, held to its version: Oxbow spreads them across workers and retries each alone. Unique skips only a job equal to one still to run, so the job's handler checks what's persisted (the bill already issued) first. Not a worker claiming a batch with `for update skip locked`. ([Aggregates: A rule across rows, without a row lock](../aggregates.md#a-rule-across-rows-without-a-row-lock))

### A tenant's server that takes OAuth tokens, registered by the tenant (a client issued and revoked in its scope)

- `IRegisteredClients`: IRegisteredClients in a scope's write (Effects.Write, Idempotency.Conflicts): IssueAsync(operation.Id, access words) answers the client id and its secret once, as the contract's result, the secret [property: Secret]; RevokeAsync(id) from a scope's write, ListAsync() from its read, never [Cached]. Its token, from connect/token by client credentials, is a [SignedIn(Caller.Client)] record's, as an API key's is. ([Sign-in: Registered clients](../sign-in.md#registered-clients))

### A test of a vendor's webhook, posting what the vendor would

- `LeveeStandardWebhook`: LeveeStandardWebhook.Delivery("/webhooks/&lt;vendor>/&lt;connection>", secret, body, eventId) sent with the Host's test client: through MapLeveeWebhook, verified, kept and processed as in production; the test waits for what processing committed. A source signed otherwise is posted as its vendor documents, against the vendor's published vector. ([A vendor's deliveries: Testing it](../inbound.md#testing-it))

### A test of the pipeline as production runs it

- `LeveePostgres`: The scaffold's PipelineFixture: the Host's composition (WebApplicationFactory&lt;Entry>) on LeveePostgres.StartAsync, migrated as owner, connected as the app's role, held to row-level security. Each test sends operations through the Dispatcher as a principal in its own tenant; an adapter is tested over a fake of its vendor's wire. The Host's logs go to the test's output (TestOutputLogs). A vendor a job or process calls is faked in the fixture's Host, which works the queue; a process's test interrupts it and asserts it resumed there. ([Testing](../testing.md))

### A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format: a serial number, a registration)

- `[ValueObject]`: A value object in Kernel with its own converter, declared [ValueObject(typeof(string))] so every schema shows its scalar; a fixed format is declared on it, [ValueObject(typeof(string), Pattern = "^[A-Z0-9]{8}$")], its converter refusing a mismatch, so no handler checks it. ([Value objects: You write](../value-objects.md#you-write))

### A vendor call that acts once per send the app decides on (a charge each billing period, a message each event that calls for one)

- `IExternalEffects`: OnceAsync("&lt;effect>", operation.SendId, act, landed, ct) in an External handler, outside Levee.Http. ([Jobs & processes: An effect done once](../jobs.md#an-effect-done-once))
- `[ProviderAction]`: [ProviderAction("name", Acts.ByKey)], keyed by a send id it takes as a [SendId] parameter: WithIdempotencyKey(sendId). The key names each distinct send the app means: give each intended send its own stable key, made of what durably names it (the subscription and its billing period, the id of the event that calls for a message) and copied into the input of the job that sends by the operation that decides to send, so every rerun of one send repeats it (a job's retry, a run after a crash) and the next send gets its own; context.NewId() only in an operation that runs once, held by an idempotency key (its caller's, or the one a process's step sends it under); the entity's id alone only for an action meant once per entity, ever. ([Vendor calls: What a key names](../providers.md#what-a-key-names))
- `[SendId]`: On the send id's parameter of the port, the keyed action and each method between, each passing its own on as handed; a handler passes operation.SendId. ([LEVEE130](../rules.md#levee130-a-send-id-is-made-where-the-send-is-decided))

### A vendor call that's billed per request, and a record of each to reconcile against the vendor's invoice

- `IBilledSends`: Nothing to record: Levee.Http records every [ProviderAction(..., Billed = true)] send and its outcome; IBilledSends.ListAsync(from, to, ct) in a handler reads them. No ledger, internal operation or Composition dispatcher of the app's for it. ([Vendor calls: A send the vendor bills for](../providers.md#a-send-the-vendor-bills-for))
- `[ProviderAction]`: [ProviderAction(..., Billed = true)], with SendIdHeader = "..." where the vendor takes a request id: Levee records each send before it leaves, in its own transaction under the operation's scope, and its outcome after, so no rollback or crash loses a charge; IBilledSends reads them. Sent only from an operation's handler; an adapter's test registers services.AddLeveeBilledSendRecorder() (Levee.Testing) and asserts its Sends, a pipeline test fakes the wire (services.AddLeveeVendorWire("&lt;provider>")) and reads its tenant's with LeveePostgres.BilledSendsAsync(tenant), never SQL on Levee's table. Resent only after an attempt that never reached the wire; one the vendor may have answered is transient. A refused credential's send keeps Failure provider.credential_refused; Levee's next send names it (BilledSend.RetryOf). No record of the app's. ([Vendor calls: A send the vendor bills for](../providers.md#a-send-the-vendor-bills-for))

### A vendor credential chosen per call (a tenant's own key, the platform's), where the vendor reads it: a bearer token, a header or several together, the query, or a segment of the URL's path

- `ProviderCredential`: The action takes a ProviderCredential made at the adapter's edge from the chosen connection, ProviderCredential.Bearer(&lt;yourConnectionId>, &lt;yourToken>), .Basic(&lt;yourConnectionId>, &lt;yourUsername>, &lt;yourPassword>), .Header(...), .Query(...), or .Path(&lt;yourConnectionId>, &lt;yourKey>) into the path's ProviderCredential.InPath segment (ProviderRequest.Get($"{ProviderCredential.InPath}/&lt;your-path>")), sent WithCredential(credential): to the wire alone, escaped in a path, in no log, span, exception or VendorSend; a billed send's record names the connection. A vendor's refusal is reply.CredentialRefused() in the action's read. Never a key put in the path by hand, or set by WithHeader or WithQuery. ([Vendor calls: Which connection it was made with](../providers.md#which-connection-it-was-made-with))
- `ProviderCredential`: ProviderCredential.Headers(&lt;yourConnectionId>, ("&lt;Your-Account-Header>", &lt;yourAccountId>), ("&lt;Your-Key-Header>", &lt;yourKey>)): one connection, every part sent each attempt, refused and renewed whole (reply.CredentialRefused(), a ProviderCredentialExchange). Never a part set by WithHeader beside it. ([Vendor calls: A credential in several headers](../providers.md#a-credential-in-several-headers))
- `Sealed<TCredential>`: A tenant's own: a [Credential] sealed partial record of strings, secrets [property: Secret], held on the app's connection aggregate as Sealed&lt;TCredential>, set by its methods with Sealed.Of(credential) from an operation taking it [property: Secret]; the port takes the Sealed&lt;TCredential>, the adapter sends it as ProviderCredential.Bearer(sealed, c => c.&lt;YourKey>) (any shape above, or .ClientCredentials with AddLeveeConnectionClientCredentials). The first send after it's set is a job loading the connection. Each open is told, off the send's path, to an ICredentialOpenings registered in Composition. Never a credential in a plain column or handed to the adapter as text. ([A tenant's vendor connection](../connections.md))

### A vendor that reads an action's idempotency key from a query parameter or a member of the body, not a header

- `[ProviderAction]`: [ProviderAction("name", Acts.ByKey, KeyQuery = "&lt;your_key_parameter>")], WithIdempotencyKey(sendId) putting the key there; or KeyMember = "&lt;your_key_member>", the body's top-level member as the wire names it, carrying the key WithIdempotencyKey(sendId) is handed. One of KeyHeader, KeyQuery, KeyMember, where the vendor documents the endpoint's key; never the key set by WithQuery, written into the path, or a body that doesn't carry it. ([Vendor calls: Where the key goes](../providers.md#where-the-key-goes))

### A vendor token the app exchanges itself, per connection (its connections in its own database, so not one registration's client credentials), had again when the vendor refuses it

- `ProviderCredential`: The action takes a ProviderCredentialExchange and sends WithCredential(exchange), its read answering reply.CredentialRefused() on the vendor's 401: Levee gets the credential from the exchange before the send, and again on that refusal (the refused one handed in, never back), sending once more: the second billed send a retry (BilledSend.RetryOf) of the first, whose Failure is provider.credential_refused. The adapter passes (refused, ct) => &lt;yourTokens>.TokenAsync(&lt;yourConnectionId>, refused, ct), answering ProviderCredential.Bearer(&lt;yourConnectionId>, &lt;yourToken>). No 401 loop, second send or retry link of the app's. ([Vendor calls: A token the app exchanges itself](../providers.md#a-token-the-app-exchanges-itself))

### A vendor whose API takes a bearer token the app's own client id and secret are exchanged for (OAuth 2.0 client credentials)

- `ClientCredentials`: A settings record of token endpoint, client id and [property: Secret] client secret, and AddLeveeClientCredentials&lt;TSettings>(settings => new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret)) on AddLeveeProvider&lt;TClient, TSettings>'s result: Levee exchanges and keeps the token, fetched once however many sends wait, and sends once more on a 401, recorded as a retry. No token endpoint client, cache or authentication handler of the app's. ([Vendor calls: OAuth 2.0 client credentials](../providers.md#oauth-20-client-credentials))

### A vendor's API over HTTP

- `TenantEndpoint`: A TenantEndpoint on the connection aggregate from TenantEndpoint.Of(url), taken [property: Secret], its signing secret sealed on the same row; the client registered AddLeveeEndpointProvider&lt;YourClient>() sends ProviderRequest.Post(endpoint, body).WithCredential(ProviderCredential.Signed([c.SecretA, c.SecretB], s => s.Secret)), a write Acts.ByKey. A test adds AddLeveeEndpointResolver().Resolves(host, address) beside the faked wire. Never a URL string through a port. ([A tenant's vendor connection: A tenant's endpoint](../connections.md#a-tenants-endpoint))
- `[Provider]`: A typed provider client in its adapter: a class marked [Provider("name")] taking ProviderClient&lt;itself>, each action a method marked [ProviderAction] by its effect at the vendor (Acts.Reads, Idempotently, ByKey or Once), its records mapped into the app's types. Never its own HttpClient. ([Vendor calls: The typed client](../providers.md#the-typed-client))
- `dotnet levee generate adapter`: `dotnet levee generate adapter Acme --port IPrices --transport http --acts reads` (or `idempotently`; `bykey` and `once` keyed on the port's `[SendId]`) writes the port's adapter over a typed provider client, its registration and selection, and a test over a faked vendor wire, red until the answer is mapped; previewed until `--write`, never over an edit. ([Vendor calls: Scaffolding an adapter](../providers.md#scaffolding-an-adapter))

### A vendor's callback answered with what an operation returns (a synchronous webhook)

- `LeveeHttpRequestExtensions`: A Projection route in MapLeveeApi's group, its LeveeBody&lt;T> the vendor's payload; its caller the delegate the Host or Composition supplies: it reads Request.LeveeRawBodyAsync(maxBytes, ct), looks up the connection's secret, verifies the signature over those bytes (CryptographicOperations.FixedTimeEquals for an HMAC), making the connection's principal, or null for 401. LeveeBody&lt;T> binds the same bytes; a body over the cap is 413. Never a signature checked in the operation, a SystemPrincipal sending what a webhook says, or the stream read twice. ([Clients, catalog & MCP: A webhook](../clients.md#a-webhook))

### A vendor's deliveries kept before they're answered, processed as the connection, each write once, and replayed when they didn't process

- `IInboundDeliveries`: IInboundDeliveries in a handler: ListAsync(source, since, take, ct) for what arrived and how each ended (never its payload); ReplayAsync(delivery, ct) from a write's handler reprocesses one that failed, was refused or rejected, with fresh attempts, its committed writes kept. A tenant's operation reaches its own; a platform operation replays a parent's. ([A vendor's deliveries: Looked at, and replayed](../inbound.md#looked-at-and-replayed))
- `IInboundPoll<TRecord>`: An IInboundPoll&lt;TRecord> in a Projection, o.PolledBy&lt;TPoll>(every) beside ConnectFrom, or o.PollFrom&lt;TRoot>(where) for a vendor with no webhook (an IInboundHook&lt;TRecord> source): PollAsync reads past poll.Cursor through poll.ReadAsync, answering an InboundPage of InboundPolled(event id, record) and the next cursor. No cursor or poll job of the app's. ([A vendor's deliveries: Polled](../inbound.md#polled))
- `LeveeInboundServiceCollectionExtensions`: AddLeveeInbound&lt;TSource, TRecord>(name, o => o.ConnectFrom&lt;TRoot, TKey>([r => r.&lt;YourKeySlotA>, r => r.&lt;YourKeySlotB>], k => k.&lt;YourSecret>, where: r => r.&lt;YourEnabled>)) in Composition: the connection the app's aggregate root, its webhook key a [Credential] record sealed on it, the route's {connection} its key; Levee reads the root, binds each delivery where its table's isolation puts it (scope, parent or platform), makes its caller (ConnectionInScope, ConnectionUnderParent or system), and opens the keys on accepting a delivery. A key in the app's settings is o.Connect = (services, connection, ct) => ..., making its InboundConnection. Never a key opened by hand in Connect (LEVEE126). ([A vendor's deliveries](../inbound.md))

### A vendor's webhook (a signed callback: an inbound text, a payment's event)

- `ConnectionInScope`: A [Credential] record for the webhook key ([property: Secret] string Secret), sealed on the connection's root in two slots (Sealed&lt;TKey>? WebhookKeyA, WebhookKeyB, and which is newest: a rotation writes the other, an app job clears the older after the vendor's window), and o.ConnectFrom&lt;TRoot, TKey>([r => r.WebhookKeyA, r => r.WebhookKeyB], k => k.Secret, InboundKeyText.&lt;YourText>, where: r => r.Enabled) on its AddLeveeInbound; the route's {connection} the root's key, the policy granting ConnectionInScope or ConnectionUnderParent by its Source. Never a lookup of the key in Connect. ([A vendor's deliveries: From a connection](../inbound.md#from-a-connection))
- `IInboundSource<TRecord>`: An IInboundSource&lt;TRecord> in a Projection (EventId from what the signature covers, Verify over the raw envelope with the connection's material, DeliverAsync sending through its InboundSender: DecideAsync for a deciding read, WriteAsync(step, write) for each write), registered with AddLeveeInbound&lt;TSource, TRecord>(name, o => o.Connect = ...). The delivery is kept before the vendor gets 2xx, then processed as the connection's principal, bound where accepted. Never a signature checked in the operation, nor operations sent from the request. ([A vendor's deliveries](../inbound.md))
- `LeveeWebhookEndpointRouteBuilderExtensions`: app.MapLeveeWebhook&lt;TSource>("/webhooks/&lt;vendor>/{connection}") in the Host: the body read once under its cap, the signature verified with the connection's material, the delivery kept with its processing, then 2xx; a duplicate 2xx too, an unknown connection or bad signature 401, a body over the cap 413, the inbox or connection store unavailable 503. Never 4xx for the payload's shape. ([A vendor's deliveries](../inbound.md))

### A webhook's delivery written once across an organization's projects, and its conversation kept in the project it began in

- `IPartitionClaims`: IPartitionClaims, taken by the handler of the partition write an IParentScopedPrincipal sends: ClaimAsync(ClaimKind.Dedup, "event:&lt;connection>:&lt;id>") not Acquired is a duplicate, answered unwritten; ClaimAsync(ClaimKind.Route, "conversation:&lt;line>:&lt;phone>") held by another Partition fails the write naming it, and the route sends it there. FindAsync(key) from the parent-level read. ([Security: Work handed from a parent to one of its partitions](../security.md#work-handed-from-a-parent-to-one-of-its-partitions))

### A write a client may send again (a lost answer, a retry)

- `Idempotency`: Its Idempotency on [Operation] (an edit is Idempotent; a create whose caller picks the id, Conflicts), and an idempotency key on the send (the Idempotency-Key header, or Levee.Client's): sent again, it answers the first result, not writing twice. A result carrying a [Secret] isn't kept, so its repeat answers idempotency.replayed. ([LEVEE105](../rules.md#levee105-operations-with-effects-declare-their-idempotency))

### A write derived from a root it only read (a summary, a recompute), which an older one mustn't land over

- `IReadVersionedOperation<TId>`: An IReadVersionedOperation&lt;TId> naming the root it read (ReadRootId) and at what version (ReadVersion, the root's Version): moved since, the call is refused store.stale as the root loads or as it commits, and nothing it wrote commits. Derived from some of the root's members only: e.HasInputs("&lt;name>", r => new { r.A }) in the model, the read's adapter answering await db.InputsOfAsync(root, "&lt;name>", ct), carried as ReadInputs, so a change it didn't read (a rename) doesn't refuse it; never a counter of the app's own. ([Aggregates: A write held to a root it only read](../aggregates.md#a-write-held-to-a-root-it-only-read))

### Agents calling the platform's operations as tools

- `LeveeMcpBuilderExtensions`: WithLeveeOperations on the app's MCP server: a tool per callable operation, through the dispatcher, as the principal it resolves; tools/list shows a caller what IAccessPolicy.ListsAsync lists to them; a hidden tool, called anyway, is refused as before. ([Clients, catalog & MCP: MCP](../clients.md#mcp))

### An adapter's own setup (a provider's typed client, its options, a vendor's SDK)

- `[AdapterSetup]`: An internal static method in the Adapter project marked [AdapterSetup], taking (IServiceCollection services, IConfiguration configuration): every composition root's AddLeveeOperations calls it, so nothing registers the adapter's needs by hand. ([LEVEE118](../rules.md#levee118-an-adapters-setup-is-its-registrations-to-call))

### An agent's tools, or a client's list of operations, showing only what its caller may call

- `IAccessPolicy`: ListsAsync on the app's IAccessPolicy, beside AuthorizeAsync: true when some scope would grant the principal the operation, by the same access words, with no input or scope to judge. MCP's tools/list and GET /ops leave out what it doesn't list; it never grants: every call is still AuthorizeAsync's. ([Security: What a caller is shown](../security.md#what-a-caller-is-shown))

### An edit two people may make at once

- `IVersionedOperation<TId>`: An IVersionedOperation&lt;TId> naming the root it edits (RootId) and the version its caller saw (ExpectedVersion, a view's Version): a stale edit is refused store.stale before the handler acts. ([LEVEE114](../rules.md#levee114-a-versioned-operation-writes))

### An event a response raises in the browser, which an element listens for

- `HxEvent<TDetail>`: A static readonly HxEvent&lt;TDetail> field in the web or shared Web project (public static readonly HxEvent&lt;NoteSaved> Saved = new("note-saved"), the detail a record of text, numbers, booleans, lists, records), raised with Http.Response.Trigger(NoteEvents.Saved, new NoteSaved(...)); the build writes ui/.levee/events.d.ts, so this.on(document, 'note-saved', e => e.detail.text) type-checks. A toast is Levee's: Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail("Saved.")). ([Webs: Events a response raises](../web.md#events-a-response-raises))

### Another service, a CLI or a web calling the platform

- `LeveeClient`: Levee.Client in a Client project: AddLeveeClient with a Contracts project's LeveeCatalog, then SendAsync(operation) for a typed Result, a write retried under one key. Never its own HttpClient aimed at /ops. ([Clients, catalog & MCP: You write](../clients.md#you-write))
- `LeveeDeviceSignIn`: new LeveeDeviceSignIn(http, "&lt;your-device-client>") (http.BaseAddress the Host): StartAsync, show UserCode and VerificationUri, WaitAsync for the person's tokens, RefreshAsync before they expire. ([Sign-in: A device](../sign-in.md#a-device))

### Data about a person (a name, a phone number, an email)

- `[Personal]`: [Personal] on the property ([property: Personal] on a positional record): answered, but kept out of the audit, outcomes and events. A keyed write's answer is kept past its key's lifetime (24 hours) until swept: by Levee's jobs, or the owner's SweepExpiredKeys where no process works a queue; a write that needn't answer a personal value answers its id. ([LEVEE116](../rules.md#levee116-a-read-answers-no-secret))

### Data that belongs to one tenant (a team, an account)

- `IScopedOperation`: An operation whose input names its scope (IScopedOperation.ScopeKey), each table it reads held to that scope by row-level security (LeveeSchema.Isolation). One over every tenant is Platform = true; over none, Unscoped = true. ([LEVEE106](../rules.md#levee106-every-operation-declares-its-scope))

### Everything since a client last asked (a sync, an export, a partner's poll), none of it missed, even a row whose transaction commits late

- `FeedCursor`: The entity HasFeed() in the model, EnableFeed(table, key) in its migration; the read is the entity's set, filtered, AfterAsync(cursor, take, ct), answering a FeedPage&lt;T> whose Next the contract carries back as a FeedCursor. Never "where id > last" or "where created_at > last": a row whose transaction took a lower id or earlier time and committed later falls behind the cursor for good. ([Postgres & RLS: A feed](../postgres.md#a-feed))

### Field descriptions kept in one vocabulary, not repeated on each member, and a number's unit

- `[Unit]`: [property: Unit("USD")] on a contract record's numeric member or list of numbers, or [Unit("USD")] on a numeric value object's type, published as its unit in catalog.json and held by levee diff as its type is; the vocabulary is the app's (LEVEE104). ([Product events: In the catalog](../events.md#in-the-catalog))
- `[Vocabulary]`: [assembly: Vocabulary(typeof(Terms))] in Contracts, over a static class of const strings, each named as the member it describes, saying what it is (public const string LastName = "Surname as on record."): it describes every member written lastName in catalog.json and every schema, no [Description] needed. Required = true refuses a member with no term. ([Clients, catalog & MCP: Field descriptions](../clients.md#field-descriptions))

### One of several adapters, chosen at run time by name (a launcher per workbench)

- `IAdapters<TPort>`: [Port(Many = true)] with each adapter named ([Adapter("ecs")]), taken as IAdapters&lt;TPort>, asked for one by name: never a service locator. A deployment offering only some lists them in [Port(Many = true, OfferedBy = "&lt;Your:Setting>")], never a dummy key or nullable setting. ([The shape of an app: Ports and adapters](../shape.md#ports-and-adapters))

### Pages a browser shows (a marketing site, the app, an admin)

- `LeveeWebServiceCollectionExtensions`: A Web project (&lt;LeveeRole>Web&lt;/LeveeRole>) referencing Levee.Web: AddLeveeWeb(), AddLeveeClient(LeveeCatalog.Catalog, ...) forwarding the browser's credentials by a DelegatingHandler, then MapLeveeWeb&lt;App>(). Its pages are server-rendered Razor components; what changes after first paint is a fragment, wired by &lt;HxRegion>, &lt;HxForm> and &lt;HxButton>. An image beside its component's .razor is rendered by &lt;Picture Image="@TicketCard.Images.EmptyState" Alt="..." /> (sharp in the web's ui/package.json), never an &lt;img src> (LEVEE042). No handler, DbContext, HttpClient or vendor of its own. ([Webs: You write](../web.md#you-write))

### Product analytics: what every caller did, without instrumenting each screen

- `IEventDrain`: AddLeveeOxbow(jobs, ...).AddLeveeJobs().AddLeveeEvents("warehouse", EventsFrom.Beginning, sp => new MyDrain(...), o => { o.DataSource = _ => LeveeDataSource.Create(configuration, environment, "drain"); o.Filter.WithoutSubjects(SubjectKind.Operator); }) and an IEventDrain: every operation is an event; committed writes from the audit (complete, replayable), the rest in-process (best effort), all redacted. Staff are left out by that filter, never an app flag; a warehouse's drain never keeps declared events alone. [ProductEvent] on an operation renames or omits it; an internal read is none unless marked. ([Product events](../events.md))

### Recompute or migrate every row, without flooding the queue

- `IPageQueued<TCursor>`: A process walking the rows a page at a time: context.EachPageAsync("&lt;your-walk>", &lt;start>, after => new &lt;YourPage>(after), ct), each page an app operation reading the roots past the cursor (keyset, its own order) and enqueues one job per root (new JobOptions(Queue: "&lt;your-queue>", Unique: true)) in one transaction, answering an IPageQueued&lt;TCursor> record (Queued, Next, Done), the queue's MaxWorkers capping each node's concurrency, Oxbow's QueueOptions.RateLimit the whole's rate. Never one operation reading every row, nor jobs enqueued from a loop outside a step. ([Jobs & processes: A backfill, a page at a time](../jobs.md#a-backfill-a-page-at-a-time))

### Rows that belong to something above the tenant (an organization's members and vendor connections, read by each of its projects)

- `LeveeMigrationBuilderExtensions`: The scope stays the partition's (project:mode). One table names each partition's parent: EnableScopeParents("projects", "Id", "OrganizationId"), after its own EnableScopeParentIsolation. Each parent's table is EnableScopeParentIsolation(table, "OrganizationId", "uuid"): that parent's partitions alone read its rows, only platform operations write them, so a query needs no filter. Never ShareAcrossScopes for one organization's rows, nor each handler filtering by its id. ([Postgres & RLS: Setup, as the owner](../postgres.md#setup-as-the-owner))

### Script a page runs in the browser (a picker, a relative time, a menu)

- `ViteAssets`: A light-DOM element around server-rendered markup: ui/src/elements/x-name.ts default-exporting class XName extends LeveeElement, its work in connected(signal) via this.on, this.every and this.later, ending with the connection. The loader defines it when a page first shows &lt;x-name>. It renders no HTML and fetches nothing (htmx does); what it or a hosted library builds that a morph must keep, its class declares: static override readonly owns = 'children' (or the attributes it sets). ([Webs: Scripts as elements](../web.md#scripts-as-elements))

### Seeing what the platform serves (every operation, its input, result and errors)

- `dotnet levee catalog`: Builds the Host and lists every operation it serves; `--json` prints it as it's published. ([Clients, catalog & MCP: What's in it](../clients.md#whats-in-it))

### Settings: a vendor's address and key, a limit, a feature's switch

- `[Settings]`: A record marked [Settings("Section")] where it's taken, by constructor: never IConfiguration or IOptions. ([The shape of an app: Settings](../shape.md#settings))

### Signing in while developing, before the app's identity provider is wired: a web, curl, an MCP client, a test over HTTP

- `LeveeDevelopmentAuthentication`: In Development only: each web's AddAuthentication().AddLeveeDevelopmentSignIn(new("sub", "Subject"), new("tenant", "Tenant")) with app.MapLeveeDevelopmentSignIn(), its fields the identity provider's token claims; /_levee/sign-in asks for them, no password; the web keeps the token in its cookie, ForwardCredentials sending it as a bearer. The Host's AddAuthentication().AddLeveeDevelopment() makes each field a claim, so one MapLeveeOperations delegate serves Development and production. Both refuse to start outside Development. ([Webs: Signing in](../web.md#signing-in))
- `LeveeDevelopmentToken`: A Development token as the bearer: dotnet levee token sub=ada tenant=acme prints one, a test makes one with LeveeDevelopmentToken.For(("sub", "ada"), ("tenant", "acme")), each a claim the Host's AddLeveeDevelopment() reads, so production's delegate makes its principal. Development only; never a hand-written token format. ([Webs: Signing in](../web.md#signing-in))

### Signing people in, in production (staff, members, customers: a password, a passkey, an external login)

- `IGuestPrincipal`: A [SignedIn(Caller.Guest)] record; o.SignIn.Guests(p => new &lt;YourKeepGuestWork>(p.Partition, p.Member)) in AddLeveeIdentity, an internal, idempotent write in the guest's partition granting the member (IMemberships.GrantAsync); a web links to /_levee/guest?returnUrl=. ([Sign-in: Guests](../sign-in.md#guests))
- `LeveeEndpointRouteBuilderExtensions`: No Levee.Identity: each web signs its user in with AddCookie and AddOpenIdConnect (SaveTokens = true, MapInboundClaims = false) and forwards the saved access token as a bearer; the Host validates it with AddJwtBearer (MapInboundClaims = false), and MapLeveeOperations' delegate makes the app's Principal from its claims, a person an IMemberPrincipal from sub alone. Never an app credential table, a hand-hashed token, an operation verifying a credential, or a cookie a web writes itself. ([Sign-in: An external provider](../sign-in.md#an-external-provider))
- `LeveeIdentityServiceCollectionExtensions`: builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment) and app.MapLeveeIdentity() after app.UseAuthentication() and app.UseAuthorization(); the Tool runs LeveeIdentitySetup. ([Sign-in](../sign-in.md))
- `LeveeIdentitySetup`: In the Tool, as the owner, every deploy: LeveeIdentitySetup.MigrateAsync(owner, ct); Grants("identity") after LeveeSchema.Roles(app, jobs, "identity"); WebClientAsync(owner, id, secret, redirect, signedOut, ct) per web, ScopedClientAsync(owner, id, secret, scopeKey, ct) per tenant's server, PlatformClientAsync for the platform's, NativeClientAsync(owner, id, displayName, redirect, guests, ct) per native app, its guests attested by the Host's IGuestAttestation where it registers one. ([Sign-in: You write](../sign-in.md#you-write))
- `LeveeSignIn`: builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration) (Identity:Authority, ClientId, ClientSecret) and app.MapLeveeSignIn() (POST /_levee/sign-out; GET /_levee/guest?returnUrl= starts a guest); User.LeveeCaller() is Guest, Person or Staff; a test signs in with LeveeWebSession.CookieAsync. ([Webs: Signing in](../web.md#signing-in))
- `[SignedIn]`: The app's principal records: [SignedIn(Caller.Person)] (IMemberPrincipal, (string Subject)), [SignedIn(Caller.Staff)] ((string Subject), Kind => SubjectKind.Operator, no membership: the policy grants it), [SignedIn(Caller.Client)] (IScopedPrincipal, (string Subject, string ScopeKey)), [SignedIn(Caller.Platform)] ((string Subject)), [SignedIn(Caller.Guest)] (IGuestPrincipal, (string Subject, string ScopeKey)); a person's, staff's or guest's may take string SessionId too (the token's sid); internal in Composition, or public in the Host if none, mapped by app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)). ([LEVEE044](../rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes))

### Something from outside the application (data, a vendor, a store)

- `[Port]`: A port: an interface in Application marked [Port], named for the need, implemented in an Adapter project. Several, chosen by a setting: [Port(SelectedBy = "Providers:Name")], and [Adapter("name")] on each. ([The shape of an app: Ports and adapters](../shape.md#ports-and-adapters))

### State with rules of its own (an order, an account)

- `IAggregateRoot`: An aggregate: its root an IAggregateRoot in Domain, changed only through its methods, loaded whole, saved through an IRepository&lt;TAggregate> port its adapter implements; a part needing a table (a unique index, its own key) is a child row of its own table, held in one collection of the root (HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired()), its scope the root's; an unconstrained value is a complex type on the root's row. ([Aggregates: You write](../aggregates.md#you-write))

### The app's database (the app's role, the jobs role, a Tool's owner), over verified TLS

- `LeveeDataSource`: LeveeDataSource.Create(configuration, environment, "app") where the app composes, one per login ("jobs" for AddLeveeOxbow, "owner" in a Tool), from Postgres:Host, Postgres:Database, Postgres:RootCertificate and Postgres:Logins:&lt;login>:Username/Password: SSL Mode=VerifyFull outside Development; never NpgsqlDataSource.Create from a connection string. ([Postgres & RLS: TLS to Postgres](../postgres.md#tls-to-postgres))

### The app's own facts about an operation (which agent may call it, a feature it belongs to)

- `[OperationMetadata]`: An app attribute marked [OperationMetadata], put on the operation: captured into the catalog (descriptor.Get&lt;T>()), where the access policy and every projection read it. ([Operations & the pipeline: An operation](../operations.md#an-operation))

### Third-party apps (an MCP connector) acting for a member, with their consent

- `IConsents`: AddLeveeIdentity(..., o => o.ThirdPartyClients()) with LeveeIdentityOptions.Issuer set; app.MapMcp("/mcp").LeveeResource("&lt;YourName>", "&lt;your.access>"); a [SignedIn(Caller.Delegate)] record (string Subject, string ScopeKey, string Client, IReadOnlySet&lt;string> Access) : Principal(Subject), IDelegatePrincipal. A person's unscoped read lists IConsents.MineAsync(), their write RevokeAsync(id). ([Sign-in: Third-party clients](../sign-in.md#third-party-clients))

### Who changed a record, and when

- `IAggregateHistory`: OfAsync(the root's id), in a handler: read from the audit every write records, held to the operation's scope. No history table of the app's. ([Postgres & RLS: Per operation](../postgres.md#per-operation))

### Who may do what

- `IAccessPolicy`: The app's one IAccessPolicy, in Composition (or the Host), asked once per operation before its unit of work opens: it decides by the operation's access and scope (request.Scope.Key), declaring its refusals with [Refuses]. Handlers never authorize. ([LEVEE113](../rules.md#levee113-an-access-policy-decides-by-scope))
- `IInvitations`: IInvitations in the partition's write: InviteAsync(address, role, expiresAt) (the address [property: Personal]; a role beyond the inviter's is access.beyond_issuer), RevokeAsync(id), ListAsync(); the invitee's unscoped MineAsync() and DeclineAsync(id); accepting is their write in the partition, [Operation(..., Effects = Effects.Write, Joins = Join.Invited)], matched against IVerifiedAddresses (else scope.uninvited). Its email, an internal operation of the app's, o.Membership(m => m....Invitations(invite => new &lt;YourSendInvitation>(invite.Address, invite.Partition, invite.Role, invite.Expires, invite.InvitedBy))), is a job enqueued with it as the platform (InvitationSender.Subject), which the policy grants. At an organization's level (Level = ScopeLevel.Parent, IParentScopedOperation) the same calls invite to the organization, accepted by the invitee's write there with Joins = Join.Invited, delivered through o.Membership(m => m.ParentInvitations(...)). ([Security: An invitation by address](../security.md#an-invitation-by-address))
- `IMemberPrincipal`: An IMemberPrincipal (the token's sub alone), roles declared once with LeveeOptions.Membership(m => m.Role("owner", "owner", "member").Role("member", "member")): the partition's operations admit only members whose role grants the access, held by the database, no IAdmission of the app's. ([Security: A subject in many scopes](../security.md#a-subject-in-many-scopes))
- `IMemberships`: IMemberships in the partition's write: GrantAsync(subject, role) adds or changes a member, RevokeAsync(subject) removes one, in the operation's transaction; leaving no holder of the partition's top role is refused scope.last_owner. In a member's write at an organization's level (Level = ScopeLevel.Parent, IParentScopedOperation) the same calls change the organization's members, who reach every project under it. MineAsync() from an unscoped read lists the caller's partitions and organizations (Membership.Level). FoundParentAsync(parent, subject) makes an organization's first owner in the platform's write that creates it. ([Security: A subject in many scopes](../security.md#a-subject-in-many-scopes))
- `IParentScopedOperation`: An organization's own operation, [Operation(..., Level = ScopeLevel.Parent)] on an input that's an IParentScopedOperation (ParentKey, the organization): its members read the organization's rows, list its members, and in a write grant, revoke and invite at the organization (IMemberships, IInvitations), reaching every project under it. ([Security: Membership at a parent's level](../security.md#membership-at-a-parents-level))
- `Join`: The app's founding write, an IScopedOperation whose key the app picks (a fresh id or slug), declared [Operation(..., Effects = Effects.Write, Joins = Join.Found)]: the caller (an IMemberPrincipal) becomes the partition's top role as its unit of work opens, in the handler's transaction; a partition with a member or any audited write is scope.taken. ([Security: A tenant founded by a person](../security.md#a-tenant-founded-by-a-person))

### Work after a commit (an email, a vendor call, an integration event)

- `IJobs`: A job: IJobs.EnqueueAsync an operation from the handler, in its transaction, so it's queued only if the operation commits, run at least once. Never a table or loop of the app's. ([Jobs & processes: Committed together](../jobs.md#committed-together))
- `LeveeOxbowServiceCollectionExtensions`: AddLeveeOxbow(jobs, o => o.Queues["default"] = ...).AddLeveeJobs() where the app composes, jobs the jobs role's data source (LeveeDataSource.Create(configuration, environment, "jobs")), not the app's: a process runs jobs only from queues it works (none: it only enqueues), so some process works every queue the app's jobs name. ([Jobs & processes: Which process works which queue](../jobs.md#which-process-works-which-queue))

### Work that runs for minutes, or resumes where it stopped (an agent's turn, a backfill)

- `IProcess<TInput>`: A process: an IProcess&lt;TInput> in Application, started by IJobs.StartAsync, each step a ProcessContext.StepAsync recorded on success, so a rerun resumes. Each step's write commits alone under a key of the process, step and write, so a rerun gets back what it committed (the same write twice in one run is refused); a vendor's send is an Effects.External operation the step sends, keyed from the process's input, since its handler reruns if the run ends before it commits. ([Jobs & processes: Long-running work](../jobs.md#long-running-work))
