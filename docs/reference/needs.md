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
`docs/Examples` (an app, a project per role; `Wrong/` is what the build refuses) and `tests/Fixtures/Sample`, at
this version's tag of https://github.com/rkingon/Levee.

## Index

- [A brand's look (colors, fonts, corners), for one web or several](#a-brands-look-colors-fonts-corners-for-one-web-or-several) → a `LeveeTheme`, rendered by `<ThemeVariables>`
- [A button on each row of a live list (archive it, mark it done, set its status)](#a-button-on-each-row-of-a-live-list-archive-it-mark-it-done-set-its-status) → `dotnet levee generate action`
- [A caller authenticated for a parent (an organization's webhook) that hands work to one of its partitions](#a-caller-authenticated-for-a-parent-an-organizations-webhook-that-hands-work-to-one-of-its-partitions) → an `IParentScopedPrincipal`, its routing read `Level = ScopeLevel.Parent`, `IPartitionClaims`
- [A caller bound to one tenant by its credentials (an API key issued to it)](#a-caller-bound-to-one-tenant-by-its-credentials-an-api-key-issued-to-it) → `IApiKeys` in the scope's write, `.AddLeveeApiKeys()` in the Host; an `IScopedPrincipal`, its operations `CallerScoped = true`; `.AddLeveeApiKeys()` on the Host's authentication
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
- [A live screen](#a-live-screen) → `IChangeSignals.RaiseAsync` in the write, `WatchAsync` in the subscription; an `ISubscription<TItem>` and its `ISubscriptionHandler`; in a web, `LeveeClient.Live(subscription, LiveEvent.Push(...))` and `<HxLive>`
- [A nightly run over thousands of rows](#a-nightly-run-over-thousands-of-rows) → Oxbow's `AddPeriodicJob`, sending an operation that starts an `IProcess<TInput>` per tenant
- [A page or route reached by a link that carries its own token (a note's share link, a receipt opened from an email)](#a-page-or-route-reached-by-a-link-that-carries-its-own-token-a-notes-share-link-a-receipt-opened-from-an-email) → a Projection route, the token turned into a principal by the delegate where the app composes; never a `SystemPrincipal` and the token in the input
- [A part of a page htmx fetches, posts to or refreshes](#a-part-of-a-page-htmx-fetches-posts-to-or-refreshes) → `[Fragment("/{tenant}/notes/list")]` on a component; `<HxRegion Get="@NoteList.For(tenant)">`
- [A part of a page that shows what the platform answers](#a-part-of-a-page-that-shows-what-the-platform-answers) → `@inherits Fragment<TData>`, `LoadAsync`, the markup reading `Data`
- [A public API of the app's own design (routes, versions)](#a-public-api-of-the-apps-own-design-routes-versions) → `MapLeveeApi` in a Projection: each route returns the operation it sends; `AddLeveeOpenApi` documents it
- [A read that's costly to answer and asked again (a dashboard, a price list, a report)](#a-read-thats-costly-to-answer-and-asked-again-a-dashboard-a-price-list-a-report) → `[Cached(Seconds = n)]` on the read's operation
- [A record of each billed vendor call, to reconcile against the vendor's invoice](#a-record-of-each-billed-vendor-call-to-reconcile-against-the-vendors-invoice) → `IBilledSends.ListAsync(from, to, ct)` in a handler: Levee.Http records each billed send itself
- [A record of how every operation ended, a refusal included](#a-record-of-how-every-operation-ended-a-refusal-included) → an `IOperationOutcome`, keeping what it keeps through an operation
- [A record that outlives the operation's rollback (an attempt kept when what it tried fails)](#a-record-that-outlives-the-operations-rollback-an-attempt-kept-when-what-it-tried-fails) → an internal operation a Composition class sends through the `Dispatcher`, behind an interface the handler takes
- [A rule across several rows that concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer](#a-rule-across-several-rows-that-concurrent-changes-mustnt-break-a-team-keeps-a-lead-or-work-split-across-workers-where-a-row-lock-looks-like-the-answer) → the rule a method of the one `IAggregateRoot` whose child rows those are, whose version every change moves; one job per item through `IJobs.EnqueueAsync(..., new JobOptions(Unique: true))`, its handler checking what's persisted, not a row lock
- [A test of a vendor's webhook, posting what the vendor would](#a-test-of-a-vendors-webhook-posting-what-the-vendor-would) → `LeveeStandardWebhook.Delivery(path, key, body, eventId)` with the Host's test client
- [A test of the pipeline as production runs it](#a-test-of-the-pipeline-as-production-runs-it) → `LeveePostgres.StartAsync` (Levee.Testing)
- [A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format: a serial number, a registration)](#a-value-with-rules-of-its-own-an-email-address-a-postcode-a-typed-id-a-code-or-identifier-with-a-fixed-format-a-serial-number-a-registration) → `[ValueObject(typeof(string), Pattern = ...)]` in Kernel, its converter the check
- [A vendor call that acts once per send the app decides on (a charge each billing period, a message each event that calls for one)](#a-vendor-call-that-acts-once-per-send-the-app-decides-on-a-charge-each-billing-period-a-message-each-event-that-calls-for-one) → `[ProviderAction("name", Acts.ByKey)]` keyed `WithIdempotencyKey(sendId)`: each intended send its own stable key in the job's input (the subscription and its billing period, the event's id); the entity's id alone only for an action meant once per entity, ever
- [A vendor call that's billed per request](#a-vendor-call-thats-billed-per-request) → `[ProviderAction(..., Billed = true)]`: Levee records each send before it leaves, read back with `IBilledSends`
- [A vendor credential chosen per call (a tenant's own key, the platform's), where the vendor reads it: a bearer token, a header, the query, or a segment of the URL's path](#a-vendor-credential-chosen-per-call-a-tenants-own-key-the-platforms-where-the-vendor-reads-it-a-bearer-token-a-header-the-query-or-a-segment-of-the-urls-path) → `WithCredential(ProviderCredential.Bearer(connection, token))`, `.Header`, `.Query`, or `.Path` into the path's `ProviderCredential.InPath`; a tenant's own: `Sealed<TCredential>` on the app's aggregate, sent as `ProviderCredential.Bearer(sealed, c => c.Key)`
- [A vendor credential read from several headers together (an account's id and its key), chosen per call](#a-vendor-credential-read-from-several-headers-together-an-accounts-id-and-its-key-chosen-per-call) → `ProviderCredential.Headers(connection, (name, value), ...)`: one connection, every part held to the wire
- [A vendor that reads an action's idempotency key from a query parameter or a member of the body, not a header](#a-vendor-that-reads-an-actions-idempotency-key-from-a-query-parameter-or-a-member-of-the-body-not-a-header) → `[ProviderAction(..., Acts.ByKey, KeyQuery = "...")]` or `KeyMember = "..."`: the key where the vendor reads it
- [A vendor token the app exchanges itself, per connection (its connections in its own database, so not one registration's client credentials), had again when the vendor refuses it](#a-vendor-token-the-app-exchanges-itself-per-connection-its-connections-in-its-own-database-so-not-one-registrations-client-credentials-had-again-when-the-vendor-refuses-it) → `WithCredential(exchange)` and `reply.CredentialRefused()`: Levee has the token again and sends once more, linked
- [A vendor whose API takes a bearer token the app's own client id and secret are exchanged for (OAuth 2.0 client credentials)](#a-vendor-whose-api-takes-a-bearer-token-the-apps-own-client-id-and-secret-are-exchanged-for-oauth-20-client-credentials) → `AddLeveeClientCredentials<TSettings>(settings => new ClientCredentials(...))` on the provider
- [A vendor's API over HTTP](#a-vendors-api-over-http) → a `[Provider("name")]` class taking `ProviderClient<itself>`; `dotnet levee generate adapter`
- [A vendor's callback answered with what an operation returns (a synchronous webhook)](#a-vendors-callback-answered-with-what-an-operation-returns-a-synchronous-webhook) → the caller delegate verifying `Request.LeveeRawBodyAsync(maxBytes, ct)` and making the connection's principal; the route's `LeveeBody<T>` binds the same bytes
- [A vendor's deliveries kept before they're answered, then processed as the connection, each write once](#a-vendors-deliveries-kept-before-theyre-answered-then-processed-as-the-connection-each-write-once) → `AddLeveeInbound<TSource, TRecord>(name, o => o.Connect = ...)` where the app composes
- [A vendor's deliveries that didn't process, looked at and processed again](#a-vendors-deliveries-that-didnt-process-looked-at-and-processed-again) → `IInboundDeliveries.ListAsync` and `ReplayAsync` in a handler
- [A vendor's webhook (a signed callback: an inbound text, a payment's event)](#a-vendors-webhook-a-signed-callback-an-inbound-text-a-payments-event) → `o.ConnectFrom<TRoot, TKey>(...)`: the webhook key sealed on the connection's root, read, bound and opened by Levee; an `IInboundSource<TRecord>`, registered with `AddLeveeInbound` and mapped with `MapLeveeWebhook`; `MapLeveeWebhook<TSource>("/webhooks/<vendor>/{connection}")` in the Host
- [A webhook's delivery written once across an organization's projects, and its conversation kept in the project it began in](#a-webhooks-delivery-written-once-across-an-organizations-projects-and-its-conversation-kept-in-the-project-it-began-in) → `IPartitionClaims` in the partition's write, `FindAsync` in the parent-level read
- [A write a client may send again (a lost answer, a retry)](#a-write-a-client-may-send-again-a-lost-answer-a-retry) → its `Idempotency` on `[Operation]`, an `Idempotency-Key` on the send
- [A write derived from a root it only read (a summary, a recompute), which an older one mustn't land over](#a-write-derived-from-a-root-it-only-read-a-summary-a-recompute-which-an-older-one-mustnt-land-over) → `IReadVersionedOperation<TId>` (`ReadRootId`, `ReadVersion`)
- [Agents calling the platform's operations as tools](#agents-calling-the-platforms-operations-as-tools) → `.WithLeveeOperations()` on the app's MCP server builder
- [An adapter's own setup (a provider's typed client, its options, a vendor's SDK)](#an-adapters-own-setup-a-providers-typed-client-its-options-a-vendors-sdk) → an internal static `[AdapterSetup]` method in the Adapter project
- [An agent's tools, or a client's list of operations, showing only what its caller may call](#an-agents-tools-or-a-clients-list-of-operations-showing-only-what-its-caller-may-call) → `ListsAsync` on the app's `IAccessPolicy`
- [An edit two people may make at once](#an-edit-two-people-may-make-at-once) → `IVersionedOperation<TId>` (`RootId`, `ExpectedVersion`)
- [An event a response raises in the browser, which an element listens for](#an-event-a-response-raises-in-the-browser-which-an-element-listens-for) → `HxEvent<TDetail>` declared once, raised with `Response.Trigger(...)`
- [Another service, a CLI or a web calling the platform](#another-service-a-cli-or-a-web-calling-the-platform) → `AddLeveeClient(...)`, then `LeveeClient.SendAsync(operation)`; `LeveeDeviceSignIn`: start, show the code, wait, refresh
- [Data about a person (a name, a phone number, an email)](#data-about-a-person-a-name-a-phone-number-an-email) → `[Personal]` on the property
- [Data that belongs to one tenant (a team, a household, an account)](#data-that-belongs-to-one-tenant-a-team-a-household-an-account) → `IScopedOperation.ScopeKey`, each table under `LeveeSchema.Isolation`
- [Everything since a client last asked (a sync, an export, a partner's poll), none of it missed, even a row whose transaction commits late](#everything-since-a-client-last-asked-a-sync-an-export-a-partners-poll-none-of-it-missed-even-a-row-whose-transaction-commits-late) → `HasFeed()` on the entity, `query.AfterAsync(cursor, take, ct)`
- [Field descriptions kept in one vocabulary, not repeated on each member](#field-descriptions-kept-in-one-vocabulary-not-repeated-on-each-member) → `[assembly: Vocabulary(typeof(Terms))]` in Contracts
- [One of several adapters, chosen at run time by name (a launcher per workbench)](#one-of-several-adapters-chosen-at-run-time-by-name-a-launcher-per-workbench) → `[Port(Many = true)]`, taken as `IAdapters<TPort>`
- [Pages a browser shows (a marketing site, the app, an admin)](#pages-a-browser-shows-a-marketing-site-the-app-an-admin) → a Web project: `AddLeveeWeb()`, `MapLeveeWeb<App>()`, its endpoints sending through `LeveeClient`
- [Product analytics: what every caller did, without instrumenting each screen](#product-analytics-what-every-caller-did-without-instrumenting-each-screen) → `AddLeveeEvents(name, EventsFrom.Beginning, sp => drain, o => ...)` with an `IEventDrain`
- [Recompute or migrate every row, without flooding the queue](#recompute-or-migrate-every-row-without-flooding-the-queue) → `context.EachPageAsync(...)` in a process, each page an operation answering an `IPageQueued<TCursor>`
- [Rows that belong to something above the tenant (an organization's members and vendor connections, read by each of its projects)](#rows-that-belong-to-something-above-the-tenant-an-organizations-members-and-vendor-connections-read-by-each-of-its-projects) → `EnableScopeParents` and `EnableScopeParentIsolation`, in a migration
- [Script a page runs in the browser (a picker, a relative time, a menu)](#script-a-page-runs-in-the-browser-a-picker-a-relative-time-a-menu) → `ui/src/elements/x-name.ts`: `export default class XName extends LeveeElement`
- [Seeing what the platform serves (every operation, its input, result and errors)](#seeing-what-the-platform-serves-every-operation-its-input-result-and-errors) → `dotnet levee catalog`
- [Settings: a vendor's address and key, a limit, a feature's switch](#settings-a-vendors-address-and-key-a-limit-a-features-switch) → `[Settings("Section")]` on a sealed record, taken by constructor
- [Signing in while developing with no web: curl, an MCP client, a test over HTTP](#signing-in-while-developing-with-no-web-curl-an-mcp-client-a-test-over-http) → `dotnet levee token sub=... tenant=...`, or `LeveeDevelopmentToken.For(...)` in a test
- [Signing in while developing, before the app's identity provider is wired](#signing-in-while-developing-before-the-apps-identity-provider-is-wired) → `AddLeveeDevelopment()` on the Host, `AddLeveeDevelopmentSignIn(fields)` on a web, Development only
- [Signing people in, in production (staff, members, customers: a password, a passkey, an external login)](#signing-people-in-in-production-staff-members-customers-a-password-a-passkey-an-external-login) → `[SignedIn(Caller.Guest)]`, an `IGuestPrincipal`, `o.SignIn.Guests(...)`; an external provider: a web's cookie over OpenID Connect, the Host's `AddJwtBearer`, the principal from its claims in `MapLeveeOperations`'s delegate; `AddLeveeIdentity` and `MapLeveeIdentity` in the Host, `LeveeIdentitySetup` in the Tool; `LeveeIdentitySetup` in the Tool; `AddLeveeSignIn` and `MapLeveeSignIn` in a web; `LeveeWebSession.CookieAsync(...)` in a web's test; `[SignedIn(Caller.Person)]` on the app's principal records, `LeveeSignIn.Principal`
- [Something from outside the application (data, a vendor, a store)](#something-from-outside-the-application-data-a-vendor-a-store) → `[Port]` on an interface in Application, `[Adapter("name")]` on each implementation
- [State with rules of its own (an order, an account)](#state-with-rules-of-its-own-an-order-an-account) → an `IAggregateRoot` in Domain, saved through an `IRepository<TAggregate>` port
- [The app's database (the app's role, the jobs role, a Tool's owner), over verified TLS](#the-apps-database-the-apps-role-the-jobs-role-a-tools-owner-over-verified-tls) → `LeveeDataSource.Create(configuration, environment, "app")` where the app composes
- [The app's own facts about an operation (which agent may call it, a feature it belongs to)](#the-apps-own-facts-about-an-operation-which-agent-may-call-it-a-feature-it-belongs-to) → an attribute of the app's own, marked `[OperationMetadata]`
- [Who changed a record, and when](#who-changed-a-record-and-when) → `IAggregateHistory.OfAsync(id, ct)` in a handler
- [Who may do what](#who-may-do-what) → the app's one `IAccessPolicy`, in Composition; `IInvitations` in the partition's write, `Joins = Join.Invited` on the invitee's; an `IMemberPrincipal`, `LeveeOptions.Membership`, `IMemberships`; `IMemberships` in the partition's write; `[Operation(..., Joins = Join.Found)]` on the founding write
- [Work after a commit (an email, a vendor call, an integration event)](#work-after-a-commit-an-email-a-vendor-call-an-integration-event) → `IJobs.EnqueueAsync(operation, ...)` from the handler; `AddLeveeOxbow(jobs, o => ...).AddLeveeJobs()` where the app composes
- [Work that runs for minutes, or resumes where it stopped (an agent's turn, a backfill)](#work-that-runs-for-minutes-or-resumes-where-it-stopped-an-agents-turn-a-backfill) → an `IProcess<TInput>`, started with `IJobs.StartAsync`

## Every need

### A brand's look (colors, fonts, corners), for one web or several

- `LeveeTheme`: A LeveeTheme, every role required, rendered by &lt;ThemeVariables Theme="..." /> in the layout's head before &lt;ViteAssets />. Markup says what a thing is by role (bg-primary, text-muted-foreground, rounded-card), never a palette color or a raw value; one stylesheet serves every brand, so another brand is another LeveeTheme. A role of the app's own goes in Colors, mapped in its main.css. ([Webs: Styles and the theme](../web.md#styles-and-the-theme))

### A button on each row of a live list (archive it, mark it done, set its status)

- `dotnet levee generate action`: Start from dotnet levee generate action Archive --on Notes --operation ArchiveNote, over a live page generate live wrote: a post fragment sending the operation as the page's caller, its input filled from the page's route, the row (its id, and the version the reader saw, the row's Version, into the member an IVersionedOperation's ExpectedVersion reads, whatever it's named) and --set, answering the list read again, which is what the stream pushes too; a stale version or a refusal answers that list, 422, saying why above it. The &lt;HxButton Post="@Archive.For(Tenant, item.Id, item.Version)"> goes inside the list's row, so each push renders it with the row's version as it is now. ([Webs: Actions on a live list's rows](../web.md#actions-on-a-live-lists-rows))

### A caller authenticated for a parent (an organization's webhook) that hands work to one of its partitions

- `IParentScopedPrincipal`: A principal that is an IParentScopedPrincipal (ParentKey from authentication, never the input), made where the app authenticates: its partition's operations are held by the database to partitions under that parent (scope.parent otherwise), its routing read is [Operation(..., Level = ScopeLevel.Parent)], and IPartitionClaims deduplicates and routes across the parent's partitions. ([Security: Work handed from a parent to one of its partitions](../security.md#work-handed-from-a-parent-to-one-of-its-partitions))

### A caller bound to one tenant by its credentials (an API key issued to it)

- `IApiKeys`: IApiKeys, taken by the handler of a scope's write (IScopedOperation or CallerScoped, Effects.Write, Idempotency.Conflicts): IssueAsync(operation.Id, access words, expiresAt) answers the key once, returned as the contract's own result with the key [property: Secret]; RevokeAsync(id) from a scope's write; ListAsync() from a scope's read, never [Cached]. The Host adds .AddLeveeApiKeys() to the builder AddLeveeIdentity answers (or to AddAuthentication(LeveeApiKeys.Scheme) without it), and maps LeveeSignIn.Principal(http.User) from a [SignedIn(Caller.Client)] record (string Subject, string ScopeKey, IReadOnlySet&lt;string> Access), an IAccessLimitedPrincipal the dispatcher holds to its access words and its own scope key. ([Sign-in: API keys](../sign-in.md#api-keys))
- `IScopedPrincipal`: A principal that is an IScopedPrincipal, made where the app authenticates, and operations declared CallerScoped = true: they run in its scope, so the input can't name another. ([LEVEE106](../rules.md#levee106-every-operation-declares-its-scope))
- `LeveeApiKeys`: builder.Services.AddLeveeIdentity(...).AddLeveeApiKeys() with Levee.Identity, or builder.Services.AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys() without it; app.UseAuthentication() before MapLeveeOperations(http => LeveeSignIn.Principal(http.User)); keys issued by IApiKeys in a scope's write. ([Sign-in: API keys](../sign-in.md#api-keys))

### A capability: anything a caller, an agent or a job does

- `[Operation]`: An operation: a record in Contracts declared with [Operation(name, access)] and implementing IOperation&lt;TResult>, handled by one internal IOperationHandler in Application. `dotnet levee generate operation` writes both, and its test. ([Operations & the pipeline: An operation](../operations.md#an-operation))

### A change to an operation clients or queued jobs were built against

- `[Retired]`: A member removed from a contract's record leaves its name retired on the record, [Retired("score")], so nothing takes it again with another shape; a new shape is a member of its own, under a name of its own. ([Clients, catalog & MCP: A retired name](../clients.md#a-retired-name))
- `dotnet levee diff`: Keep the old shape beside the new rather than strand them (a member added with a default, a new operation beside the one it replaces). `dotnet levee diff` (and `check`) fails on every change catalog.json doesn't record, naming each that strands a client, a queued job or a kept answer, with its fix; record the change with `dotnet levee catalog --write`, in the same change, where it's reviewed. ([Clients, catalog & MCP: What strands whom](../clients.md#what-strands-whom))

### A check that needs the database (a membership row, a lease)

- `IAdmission`: An IAdmission, run in the operation's transaction before its handler, declaring what it refuses with [Refuses]: in Application when it reads through a port (internal, registered by Composition, which Application's InternalsVisibleTo names), in Composition when it reads nothing of the app's. It decides, and sends, enqueues or calls nothing. ([LEVEE117](../rules.md#levee117-a-check-decides-it-doesnt-act))

### A drain whose receiver acts on what it's sent (a workflow), or a second destination beside a warehouse

- `LeveeEventsOxbowBuilderExtensions`: Another AddLeveeEvents(name, EventsFrom.Now, ...) with a filter of its own (o.Filter.Committed().On&lt;CreateInvoice>()): each drain has its own cursor, buffer and losses, starts where it's told, and takes only what its filter selects, by type. ([Product events: Several drains](../events.md#several-drains))

### A fact the operation itself doesn't say (a trial converted, a quota crossed)

- `[ProductEvent]`: A [ProductEvent] record in Contracts, its members in the contract language, tracked from the handler with context.Track(new TrialConverted(...)): in a write it commits with the audit, and a rollback sends nothing. Only for what no operation says: never an event restating its own operation (InvoiceIssued beside invoices.issue), which is already its event, and never a first (First Invoice Sent): a subject's first of anything is the warehouse's to read, its earliest event of that kind, so no first is tracked and no table of milestones kept. Never a name and a bag of properties. ([LEVEE119](../rules.md#levee119-a-product-event-is-declared-never-improvised))

### A form whose input may be refused

- `LeveeResults`: &lt;HxForm Post="@SaveNote.For(Tenant)"> around the fields, posting to a fragment marked [Fragment("/{tenant}/notes", Method = FragmentMethod.Post)], whose [Parameter]s are the route's values and the form's fields, @inherits Fragment&lt;TData> sending the operation in LoadAsync: refused, by the platform (ErrorKind.Validation) or by the web (return Refuse("text", "Write something first.")), it renders the form again under @if (Refused is not null), answered 422, each error beside the field it names (Refused.For("text"), aria-invalid="true", aria-describedby), swapped where the form is, focus on the field; any other failure fails the render, the layout's &lt;levee-failure>. A post that sends nothing refuses with Http.Refuse("text", "..."). An endpoint of the app's own answers LeveeResults.Invalid&lt;TForm>(...) the same way. ([Webs: Failures and 422](../web.md#failures-and-422))
- `dotnet levee generate form`: Start from dotnet levee generate form NewNote --operation CreateNote --on Notes: a post fragment, NewNote (Fragment&lt;TResult>), sending the operation as the page's caller, its input from the page's route, --set and a field per member the reader types (read as its member's type, refused beside it when it doesn't read), each field named by the key the platform names that member by; refused (the web's check, or the platform's validation failure) it answers its form again, 422, what was typed kept, each error beside its field (aria-invalid, aria-describedby, so &lt;levee-focus> moves to the first); done, it raises NewNoteEvents.Sent (an HxEvent&lt;NewNoteSent> an element listens for) and a toast, and answers the form fresh. &lt;NewNoteForm Tenant="@Tenant" /> goes on the page. ([Webs: Failures and 422](../web.md#failures-and-422))

### A job or a process that runs longer than a minute (a search, a report, a backfill's page)

- `JobOptions`: new JobOptions(...) { Timeout = TimeSpan.FromMinutes(&lt;n>) } on IJobs.StartAsync or IJobs.EnqueueAsync, and context.HeartbeatAsync(ct) inside a step that computes for minutes without sending. Never Oxbow's JobTimeout raised for every job of the node. ([Jobs & processes: A job's timeout](../jobs.md#a-jobs-timeout))

### A job that runs as its enqueuer is now (their roles today, not at enqueue)

- `IJobPrincipals`: An IJobPrincipals in Composition, turning the JobPrincipal stored with each job back into the app's own principal; one restored as someone else cancels the job. ([Jobs & processes: An operation as a job](../jobs.md#an-operation-as-a-job))

### A job whose failure must be recorded (a message marked failed once its sends are spent, a hold released when the work never happened)

- `IDiscardedAs<TDiscard>`: IDiscardedAs&lt;TDiscard> on the job's operation (Effects.Write), Discarded(JobDiscarded discarded) making an internal Effects.Write operation of the same scope kind from the input and the end's codes (discarded.End, discarded.ErrorCode, discarded.MayHaveReached): Levee records the end once and sends it once, as the job's caller in its scope. Never a catch in the handler or a sweep of the app's own over stuck rows. ([Jobs & processes: A job that ends unfinished](../jobs.md#a-job-that-ends-unfinished))

### A job whose vendor send is worthless after a time (a reminder that lands after the appointment)

- `JobOptions`: new JobOptions(...) { Deadline = &lt;when> } on IJobs.EnqueueAsync: past it the job isn't run, and Levee.Http hands nothing that changes the vendor to the transport (job.deadline_passed), checked before the billed record and before every attempt. Never a time check of the handler's own before the send, which a backoff or a slow record outlasts. ([Jobs & processes: A job's deadline](../jobs.md#a-jobs-deadline))

### A key, a password, a token, or an identifier only the handler reads (a tax id)

- `[Secret]`: [Secret] on the property ([property: Secret] on a positional record), an input's of any type, a value object's included: the handler reads it as sent, write-only in every schema, [secret] in the audit, outcomes and events, no unkeyed digest of it kept, a job or process step carrying one sealed (AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = Convert.FromBase64String(settings.UniqueKeySecret)), over a Data Protection key ring every node shares, the secret 32 random bytes or more and a [Secret] of a settings record: the Host refuses to start without it), and answered only by the write that issues it. Its value object's converter writes it as any other; the mark is the member's. ([Security: Redaction](../security.md#redaction))

### A later query in the same operation must see its own pending writes, or a handler answers what the save writes (a root's new Version)

- `IFlush`: IFlush, taken by the handler or the adapter, and flushed: pending writes go out inside the open transaction, which the dispatcher still commits. A handler whose answer carries what the database writes (a versioned edit answering the root's new Version, which the caller's next edit is held to) flushes before it reads it: unflushed, it answers the version the edit started from, and the caller's next edit is refused store.stale. Never SaveChanges. ([LEVEE004](../rules.md#levee004-only-the-dispatcher-saves-and-commits))

### A library that keeps tables of its own (OpenIddict, an identity store)

- `[SeparateContext]`: A context of its own marked [SeparateContext("Library")], registered with AddLeveeSeparateContext&lt;T>: outside every operation, mapping that library's entities alone, so two libraries (OpenIddict's applications and tokens, ASP.NET Core Identity's users) are two contexts. The app's own code never holds one: what it needs of the store is a port, and signing people in is an identity provider's (Signing people in, in production). ([Postgres & RLS: Outside an operation](../postgres.md#outside-an-operation))

### A live screen

- `IChangeSignals`: The operation that changes something raises a signal (RaiseAsync), delivered only if it commits, and the subscription's handler watches (WatchAsync) and reads again. A signal is a kind and a key, never the data. ([Subscriptions: Following changes](../subscriptions.md#following-changes))
- `ISubscription<TItem>`: A subscription: an ISubscription&lt;TItem> declared like an operation, its ISubscriptionHandler streaming items as they change, projected as server-sent events. It holds no transaction, so it reads through operations. ([Subscriptions](../subscriptions.md))
- `LeveeLive`: Start from dotnet levee generate live &lt;Page> --from &lt;Subscription>, which writes the whole of it in the web with its test, given a list operation taking what the subscription takes. In a web, one stream per page: an endpoint answering LeveeClient.Live(subscription, LiveEvent.Push(NoteEvents.Changed, NoteList.For(tenant))), which renders the fragment as the page's caller on each change and pushes it, the page's markup &lt;HxLive Stream="..."> around a &lt;HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed"> holding its first paint (&lt;NoteList Tenant="@Tenant" />), which tells the stream what it loaded so the stream pushes it as it opens only if it changed, and morphs in each push, the event named once as an SseEvent (new("notes")) for both. LiveEvent.Changed and Live="@..." instead where the region's fragment is one the stream can't render as it is (it reads the page's query). ([Webs: Live pages](../web.md#live-pages))

### A nightly run over thousands of rows

- `IProcess<TInput>`: An Oxbow periodic job (AddPeriodicJob, in Composition) whose worker sends an internal, platform operation as a SystemPrincipal; that operation starts an IProcess&lt;TInput> per tenant, so each retries and resumes on its own. Never a hosted loop, which runs on every node. ([Jobs & processes: Scheduled work](../jobs.md#scheduled-work))

### A page or route reached by a link that carries its own token (a note's share link, a receipt opened from an email)

- `LeveeProblems`: A Projection route whose caller is a delegate the Host or Composition supplies (MapSharedNote(http => ...)): the delegate verifies the token and makes a principal scoped to what it opens (an IScopedPrincipal naming that one record), and the access policy grants that principal that one thing. Never a route, in the Host or anywhere, sending an operation as a SystemPrincipal or AnonymousPrincipal with the token in its input for the handler to check: only sign-in sends a credential in its input, since establishing the caller is what it does. ([LEVEE021](../rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes))

### A part of a page htmx fetches, posts to or refreshes

- `[Fragment]`: A Razor component marked @attribute [Fragment("/{tenant}/notes/list")] (Method = FragmentMethod.Post for a form's or a button's), each {name} a [Parameter] it declares by that name; what it shows it loads before it renders (@inherits Fragment&lt;TData>, its LoadAsync sending through an @inject'ed LeveeClient, the markup reading Data), and MapLeveeWeb maps it. The page wires it with Levee.Web's components to the URL the build writes, NoteList.For(tenant): &lt;HxRegion Get="@NoteList.For(Tenant)" Live="@NoteEvents.Changed"> fetches into itself, &lt;HxForm Post="@SaveNote.For(Tenant)"> posts and is answered in its place, &lt;HxButton Post="@..."> sends one thing and morphs its region. No hx-get, hx-post, hx-target, hx-trigger or hx-swap by hand. ([Webs: Fragments](../web.md#fragments))

### A part of a page that shows what the platform answers

- `Fragment<TData>`: A Razor component: @inherits Fragment&lt;IReadOnlyList&lt;NoteView>>, protected override Task&lt;Result&lt;IReadOnlyList&lt;NoteView>>> LoadAsync(CancellationToken ct) => Platform.SendAsync(new ListNotes(Tenant), ct); the markup reads Data, loaded before the one render and never null. A failure is answered as .OrFail() is; a post fragment's validation failure (or return Refuse("text", "...")) is its form's Refused, 422. Never an OnInitializedAsync that awaits (LEVEE036); a component that sends nothing does its work in OnInitialized. ([Webs: Fragments](../web.md#fragments))

### A public API of the app's own design (routes, versions)

- `LeveeApiEndpointRouteBuilderExtensions`: A Projection project: MapLeveeApi(prefix, caller, document) groups the routes, each a minimal-API handler that returns the operation it sends, built from its path, query and LeveeBody&lt;T>, and answered by the dispatcher (.Created(...) for a 201, .Translates(...) for a code it keeps for old clients); the caller a delegate the Host or Composition supplies (MapX(http => ...)); AddLeveeOpenApi(document) documents it. A route that sends more than one operation is hand-written, sending through the Dispatcher and failing through LeveeProblems. ([Clients, catalog & MCP: A public API](../clients.md#a-public-api))

### A read that's costly to answer and asked again (a dashboard, a price list, a report)

- `[Cached]`: [Cached(Seconds = 60)] on the read's [Operation] record: the dispatcher keeps its result per caller, in the scope's partition, until a write there commits or the seconds pass; Shared = true where the result doesn't depend on who asks. No cache, key or invalidation in the handler. ([Caching: You write](../caching.md#you-write))

### A record of each billed vendor call, to reconcile against the vendor's invoice

- `IBilledSends`: Nothing to record: Levee.Http records every send of a [ProviderAction(..., Billed = true)] action before it leaves, in a transaction of its own under the operation's scope, and its outcome after. Read them back with IBilledSends.ListAsync(from, to, ct) in a handler. No ledger, internal operation or Composition dispatcher of the app's own for it. ([Vendor calls: A send the vendor bills for](../providers.md#a-send-the-vendor-bills-for))

### A record of how every operation ended, a refusal included

- `IOperationOutcome`: An IOperationOutcome, told after each operation's unit of work commits or rolls back, with the input and a success's Result redacted as the audit keeps them, within LeveeOptions.OutcomeTimeout: what it keeps, it keeps by dispatching an operation of its own. ([Operations & the pipeline: How an operation ended](../operations.md#how-an-operation-ended))

### A record that outlives the operation's rollback (an attempt kept when what it tried fails)

- `Dispatcher`: An internal operation of its own, sent through the Dispatcher by a Composition class that implements an interface of Application's the handler takes, as a SystemPrincipal it makes there, with who caused it (context.Principal.Subject) a field of the record's input: it commits in a unit of work of its own, whether or not the operation that called it does. A billed vendor send's record is Levee's (Billed = true), never this. ([Operations & the pipeline: A record that outlives its operation's rollback](../operations.md#a-record-that-outlives-its-operations-rollback))

### A rule across several rows that concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer

- `IAggregateRoot`: The rows the rule is about are child rows of one aggregate (a team's members, HasMany(t => t.Members) on the team), the rule a method of its root that refuses the change (Team.StepDown: Error.Conflict when no other lead is left). A change to any child writes the root's row, so of two concurrent changes to two members one is refused as store.stale, and tried again it reads the first's result and the rule refuses it. Not a `for update` in an adapter, raw SQL that a renamed column breaks only at run time; with each row an aggregate of its own, two changes to two rows both commit. ([Aggregates: A rule across rows, without a row lock](../aggregates.md#a-rule-across-rows-without-a-row-lock))
- `IJobs`: One job per item, enqueued by the run's operation, its result checked (var enqueued = await jobs.EnqueueAsync(new IssueBill(tenant, id), new JobOptions(Unique: true), ct); if (!enqueued.IsSuccess) return enqueued.Error;), each its own transaction changing one aggregate, held to its version: Oxbow spreads them across workers and retries each on its own. Unique skips only a job equal to one still to run, so the job's handler checks what's persisted (the bill already issued) before it acts. Not a worker claiming a batch with `for update skip locked`. ([Aggregates: A rule across rows, without a row lock](../aggregates.md#a-rule-across-rows-without-a-row-lock))

### A test of a vendor's webhook, posting what the vendor would

- `LeveeStandardWebhook`: LeveeStandardWebhook.Delivery("/webhooks/&lt;vendor>/&lt;connection>", key, body, eventId) sent with the Host's test client: the delivery goes through MapLeveeWebhook, its signature verified and the delivery kept and processed as production's; the test then waits for what processing committed. A source signed another way is posted as its vendor documents, against a vector the vendor publishes. ([A vendor's deliveries: Testing it](../inbound.md#testing-it))

### A test of the pipeline as production runs it

- `LeveePostgres`: The scaffold's PipelineFixture: the Host's own composition (WebApplicationFactory&lt;Entry>) on LeveePostgres.StartAsync, migrated as the owner and connected as the app's role, held to row-level security. Each test sends operations through the Dispatcher as a principal in a tenant of its own; an adapter is tested over a fake of its vendor's wire. The Host's logs go to the test's output (TestOutputLogs), so an internal failure shows what threw. A vendor a job or process calls is faked in the fixture's own Host, the one that works the queue, and a process's test interrupts it on purpose (a vendor answering with a wait for one step) and asserts it resumed there. ([Testing](../testing.md))

### A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format: a serial number, a registration)

- `[ValueObject]`: A value object in Kernel with a converter of its own, declared [ValueObject(typeof(string))] so every schema shows the scalar it's written as; a fixed format is declared on it, [ValueObject(typeof(string), Pattern = "^[A-Z0-9]{8}$")], and its converter refuses what doesn't match, so no handler checks it. ([Value objects: You write](../value-objects.md#you-write))

### A vendor call that acts once per send the app decides on (a charge each billing period, a message each event that calls for one)

- `[ProviderAction]`: [ProviderAction("name", Acts.ByKey)], keyed by a send id it takes as a parameter: WithIdempotencyKey(sendId). The key names each distinct send the app means: give each intended send its own stable key, made of what durably names it (the subscription and its billing period, the id of the event that calls for a message) and copied into the input of the job that sends by the operation that decides to send, so every rerun of one send repeats it (a job's retry, a run after a crash) and the next send gets its own; the handler that calls the port passes operation.SendId through, never builds a key of the entity's id where it sends; context.NewId() only in an operation that runs once, held by an idempotency key (its caller's, or the one a process's step sends it under); the entity's id alone only for an action meant once per entity, ever. ([Vendor calls: What a key names](../providers.md#what-a-key-names))

### A vendor call that's billed per request

- `[ProviderAction]`: [ProviderAction(..., Billed = true)], and SendIdHeader = "..." where the vendor takes a request's id: Levee records each send before it leaves, in a transaction of its own under the operation's scope, and its outcome after, so neither a rollback nor a crash mid-send loses a charge; read them back with IBilledSends. Sent only from an operation's handler; a test of the adapter alone registers services.AddLeveeBilledSendRecorder() (Levee.Testing) and asserts its Sends, and a pipeline test fakes the vendor's wire (services.AddLeveeVendorWire("&lt;provider>")) and reads IBilledSends: a development stand-in adapter never reaches Levee.Http, so a test through it proves no send was recorded. Sent again within the call only after an attempt that failed before it reached the wire; one the vendor may have answered comes back transient, for its caller to decide. A send whose credential the vendor refused keeps Failure provider.credential_refused, and the send Levee makes again after it names it, BilledSend.RetryOf. No record of the app's own. ([Vendor calls: A send the vendor bills for](../providers.md#a-send-the-vendor-bills-for))

### A vendor credential chosen per call (a tenant's own key, the platform's), where the vendor reads it: a bearer token, a header, the query, or a segment of the URL's path

- `ProviderCredential`: The action takes a ProviderCredential made at the adapter's edge from the connection the app chose, ProviderCredential.Bearer(&lt;yourConnectionId>, &lt;yourToken>), .Basic(&lt;yourConnectionId>, &lt;yourUsername>, &lt;yourPassword>), .Header(...), .Query(...), or .Path(&lt;yourConnectionId>, &lt;yourKey>) into the segment the action's path names ProviderCredential.InPath (ProviderRequest.Get($"{ProviderCredential.InPath}/&lt;your-path>")), and sends it WithCredential(credential): it goes to the wire alone, escaped as a path segment where it's one, and no log, span, exception or VendorSend shows it; the billed send's record names the connection. A vendor that refuses it is answered reply.CredentialRefused() in the action's read. Never a key interpolated into the path by hand, or set by WithHeader or WithQuery. ([Vendor calls: Which connection it was made with](../providers.md#which-connection-it-was-made-with))
- `Sealed<TCredential>`: A tenant's own: a [Credential] sealed partial record of string members, its secrets [property: Secret], held on the app's connection aggregate as Sealed&lt;TCredential>, set by its own methods with Sealed.Of(credential) from an operation whose input carries it [property: Secret]; the port takes the Sealed&lt;TCredential>, and the adapter sends it as ProviderCredential.Bearer(sealed, c => c.&lt;YourKey>) (or .Basic(sealed, c => c.&lt;YourUsername>, c => c.&lt;YourPassword>), .Header, .Headers, .Query, .Path, or .ClientCredentials for its own OAuth client, registered with AddLeveeConnectionClientCredentials). The first send after it's set is a job that loads the connection. One that doesn't open answers provider.credential_unreadable, its key out of reach provider.credential_unavailable, nothing sent. Every open is told to the app's ICredentialOpenings, registered in Composition (services.AddScoped&lt;ICredentialOpenings, &lt;YourOpeningsLog>>()), off the send's path. Never a credential in a plain column, nor its text passed to the adapter. ([A tenant's vendor connection](../connections.md))

### A vendor credential read from several headers together (an account's id and its key), chosen per call

- `ProviderCredential`: ProviderCredential.Headers(&lt;yourConnectionId>, ("&lt;Your-Account-Header>", &lt;yourAccountId>), ("&lt;Your-Key-Header>", &lt;yourKey>)), sent WithCredential(credential): one connection on the billed send's record, every part held to the wire on every attempt, none in a log, span, exception or VendorSend, refused as a whole by reply.CredentialRefused() and had again whole by a ProviderCredentialExchange. Never a part set by WithHeader beside it. ([Vendor calls: A credential in several headers](../providers.md#a-credential-in-several-headers))

### A vendor that reads an action's idempotency key from a query parameter or a member of the body, not a header

- `[ProviderAction]`: [ProviderAction("name", Acts.ByKey, KeyQuery = "&lt;your_key_parameter>")], and WithIdempotencyKey(sendId) puts the key there; or KeyMember = "&lt;your_key_member>", the body's top-level member as the wire names it, which the body carries equal to the key WithIdempotencyKey(sendId) is handed. One of KeyHeader, KeyQuery, KeyMember, where the vendor's reference documents the key for that endpoint; never the key set by WithQuery, written into the path, or a body that doesn't carry it. ([Vendor calls: Where the key goes](../providers.md#where-the-key-goes))

### A vendor token the app exchanges itself, per connection (its connections in its own database, so not one registration's client credentials), had again when the vendor refuses it

- `ProviderCredential`: The action takes a ProviderCredentialExchange and sends WithCredential(exchange), its read answering reply.CredentialRefused() where the vendor refuses the token (a 401): Levee has the credential from the exchange before the send, and on that refusal has it again (the refused one handed in, never handed back) and sends once more, the second billed send recorded as a retry of the first (BilledSend.RetryOf), the first's Failure provider.credential_refused. The adapter passes (refused, ct) => &lt;yourTokens>.TokenAsync(&lt;yourConnectionId>, refused, ct), answering ProviderCredential.Bearer(&lt;yourConnectionId>, &lt;yourToken>). No 401 loop, second send or retry link of the app's own. ([Vendor calls: A token the app exchanges itself](../providers.md#a-token-the-app-exchanges-itself))

### A vendor whose API takes a bearer token the app's own client id and secret are exchanged for (OAuth 2.0 client credentials)

- `ClientCredentials`: A settings record with the token endpoint, client id and [property: Secret] client secret, and AddLeveeClientCredentials&lt;TSettings>(settings => new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret)) on what AddLeveeProvider&lt;TClient, TSettings> returns: Levee exchanges the token, keeps it until a skew before it expires, has it once however many sends wait, sends it on every attempt, and sends again once on a 401, the second recorded as a retry of the first; a client the vendor refuses is provider.credential_refused. No token endpoint client, cache or authentication handler of the app's own. ([Vendor calls: OAuth 2.0 client credentials](../providers.md#oauth-20-client-credentials))

### A vendor's API over HTTP

- `[Provider]`: A typed provider client in its adapter: a class marked [Provider("name")] taking ProviderClient&lt;itself>, each action a method marked [ProviderAction] by what it does at the vendor (Acts.Reads, Acts.Idempotently or Acts.ByKey), its records mapped into the app's own types. Never an HttpClient of its own. ([Vendor calls: The typed client](../providers.md#the-typed-client))
- `dotnet levee generate adapter`: `dotnet levee generate adapter Acme --port IPrices --transport http --acts reads` writes the port's adapter over a typed provider client, its registration and selection, and a test over a fake of the vendor's wire, red until the vendor's answer is mapped; previewed until `--write`, and never over an edit. ([Vendor calls: Scaffolding an adapter](../providers.md#scaffolding-an-adapter))

### A vendor's callback answered with what an operation returns (a synchronous webhook)

- `LeveeHttpRequestExtensions`: A Projection route in MapLeveeApi's group, as any public route, its LeveeBody&lt;T> the vendor's payload; its caller the delegate the Host or Composition supplies, which reads Request.LeveeRawBodyAsync(maxBytes, ct), looks up the connection's secret where the app composes, verifies the vendor's signature over those bytes (an HMAC compared with CryptographicOperations.FixedTimeEquals, or the vendor's public key over its timestamp and payload) and makes a principal for that connection, or null for 401. The route's LeveeBody&lt;T> binds the same bytes; a body over the cap is 413. Never a signature checked in the operation, a SystemPrincipal sending what a webhook says, or the body read again from the stream. ([Clients, catalog & MCP: A webhook](../clients.md#a-webhook))

### A vendor's deliveries kept before they're answered, then processed as the connection, each write once

- `LeveeInboundServiceCollectionExtensions`: AddLeveeInbound&lt;TSource, TRecord>(name, o => o.ConnectFrom&lt;TRoot, TKey>([r => r.&lt;YourKeySlotA>, r => r.&lt;YourKeySlotB>], k => k.&lt;YourSecret>, where: r => r.&lt;YourEnabled>)) in Composition: the connection is the app's aggregate root, its webhook key a [Credential] record of its own sealed on it (two slots while a rotation overlaps), the route's {connection} its key; Levee reads the root, binds each delivery where the row's table isolation puts it (its scope, its parent, or the platform), makes its caller (ConnectionInScope, ConnectionUnderParent, or the system), and opens the keys as a delivery is accepted. A key the app's settings hold is o.Connect = (services, connection, ct) => ..., making its InboundConnection. Never a key opened by hand in Connect (LEVEE126). ([A vendor's deliveries](../inbound.md))

### A vendor's deliveries that didn't process, looked at and processed again

- `IInboundDeliveries`: IInboundDeliveries in a handler: ListAsync(source, since, take, ct) for what was received and how each ended (never its payload), ReplayAsync(delivery, ct) from a write's handler to process one that failed, was refused or rejected again, with a new budget of attempts and what its writes committed kept. A tenant's operation reaches its own; a parent's delivery is replayed by a platform operation. ([A vendor's deliveries: Looked at, and replayed](../inbound.md#looked-at-and-replayed))

### A vendor's webhook (a signed callback: an inbound text, a payment's event)

- `ConnectionInScope`: A [Credential] record of the webhook key's own ([property: Secret] string Secret), sealed on the connection's aggregate root in two slots (Sealed&lt;TKey>? WebhookKeyA, WebhookKeyB, and which is newest: a rotation writes the other, the app's own job clears the older after the vendor's window), and o.ConnectFrom&lt;TRoot, TKey>([r => r.WebhookKeyA, r => r.WebhookKeyB], k => k.Secret, InboundKeyText.&lt;YourText>, where: r => r.Enabled) on its AddLeveeInbound; the route's {connection} is the root's key, its table isolated by EnableScopeIsolation, EnableScopeParentIsolation or ShareAcrossScopes, and the access policy grants ConnectionInScope or ConnectionUnderParent by its Source, or the system. Never a lookup of the key in Connect. ([A vendor's deliveries: From a connection](../inbound.md#from-a-connection))
- `IInboundSource<TRecord>`: An IInboundSource&lt;TRecord> in a Projection (EventId from what the signature covers, Verify over the raw envelope with the connection's material, DeliverAsync sending through its InboundSender: DecideAsync for a read that decides what follows, WriteAsync(step, write) for each write), registered where the app composes with AddLeveeInbound&lt;TSource, TRecord>(name, o => o.Connect = ...) and mapped with MapLeveeWebhook&lt;TSource>("/webhooks/&lt;vendor>/{connection}"). The delivery is kept before the vendor is answered 2xx, and processed after as the connection's principal, bound to where it was accepted. Never a signature checked in the operation, nor the operations sent from the request. ([A vendor's deliveries](../inbound.md))
- `LeveeWebhookEndpointRouteBuilderExtensions`: app.MapLeveeWebhook&lt;TSource>("/webhooks/&lt;vendor>/{connection}") in the Host, for an IInboundSource&lt;TRecord> registered with AddLeveeInbound: the body read once under its cap, the connection read, the signature verified with its material, the delivery kept with its processing, then 2xx; a duplicate is 2xx too, an unknown connection or a signature that doesn't verify 401, a body over the cap 413, and the inbox or the connection's store unavailable 503. Never 4xx for the payload's shape. ([A vendor's deliveries](../inbound.md))

### A webhook's delivery written once across an organization's projects, and its conversation kept in the project it began in

- `IPartitionClaims`: IPartitionClaims, taken by the handler of the partition's write its IParentScopedPrincipal sends: ClaimAsync(ClaimKind.Dedup, "event:&lt;connection>:&lt;id>") not Acquired is a duplicate, answered without writing; ClaimAsync(ClaimKind.Route, "conversation:&lt;line>:&lt;phone>") held by another Partition fails the write with that partition, and the route sends it there. FindAsync(key) from the parent-level routing read. ([Security: Work handed from a parent to one of its partitions](../security.md#work-handed-from-a-parent-to-one-of-its-partitions))

### A write a client may send again (a lost answer, a retry)

- `Idempotency`: Its Idempotency on [Operation] (an edit is Idempotent; a create whose caller picks the id, Conflicts), and an idempotency key on the send (the Idempotency-Key header, or Levee.Client's own): sent again, it answers the first result instead of writing twice. A result carrying a [Secret] isn't kept, so its repeat answers idempotency.replayed. ([LEVEE105](../rules.md#levee105-operations-with-effects-declare-their-idempotency))

### A write derived from a root it only read (a summary, a recompute), which an older one mustn't land over

- `IReadVersionedOperation<TId>`: An IReadVersionedOperation&lt;TId> naming the root it read (ReadRootId) and the version it read it at (ReadVersion, the root's Version): moved since, the call is refused store.stale as the root loads or as the call commits, and nothing it wrote commits. ([Aggregates: A write held to a root it only read](../aggregates.md#a-write-held-to-a-root-it-only-read))

### Agents calling the platform's operations as tools

- `LeveeMcpBuilderExtensions`: WithLeveeOperations on the app's MCP server: a tool per operation a client may call, through the dispatcher, as the principal it resolves; tools/list shows a caller what the app's IAccessPolicy.ListsAsync lists to them, and a tool it hides, called anyway, is refused as before. ([Clients, catalog & MCP: MCP](../clients.md#mcp))

### An adapter's own setup (a provider's typed client, its options, a vendor's SDK)

- `[AdapterSetup]`: An internal static method in its Adapter project marked [AdapterSetup], taking (IServiceCollection services, IConfiguration configuration): every composition root's AddLeveeOperations calls it, so no Host or Composition registers the adapter's needs by hand. ([LEVEE118](../rules.md#levee118-an-adapters-setup-is-its-registrations-to-call))

### An agent's tools, or a client's list of operations, showing only what its caller may call

- `IAccessPolicy`: ListsAsync on the app's IAccessPolicy, beside AuthorizeAsync: true when some scope would grant the operation to the principal, by the same access words, with no input or scope to judge. MCP's tools/list and GET /ops leave out what it doesn't list; it never grants, since every call is still AuthorizeAsync's, refused as before. ([Security: What a caller is shown](../security.md#what-a-caller-is-shown))

### An edit two people may make at once

- `IVersionedOperation<TId>`: An IVersionedOperation&lt;TId> naming the root it edits (RootId) and the version its caller saw (ExpectedVersion, a view's Version): a stale edit is refused as store.stale before the handler acts on it. ([LEVEE114](../rules.md#levee114-a-versioned-operation-writes))

### An event a response raises in the browser, which an element listens for

- `HxEvent<TDetail>`: A static readonly HxEvent&lt;TDetail> field in the web or its shared Web project (public static readonly HxEvent&lt;NoteSaved> Saved = new("note-saved"), the detail a record of text, numbers, booleans, lists and records), raised with Http.Response.Trigger(NoteEvents.Saved, new NoteSaved(...)); the build writes ui/.levee/events.d.ts, so an element's this.on(document, 'note-saved', e => e.detail.text) type-checks. A toast is Levee's own: Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail("Saved.")). ([Webs: Events a response raises](../web.md#events-a-response-raises))

### Another service, a CLI or a web calling the platform

- `LeveeClient`: Levee.Client in a Client project: AddLeveeClient with a Contracts project's LeveeCatalog, then SendAsync(operation) for a typed Result, a write retried under one idempotency key. Never an HttpClient of its own aimed at /ops. ([Clients, catalog & MCP: You write](../clients.md#you-write))
- `LeveeDeviceSignIn`: var device = new LeveeDeviceSignIn(http, "&lt;your-device-client>") with http.BaseAddress the Host; var code = await device.StartAsync(ct); show code.Value.UserCode and code.Value.VerificationUri; var tokens = await device.WaitAsync(code.Value, ct); then a LeveeClient whose HttpClient sends tokens.Value.AccessToken as its bearer, and RefreshAsync(tokens.Value.RefreshToken) before it expires. It asks for offline_access. ([Sign-in: A device](../sign-in.md#a-device))

### Data about a person (a name, a phone number, an email)

- `[Personal]`: [Personal] on the property ([property: Personal] on a positional record): answered, but kept out of the append-only audit, outcomes and product events. A keyed write's answer is kept as answered for the key's lifetime (24 hours, until Levee's jobs sweep it, or the owner's SweepExpiredKeys in an app whose processes work no queue), so a retry gets it back: a write whose answer needn't carry a personal value answers its id, and the caller reads the rest. ([LEVEE116](../rules.md#levee116-a-read-answers-no-secret))

### Data that belongs to one tenant (a team, a household, an account)

- `IScopedOperation`: An operation whose input names its scope (IScopedOperation.ScopeKey), each table it reads held to that scope by row-level security (LeveeSchema.Isolation), so it sees only that scope's rows. An operation over every tenant is Platform = true; one over none, Unscoped = true. ([LEVEE106](../rules.md#levee106-every-operation-declares-its-scope))

### Everything since a client last asked (a sync, an export, a partner's poll), none of it missed, even a row whose transaction commits late

- `FeedCursor`: The table's entity HasFeed() in the model and EnableFeed(table, key) in its migration; the read is the entity's set with its Where filters, AfterAsync(cursor, take, ct), answering a FeedPage&lt;T> whose Next the contract carries back to the client as a FeedCursor. Never "where id > last" or "where created_at > last": a row whose transaction took a lower id or an earlier time and committed later is behind the cursor for good. ([Postgres & RLS: A feed](../postgres.md#a-feed))

### Field descriptions kept in one vocabulary, not repeated on each member

- `[Vocabulary]`: [assembly: Vocabulary(typeof(Terms))] in Contracts, over a static class of const strings, each named as the member it describes and saying what it is (public const string LastName = "Surname as on record."): every member written as lastName is described by it in catalog.json and every schema, with no [Description] of its own. Required = true refuses a member with no term. ([Clients, catalog & MCP: Field descriptions](../clients.md#field-descriptions))

### One of several adapters, chosen at run time by name (a launcher per workbench)

- `IAdapters<TPort>`: [Port(Many = true)] with each adapter named ([Adapter("ecs")]), taken as IAdapters&lt;TPort> and asked for one by name: never a service locator. Where a deployment offers only some (a vendor it has no account with), [Port(Many = true, OfferedBy = "Texting:Offered")] and that setting lists them (sandbox, acme): one not offered isn't registered and its [Settings(Adapter = ...)] record isn't asked for, so never a dummy key or a nullable setting to get past the start. ([The shape of an app: Ports and adapters](../shape.md#ports-and-adapters))

### Pages a browser shows (a marketing site, the app, an admin)

- `LeveeWebServiceCollectionExtensions`: A Web project (&lt;LeveeRole>Web&lt;/LeveeRole>) referencing Levee.Web: AddLeveeWeb(), AddLeveeClient(LeveeCatalog.Catalog, ...) with the browser's credentials forwarded by a DelegatingHandler, then MapLeveeWeb&lt;App>(). Its pages are Razor components rendered on the server; what changes after the first paint is a fragment (a component marked [Fragment("/route")], @inherits Fragment&lt;TData>) loading what it shows through the LeveeClient before it renders, wired by &lt;HxRegion>, &lt;HxForm> and &lt;HxButton>. An image a component shows sits beside its .razor file (Features/Tickets/empty-state.png): the build writes TicketCard.Images.EmptyState, which &lt;Picture Image="@TicketCard.Images.EmptyState" Alt="No tickets yet" /> renders in AVIF and WebP at a few widths with its width and height (the web's ui/package.json lists sharp, which its Vite build encodes with); never an &lt;img src> naming the file (LEVEE042). No handler, DbContext, HttpClient or vendor of its own. ([Webs: You write](../web.md#you-write))

### Product analytics: what every caller did, without instrumenting each screen

- `IEventDrain`: AddLeveeOxbow(jobs, ...).AddLeveeJobs().AddLeveeEvents("warehouse", EventsFrom.Beginning, sp => new MyDrain(...), o => { o.DataSource = _ => LeveeDataSource.Create(configuration, environment, "drain"); o.Filter.WithoutSubjects(SubjectKind.Operator); }) and an IEventDrain: every operation is already an event, nothing tracked by hand for what an operation does; committed writes read from the audit (complete, replayable), the rest observed in the process (best effort), all redacted. The company's staff are left out by their principal's SubjectKind.Operator in the drain's filter, never a flag of the app's own; a warehouse's drain is never filtered to declared events alone. Rename or leave one out with [ProductEvent] on the operation; an internal read (Internal = true, sent by the platform itself: a credential checked, a lookup on every request) is none unless it's marked [ProductEvent]. ([Product events](../events.md))

### Recompute or migrate every row, without flooding the queue

- `IPageQueued<TCursor>`: A process that walks the rows a page at a time: context.EachPageAsync("&lt;your-walk>", &lt;start>, after => new &lt;YourPage>(after), ct), each page an operation of the app's that reads the roots past the cursor (keyset, its own order) and enqueues one job per root (new JobOptions(Queue: "&lt;your-queue>", Unique: true)) in its own transaction, answering a record implementing IPageQueued&lt;TCursor> (Queued, Next, Done). The queue's MaxWorkers sets the rate on each node, Oxbow's QueueOptions.RateLimit across them. Never one operation that reads every row, nor jobs enqueued from a loop outside a step. ([Jobs & processes: A backfill, a page at a time](../jobs.md#a-backfill-a-page-at-a-time))

### Rows that belong to something above the tenant (an organization's members and vendor connections, read by each of its projects)

- `LeveeMigrationBuilderExtensions`: The scope stays the partition's (project:mode). One table names each partition's parent: EnableScopeParents("projects", "Id", "OrganizationId"), after that table's own EnableScopeParentIsolation. Each parent's table is EnableScopeParentIsolation(table, "OrganizationId", "uuid"): every partition of that parent reads its rows, no other does, and only platform operations write them, so a query needs no filter of its own. Never ShareAcrossScopes for one organization's rows, nor a filter by its id in each handler. ([Postgres & RLS: Setup, as the owner](../postgres.md#setup-as-the-owner))

### Script a page runs in the browser (a picker, a relative time, a menu)

- `ViteAssets`: A light-DOM element around markup the server rendered: ui/src/elements/x-name.ts default-exporting class XName extends LeveeElement, its work in connected(signal) through this.on, this.every and this.later, so it ends with the connection. The loader defines it the first time a page shows &lt;x-name>. It renders no HTML and fetches nothing (htmx does); what it, or a library it hosts, builds and a morph must keep, its class declares: static override readonly owns = 'children' (or the attributes it sets). ([Webs: Scripts as elements](../web.md#scripts-as-elements))

### Seeing what the platform serves (every operation, its input, result and errors)

- `dotnet levee catalog`: Builds the Host and lists every operation it serves; `--json` prints it as it's published. ([Clients, catalog & MCP: What's in it](../clients.md#whats-in-it))

### Settings: a vendor's address and key, a limit, a feature's switch

- `[Settings]`: A record of them marked [Settings("Section")], its parameters the settings (nullable or defaulted where the app can do without one, [property: Secret] on a key, partial when it holds one), in Application if a handler takes it, in the Adapter project if an adapter does; taken by constructor, never IConfiguration or IOptions. ([The shape of an app: Settings](../shape.md#settings))

### Signing in while developing with no web: curl, an MCP client, a test over HTTP

- `LeveeDevelopmentToken`: A Development token as the bearer: dotnet levee token sub=ada tenant=acme prints one, and a test makes one with LeveeDevelopmentToken.For(("sub", "ada"), ("tenant", "acme")), each value a claim of its name the Host's AddLeveeDevelopment() reads, so its principal is made by the delegate production's token goes through. Development only; never a token format decoded and written by hand. ([Webs: Signing in](../web.md#signing-in))

### Signing in while developing, before the app's identity provider is wired

- `LeveeDevelopmentAuthentication`: In Development only: each web's AddAuthentication().AddLeveeDevelopmentSignIn(new("sub", "Subject"), new("tenant", "Tenant")) with app.MapLeveeDevelopmentSignIn(), its fields the app's (the claims its identity provider's tokens carry); /_levee/sign-in asks for them, no password, the web holds the token in its cookie and ForwardCredentials forwards it, only for a caller who signed in, as a bearer token. The Host's AddAuthentication().AddLeveeDevelopment() makes each field a claim of its name, so the one delegate MapLeveeOperations takes makes the principal in Development and in production alike. Either refuses to start outside Development; there the identity provider's take the same places, and nothing between them changes (Signing people in, in production). ([Webs: Signing in](../web.md#signing-in))

### Signing people in, in production (staff, members, customers: a password, a passkey, an external login)

- `IGuestPrincipal`: A record marked [SignedIn(Caller.Guest)], internal sealed record Guest(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal, in Composition (public in the Host, where there's none, for its tests); o.SignIn.Guests(p => new &lt;YourKeepGuestWork>(p.Partition, p.Member)) in AddLeveeIdentity, an internal, idempotent write in the guest's partition whose handler grants the member (IMemberships.GrantAsync); a web's page links to /_levee/guest?returnUrl=/&lt;your-path> (MapLeveeSignIn maps it), and tells a guest from a person with User.LeveeCaller(). ([Sign-in: Guests](../sign-in.md#guests))
- `LeveeEndpointRouteBuilderExtensions`: No Levee.Identity: each web signs its user in with AddCookie and AddOpenIdConnect (SaveTokens = true, MapInboundClaims = false) and forwards the saved access token as a bearer token; the Host validates it with AddJwtBearer (MapInboundClaims = false), and the delegate MapLeveeOperations takes makes the app's Principal from its claims, a person an IMemberPrincipal from sub alone. Never a credential table of the app's, a token hashed by hand, an operation that verifies a credential, or a cookie a web writes itself. ([Sign-in: An external provider](../sign-in.md#an-external-provider))
- `LeveeIdentityServiceCollectionExtensions`: builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment) and app.MapLeveeIdentity() after app.UseAuthentication() and app.UseAuthorization(), the principal app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)) from [SignedIn] records; the Tool's owner work runs LeveeIdentitySetup (migrations, grants, the web's client). An external provider instead: JwtBearer and a delegate of the app's. ([Sign-in](../sign-in.md))
- `LeveeIdentitySetup`: In the Tool, as the owner, every deploy: await LeveeIdentitySetup.MigrateAsync(owner, ct); LeveeIdentitySetup.Grants("identity") after LeveeSchema.Roles(app, jobs, "identity"); await LeveeIdentitySetup.WebClientAsync(owner, id, secret, redirect, signedOut, ct) for each web, ScopedClientAsync(owner, id, secret, scopeKey, ct) for a tenant's server, PlatformClientAsync for the platform's own. ([Sign-in: You write](../sign-in.md#you-write))
- `LeveeSignIn`: builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration) (Identity:Authority, Identity:ClientId, Identity:ClientSecret; http allowed in Development alone) and app.MapLeveeSignIn() (POST /_levee/sign-out, GET /_levee/guest?returnUrl=/ starts a guest, a page links it); User.LeveeCaller() tells a guest from a person; each platform call forwards await http.GetTokenAsync("access_token"); a web's test signs in with Levee.Testing's LeveeWebSession.CookieAsync. ([Webs: Signing in](../web.md#signing-in))
- `LeveeWebSession`: request.Headers.Add("Cookie", await LeveeWebSession.CookieAsync(web.Services, "&lt;your-access-token>", ("sub", "ada"), ("levee_caller", "person"))): the web's own cookie, holding that access token for an hour, which each platform call forwards as its bearer; assert what the stubbed platform was sent. ([Webs: Signing in](../web.md#signing-in))
- `[SignedIn]`: The app's principal records marked [SignedIn(Caller.Person)] (an IMemberPrincipal, (string Subject)), [SignedIn(Caller.Client)] (an IScopedPrincipal, (string Subject, string ScopeKey)), [SignedIn(Caller.Platform)] ((string Subject)) and [SignedIn(Caller.Guest)] (an IGuestPrincipal, (string Subject, string ScopeKey)), internal in Composition, or public in the Host where there's none; the Host maps app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)). ([LEVEE044](../rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes))

### Something from outside the application (data, a vendor, a store)

- `[Port]`: A port: an interface in Application marked [Port], named for the need, implemented in an Adapter project. Several, chosen by a setting: [Port(SelectedBy = "Providers:Name")], and [Adapter("name")] on each. ([The shape of an app: Ports and adapters](../shape.md#ports-and-adapters))

### State with rules of its own (an order, an account)

- `IAggregateRoot`: An aggregate: its root an IAggregateRoot in Domain, changed only through its own methods, loaded whole and saved through an IRepository&lt;TAggregate> port its adapter implements; a part that needs a table (a unique index, a key of its own) is a child row of its own table, held in one collection of the root (HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired()), its scope the root's; a value with no constraint of its own is a complex type on the root's row. ([Aggregates: You write](../aggregates.md#you-write))

### The app's database (the app's role, the jobs role, a Tool's owner), over verified TLS

- `LeveeDataSource`: LeveeDataSource.Create(configuration, environment, "app") where the app composes, one per login ("jobs" for AddLeveeOxbow, "owner" in a Tool), from Postgres:Host, Postgres:Database, Postgres:RootCertificate and Postgres:Logins:&lt;login>:Username/Password: SSL Mode=VerifyFull outside Development, never NpgsqlDataSource.Create from a connection string. ([Postgres & RLS: TLS to Postgres](../postgres.md#tls-to-postgres))

### The app's own facts about an operation (which agent may call it, a feature it belongs to)

- `[OperationMetadata]`: An attribute of the app's own, marked [OperationMetadata] and put on the operation: captured into the catalog (descriptor.Get&lt;T>()), where the access policy and every projection read it. ([Operations & the pipeline: An operation](../operations.md#an-operation))

### Who changed a record, and when

- `IAggregateHistory`: OfAsync(the root's id), in a handler: read from the audit every write already records, held to the operation's scope. No history table of the app's own. ([Postgres & RLS: Per operation](../postgres.md#per-operation))

### Who may do what

- `IAccessPolicy`: The app's one IAccessPolicy, in Composition (or the Host), asked once per operation before its unit of work opens: it decides by the operation's access and its scope (request.Scope.Key), and declares what it refuses with [Refuses]. Handlers never authorize. ([LEVEE113](../rules.md#levee113-an-access-policy-decides-by-scope))
- `IInvitations`: IInvitations, taken by the handler of the partition's write: InviteAsync(address, role, expiresAt) (an address [property: Personal] on the contract; a role granting more than the inviter holds is access.beyond_issuer; inviting again refreshes it), RevokeAsync(id), ListAsync(); the invitee's own unscoped MineAsync() and DeclineAsync(id); accepting is the invitee's write in the partition, [Operation(..., Effects = Effects.Write, Joins = Join.Invited)], matched against the provider's IVerifiedAddresses (scope.uninvited when none names them). Its email is the app's internal operation, declared o.Membership(m => m....Invitations(invite => new &lt;YourSendInvitation>(invite.Address, invite.Partition, invite.Role, invite.Expires))) and enqueued as a job with the invitation. ([Security: An invitation by address](../security.md#an-invitation-by-address))
- `IMemberPrincipal`: A principal that is an IMemberPrincipal (the token's sub alone), roles declared once with LeveeOptions.Membership(m => m.Role("owner", "owner", "member").Role("member", "member")), and IMemberships.GrantAsync in the write that adds someone: the partition's operations admit only its members whose role grants their access, held by the database, with no IAdmission of the app's. ([Security: A subject in many scopes](../security.md#a-subject-in-many-scopes))
- `IMemberships`: IMemberships, taken by the handler of the partition's write (IScopedOperation, Effects.Write): GrantAsync(subject, role) adds or changes a member, RevokeAsync(subject) removes one, each in the operation's own transaction; refusing to leave the partition with no holder of its top role answers scope.last_owner. MineAsync() from an unscoped read lists the caller's own partitions. ([Security: A subject in many scopes](../security.md#a-subject-in-many-scopes))
- `Join`: The app's founding write, an IScopedOperation whose key the app picks (a fresh id, or a slug), declared [Operation(..., Effects = Effects.Write, Joins = Join.Found)]: the caller (an IMemberPrincipal) becomes the partition's top role as its unit of work opens, in the same transaction as the handler's own write; a partition with a member or any audited write is scope.taken. ([Security: A tenant founded by a person](../security.md#a-tenant-founded-by-a-person))

### Work after a commit (an email, a vendor call, an integration event)

- `IJobs`: A job: IJobs.EnqueueAsync an operation from the handler, in its transaction, so it's queued only if the operation commits, and run at least once. Never a table or a loop of the app's own. ([Jobs & processes: Committed together](../jobs.md#committed-together))
- `LeveeOxbowServiceCollectionExtensions`: AddLeveeOxbow(jobs, o => o.Queues["default"] = ...).AddLeveeJobs() where the app composes, jobs the jobs role's data source (LeveeDataSource.Create(configuration, environment, "jobs")), never the app's: a process runs jobs only from the queues it works, and one that works none only enqueues, so every queue the app's jobs name is worked by some process. ([Jobs & processes: Which process works which queue](../jobs.md#which-process-works-which-queue))

### Work that runs for minutes, or resumes where it stopped (an agent's turn, a backfill)

- `IProcess<TInput>`: A process: an IProcess&lt;TInput> in Application, started with IJobs.StartAsync, each step a ProcessContext.StepAsync recorded once it succeeds, so a rerun resumes. Each step sends an operation, which commits on its own under a key Levee makes of the process, the step and what the write is, so a rerun of the step gets what it committed back instead of running its handler again, whatever order it sends in (the same write twice in one run is refused); a vendor's send is an Effects.External operation the step sends, keyed from the process's input, since its handler runs again if the run ends before it commits. ([Jobs & processes: Long-running work](../jobs.md#long-running-work))
