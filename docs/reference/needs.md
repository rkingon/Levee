# Needs

<!-- generated from each [Brief] in Levee's packages and the tool by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What `dotnet levee brief` prints, as a page: each need an app meets, what to write for it, and where it's documented.
Inside an app, the pinned tool's `dotnet levee brief` is the version the app is on.

The brief lists Levee's shapes, not the app's features: build everything the app needs. A feature the index doesn't
name (an email, a text message, a payment) is most often a need it does (a vendor's API over HTTP, work after a
commit); one with no shape is still built, from the shapes there are (an operation, a port and adapter, a job), its
missing shape named as Levee's gap. Never leave a feature out because the brief doesn't name it, nor build a
framework's kind of shape (a pipeline, a ledger, a dispatcher) around it.

Write each need in the shape it names, as Levee's own code does: its types, names, project and wiring, never an
equivalent of your own. The build refuses many wrong shapes, not all: compiling doesn't make it the shape. Every
public type and member, with its signature and summary, is on the API page, [API](api.md). Where a page shows too little,
read the code it's compiled from before inventing:
`docs/Examples` (an app, a project per role; `Wrong/` is what the build refuses), at this version's tag of https://github.com/rkingon/Levee.

## Index

- [A brand's look (colors, fonts, corners), one web or several](#a-brands-look-colors-fonts-corners-one-web-or-several) → a `LeveeTheme`, rendered by `<ThemeVariables>`
- [A browser event a response raises, for an element to hear](#a-browser-event-a-response-raises-for-an-element-to-hear) → `HxEvent<TDetail>` declared once, raised with `Response.Trigger(...)`
- [A button on each row of a live list (archive, mark done)](#a-button-on-each-row-of-a-live-list-archive-mark-done) → `dotnet levee generate action`
- [A caller bound to one tenant by its credentials (an API key, an OAuth client)](#a-caller-bound-to-one-tenant-by-its-credentials-an-api-key-an-oauth-client) → `IApiKeys` in the scope's write; `IRegisteredClients`; an `IScopedPrincipal`, its operations `CallerScoped = true`; `.AddLeveeApiKeys()` on the Host's authentication
- [A capability: anything a caller, an agent or a job does](#a-capability-anything-a-caller-an-agent-or-a-job-does) → an `[Operation(name, access)]` record and handler: `dotnet levee generate operation`
- [A change to an operation clients or queued jobs were built against](#a-change-to-an-operation-clients-or-queued-jobs-were-built-against) → `[Retired("name")]` on the record; `dotnet levee diff`
- [A check that needs the database (a membership row, a lease)](#a-check-that-needs-the-database-a-membership-row-a-lease) → an `IAdmission`, declaring `[Refuses]`: in Application over a port, registered by Composition
- [A costly read asked again (a dashboard, a price list, a report)](#a-costly-read-asked-again-a-dashboard-a-price-list-a-report) → `[Cached(Seconds = n)]` on the read's operation
- [A fact no operation says (a trial converted, a quota crossed)](#a-fact-no-operation-says-a-trial-converted-a-quota-crossed) → a `[ProductEvent]` record, `context.Track(...)`
- [A form whose input may be refused](#a-form-whose-input-may-be-refused) → `<HxForm Post="@SaveNote.For(tenant)">` to a post fragment answering the form again, 422; `dotnet levee generate form`
- [A job a later write makes pointless (a newer request, an undo, a stop)](#a-job-a-later-write-makes-pointless-a-newer-request-an-undo-a-stop) → `IJobs.CancelAsync(jobId, ct)` from the write
- [A job run as its enqueuer is now (today's roles, not at enqueue)](#a-job-run-as-its-enqueuer-is-now-todays-roles-not-at-enqueue) → an `IJobPrincipals` in Composition
- [A job's failure recorded (a message marked failed, a hold released)](#a-jobs-failure-recorded-a-message-marked-failed-a-hold-released) → `IDiscardedAs<TDiscard>` on the job's operation
- [A key, password, token or identifier only the handler reads (a tax id)](#a-key-password-token-or-identifier-only-the-handler-reads-a-tax-id) → `[Secret]` on the property
- [A later query seeing pending writes, or answering what a save writes (a root's new Version)](#a-later-query-seeing-pending-writes-or-answering-what-a-save-writes-a-roots-new-version) → `IFlush.FlushAsync`, never `SaveChanges`
- [A library with tables of its own (OpenIddict, an identity store)](#a-library-with-tables-of-its-own-openiddict-an-identity-store) → `[SeparateContext("Library")]`, registered with `AddLeveeSeparateContext<T>`
- [A live screen](#a-live-screen) → `IChangeSignals.RaiseAsync` in the write, `WatchAsync` in the subscription; an `ISubscription<TItem>` and its `ISubscriptionHandler`; in a web, `LeveeClient.Live(subscription, LiveEvent.Push(...))` and `<HxLive>`
- [A nightly run over thousands of rows, or every row recomputed without flooding the queue](#a-nightly-run-over-thousands-of-rows-or-every-row-recomputed-without-flooding-the-queue) → `context.EachPageAsync(...)` in a process, each page answering an `IPageQueued<TCursor>`; Oxbow's `AddPeriodicJob` starting an `IProcess<TInput>` per tenant
- [A page reached by a link carrying its own token (a share link, an emailed receipt)](#a-page-reached-by-a-link-carrying-its-own-token-a-share-link-an-emailed-receipt) → a Projection route whose delegate makes the token a principal, never a `SystemPrincipal` and the token in the input
- [A parent's caller (an organization's webhook) handing work to one of its partitions](#a-parents-caller-an-organizations-webhook-handing-work-to-one-of-its-partitions) → an `IParentScopedPrincipal`, its routing read `Level = ScopeLevel.Parent`, `IPartitionClaims`
- [A part of a page showing what the platform answers, which htmx fetches, posts to or refreshes](#a-part-of-a-page-showing-what-the-platform-answers-which-htmx-fetches-posts-to-or-refreshes) → `@inherits Fragment<TData>`, `LoadAsync`, the markup reading `Data`; `[Fragment("/{tenant}/notes/list")]` on a component, `<HxRegion Get="@NoteList.For(tenant)">`
- [A public API of the app's own design (routes, versions)](#a-public-api-of-the-apps-own-design-routes-versions) → `MapLeveeApi` in a Projection, each route returning its operation; `AddLeveeOpenApi`
- [A rate limit (lookups per hour, invitations per day)](#a-rate-limit-lookups-per-hour-invitations-per-day) → `[Quota(name, By, Limit, WindowSeconds)]`, `Member = nameof(...)` to count by an input
- [A record of how every operation ended, a refusal included](#a-record-of-how-every-operation-ended-a-refusal-included) → an `IOperationOutcome`, keeping through an operation
- [A record that outlives the operation's rollback (an attempt kept when it fails)](#a-record-that-outlives-the-operations-rollback-an-attempt-kept-when-it-fails) → an internal operation a Composition class sends through the `Dispatcher`, behind an interface the handler takes
- [A rule across rows concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer](#a-rule-across-rows-concurrent-changes-mustnt-break-a-team-keeps-a-lead-or-work-split-across-workers-where-a-row-lock-looks-like-the-answer) → the rule a method of the one `IAggregateRoot` whose child rows those are, whose version every change moves; one job per item through `IJobs.EnqueueAsync(..., new JobOptions(Unique: true))`, its handler checking what's persisted, not a row lock
- [A second drain, or one whose receiver acts on what it's sent (a workflow)](#a-second-drain-or-one-whose-receiver-acts-on-what-its-sent-a-workflow) → `AddLeveeEvents(name, EventsFrom.Now, ...)` with `o.Filter.On<T>()`
- [A tenant's credential handed to what isn't an HTTP send (a CLI's environment, a socket's handshake)](#a-tenants-credential-handed-to-what-isnt-an-http-send-a-clis-environment-a-sockets-handshake) → `ICredentialHandover` in an `[Adapter(TakesCredentials = true)]`
- [A test of the pipeline as production runs it, or of a vendor's webhook](#a-test-of-the-pipeline-as-production-runs-it-or-of-a-vendors-webhook) → `LeveePostgres.StartAsync` (Levee.Testing); `LeveeStandardWebhook.Delivery(path, secret, body, eventId)` with the Host's test client
- [A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format: a serial number, a registration)](#a-value-with-rules-of-its-own-an-email-address-a-postcode-a-typed-id-a-code-or-identifier-with-a-fixed-format-a-serial-number-a-registration) → `[ValueObject(typeof(string), Pattern = ...)]` in Kernel, its converter the check
- [A vendor call that acts once per send the app decides on (a charge each billing period, a message per event)](#a-vendor-call-that-acts-once-per-send-the-app-decides-on-a-charge-each-billing-period-a-message-per-event) → `IExternalEffects`; `[ProviderAction("name", Acts.ByKey)]` keyed `WithIdempotencyKey(sendId)`: each intended send its own stable key in the job's input (the subscription and its billing period, the event's id); the entity's id alone only for an action meant once per entity, ever; `[SendId]` where it's carried
- [A vendor call that's billed per request, and a record of each for its invoice](#a-vendor-call-thats-billed-per-request-and-a-record-of-each-for-its-invoice) → `IBilledSends.ListAsync(from, to, ct)` in a handler: Levee.Http records each billed send itself; `[ProviderAction(..., Billed = true)]`, recorded before it leaves
- [A vendor credential chosen per call (a tenant's key, the platform's), as a bearer token, headers, the query or the path](#a-vendor-credential-chosen-per-call-a-tenants-key-the-platforms-as-a-bearer-token-headers-the-query-or-the-path) → `WithCredential(ProviderCredential.Bearer(connection, token))`, `.Header`, `.Query`, or `.Path`; `.Headers(connection, (name, value), ...)`; a tenant's own: `Sealed<TCredential>` on the app's aggregate
- [A vendor reached only by its SDK (AWS's, one that takes an HttpClient)](#a-vendor-reached-only-by-its-sdk-awss-one-that-takes-an-httpclient) → `ProviderClient<T>.Transport()` handed to the SDK, each SDK call in an action
- [A vendor send worthless after a time (a reminder after the appointment)](#a-vendor-send-worthless-after-a-time-a-reminder-after-the-appointment) → `new JobOptions(...) { Deadline = ... }` on `IJobs.EnqueueAsync`
- [A vendor taking an idempotency key in the query or the body, not a header](#a-vendor-taking-an-idempotency-key-in-the-query-or-the-body-not-a-header) → `[ProviderAction(..., Acts.ByKey, KeyQuery = "...")]` or `KeyMember = "..."`
- [A vendor that acts for each of the app's users by their consent (OAuth 2.0's authorization code, a refresh token kept and refreshed on every node)](#a-vendor-that-acts-for-each-of-the-apps-users-by-their-consent-oauth-20s-authorization-code-a-refresh-token-kept-and-refreshed-on-every-node) → a user's consent: `OAuthGrant` on the connection, `AddLeveeAuthorizationCode`, `ProviderCredential.Granted`
- [A vendor that pushes over a socket held open (Slack's Socket Mode, Discord's gateway)](#a-vendor-that-pushes-over-a-socket-held-open-slacks-socket-mode-discords-gateway) → `IInboundSocket`, held by `o.HeldBy<TPort>(term, queue)`
- [A vendor token the app exchanges itself per connection (not one registration's client credentials), had again when refused](#a-vendor-token-the-app-exchanges-itself-per-connection-not-one-registrations-client-credentials-had-again-when-refused) → `WithCredential(exchange)`, `reply.CredentialRefused()`: Levee refetches and resends once
- [A vendor's API over HTTP](#a-vendors-api-over-http) → a tenant's URL: `TenantEndpoint`, sent through `AddLeveeEndpointProvider`; a `[Provider("name")]` class taking `ProviderClient<itself>`; `dotnet levee generate adapter`
- [A vendor's answer read as it arrives (a model's tokens)](#a-vendors-answer-read-as-it-arrives-a-models-tokens) → `StreamAsync<TEvent>(request, ct)`
- [A vendor's callback answered with an operation's result (a synchronous webhook)](#a-vendors-callback-answered-with-an-operations-result-a-synchronous-webhook) → the caller delegate verifying `Request.LeveeRawBodyAsync(maxBytes, ct)`; `LeveeBody<T>`
- [A vendor's deliveries kept, processed as the connection with each write once, polled, replayed](#a-vendors-deliveries-kept-processed-as-the-connection-with-each-write-once-polled-replayed) → `IInboundDeliveries.ListAsync` and `ReplayAsync` in a handler; `o.PolledBy<TPoll>(every)`; `AddLeveeInbound<TSource, TRecord>(name, o => o.Connect = ...)` where the app composes
- [A vendor's token for the app's client id and secret (OAuth 2.0 client credentials)](#a-vendors-token-for-the-apps-client-id-and-secret-oauth-20-client-credentials) → `AddLeveeClientCredentials<TSettings>(settings => new ClientCredentials(...))` on the provider
- [A vendor's webhook (a signed callback: an inbound text, a payment's event)](#a-vendors-webhook-a-signed-callback-an-inbound-text-a-payments-event) → `o.ConnectFrom<TRoot, TKey>(...)`, its key sealed on the connection; an `IInboundSource<TRecord>`, registered with `AddLeveeInbound`; `MapLeveeWebhook<TSource>("/webhooks/<vendor>/{connection}")` in the Host
- [A webhook written once across an organization's projects, its conversation kept where it began](#a-webhook-written-once-across-an-organizations-projects-its-conversation-kept-where-it-began) → `IPartitionClaims` in the partition's write, `FindAsync` in the parent's read
- [A write a client may send again (a lost answer, a retry)](#a-write-a-client-may-send-again-a-lost-answer-a-retry) → its `Idempotency` on `[Operation]`, an `Idempotency-Key` on the send
- [Agents calling the platform's operations as tools](#agents-calling-the-platforms-operations-as-tools) → `.WithLeveeOperations()` on the app's MCP server builder
- [An adapter's own setup (a typed client, its options, a vendor's SDK)](#an-adapters-own-setup-a-typed-client-its-options-a-vendors-sdk) → an internal static `[AdapterSetup]` method in the Adapter project
- [An agent's tools or a client's operations, listing only what its caller may call](#an-agents-tools-or-a-clients-operations-listing-only-what-its-caller-may-call) → `ListsAsync` on the app's `IAccessPolicy`
- [An edit two people may make at once, or a write derived from a root it only read, which an older one mustn't overwrite](#an-edit-two-people-may-make-at-once-or-a-write-derived-from-a-root-it-only-read-which-an-older-one-mustnt-overwrite) → `IReadVersionedOperation<TId>` (`ReadRootId`, `ReadVersion`, `ReadInputs` with `HasInputs`); `IVersionedOperation<TId>` (`RootId`, `ExpectedVersion`)
- [Another service, a CLI or a web calling the platform](#another-service-a-cli-or-a-web-calling-the-platform) → `AddLeveeClient(...)`, then `LeveeClient.SendAsync(operation)`; `LeveeDeviceSignIn` on a device
- [Data about a person (a name, a phone number, an email)](#data-about-a-person-a-name-a-phone-number-an-email) → `[Personal]` on the property
- [Data that belongs to one tenant (a team, an account)](#data-that-belongs-to-one-tenant-a-team-an-account) → `IScopedOperation.ScopeKey`, each table under `LeveeSchema.Isolation`
- [Everything since a client last asked (a sync, a partner's poll), none missed, even a row committed late](#everything-since-a-client-last-asked-a-sync-a-partners-poll-none-missed-even-a-row-committed-late) → `HasFeed()` on the entity, `query.AfterAsync(cursor, take, ct)`
- [Field descriptions in one vocabulary, not on each member, and a number's unit](#field-descriptions-in-one-vocabulary-not-on-each-member-and-a-numbers-unit) → `[property: Unit("USD")]` on a number or numbers, `[Unit("USD")]` on a numeric value object; `[assembly: Vocabulary(typeof(Terms))]` in Contracts
- [Pages a browser shows (a marketing site, the app, an admin)](#pages-a-browser-shows-a-marketing-site-the-app-an-admin) → a Web project: `AddLeveeWeb()`, `MapLeveeWeb<App>()`, sending through `LeveeClient`
- [Product analytics: what every caller did, without instrumenting each screen](#product-analytics-what-every-caller-did-without-instrumenting-each-screen) → `AddLeveeEvents(name, EventsFrom.Beginning, sp => drain, o => ...)` and an `IEventDrain`
- [Rows belonging above the tenant (an organization's members, read by each of its projects)](#rows-belonging-above-the-tenant-an-organizations-members-read-by-each-of-its-projects) → `EnableScopeParents` and `EnableScopeParentIsolation`, in a migration
- [Script a page runs in the browser (a picker, a relative time, a menu)](#script-a-page-runs-in-the-browser-a-picker-a-relative-time-a-menu) → `ui/src/elements/x-name.ts`: `export default class XName extends LeveeElement`
- [Seeing what the platform serves (every operation, its input, result and errors)](#seeing-what-the-platform-serves-every-operation-its-input-result-and-errors) → `dotnet levee catalog`
- [Settings: a vendor's address and key, a limit, a feature's switch](#settings-a-vendors-address-and-key-a-limit-a-features-switch) → `[Settings("Section")]` on a sealed record, taken by constructor
- [Signing in while developing (a web, curl, an MCP client, a test over HTTP)](#signing-in-while-developing-a-web-curl-an-mcp-client-a-test-over-http) → `AddLeveeDevelopment()` on the Host, `AddLeveeDevelopmentSignIn(fields)` on a web, Development only; `dotnet levee token sub=... tenant=...`, or `LeveeDevelopmentToken.For(...)` in a test
- [Signing people in, in production (a password, a passkey, an external login)](#signing-people-in-in-production-a-password-a-passkey-an-external-login) → a guest: `o.SignIn.Guests(...)`; an external provider: OpenID Connect in a web, `AddJwtBearer` in the Host; `AddLeveeIdentity`, `MapLeveeIdentity` in the Host; `LeveeIdentitySetup` in the Tool; `AddLeveeSignIn`, `MapLeveeSignIn` in a web; `[SignedIn]` principal records
- [Something from outside the application (data, a vendor, a store), or one of several adapters chosen by name](#something-from-outside-the-application-data-a-vendor-a-store-or-one-of-several-adapters-chosen-by-name) → `[Port(Many = true)]`, taken as `IAdapters<TPort>` (a launcher per workbench); `[Port]` on an interface in Application, `[Adapter("name")]` on each implementation
- [State with rules of its own (an order, an account)](#state-with-rules-of-its-own-an-order-an-account) → an `IAggregateRoot` in Domain, saved through an `IRepository<TAggregate>` port
- [The app's database logins (the app, the jobs, a Tool's owner), over verified TLS](#the-apps-database-logins-the-app-the-jobs-a-tools-owner-over-verified-tls) → `LeveeDataSource.Create(configuration, environment, "app")` where the app composes
- [The app's own facts about an operation (which agent may call it, its feature)](#the-apps-own-facts-about-an-operation-which-agent-may-call-it-its-feature) → an app attribute marked `[OperationMetadata]`
- [Third-party apps (an MCP connector) acting for a member, with their consent](#third-party-apps-an-mcp-connector-acting-for-a-member-with-their-consent) → `o.ThirdPartyClients()`, `.LeveeResource(...)`, `IConsents`
- [Who changed a record, and when](#who-changed-a-record-and-when) → `IAggregateHistory.OfAsync(id, ct)` in a handler
- [Who may do what](#who-may-do-what) → the app's one `IAccessPolicy`, in Composition; `IInvitations` in the partition's write, `Joins = Join.Invited` on the invitee's; an `IMemberPrincipal`, its roles in `LeveeOptions.Membership`; `IMemberships` in the partition's write; an `IParentScopedOperation`, `Level = ScopeLevel.Parent`; `[Operation(..., Joins = Join.Found)]` on the founding write
- [Work after a commit (an email, a vendor call, an integration event)](#work-after-a-commit-an-email-a-vendor-call-an-integration-event) → `IJobs.EnqueueAsync(operation, ...)` from the handler; `AddLeveeOxbow(jobs, o => ...).AddLeveeJobs()` where the app composes
- [Work outside the platform that runs for minutes (a CLI, a build, a model's loop)](#work-outside-the-platform-that-runs-for-minutes-a-cli-a-build-a-models-loop) → `[Port(RunsLong = true)]`, called from `context.LongStepAsync`
- [Work that runs for minutes (a report, a search), or resumes where it stopped (an agent's turn, a backfill)](#work-that-runs-for-minutes-a-report-a-search-or-resumes-where-it-stopped-an-agents-turn-a-backfill) → an `IProcess<TInput>`, started with `IJobs.StartAsync`; `new JobOptions(...) { Timeout = ... }`, `ProcessContext.HeartbeatAsync`

## Every need

### A brand's look (colors, fonts, corners), one web or several

- `LeveeTheme`: A LeveeTheme, every role required, rendered by &lt;ThemeVariables Theme="..." /> in the layout's head before &lt;ViteAssets />. Markup names roles (bg-primary, text-muted-foreground, rounded-card), never a palette color or raw value: one stylesheet, a LeveeTheme per brand. An app's own role: in Colors, mapped in main.css. ([Webs: Styles and the theme](../web.md#styles-and-the-theme))

### A browser event a response raises, for an element to hear

- `HxEvent<TDetail>`: In the web or shared Web project, public static readonly HxEvent&lt;NoteSaved> Saved = new("note-saved") (its detail a record of text, numbers, booleans, lists, records), raised with Http.Response.Trigger(NoteEvents.Saved, new NoteSaved(...)); the build writes ui/.levee/events.d.ts, so this.on(document, 'note-saved', e => e.detail.text) type-checks. A toast: Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail("Saved.")). ([Webs: Events a response raises](../web.md#events-a-response-raises))

### A button on each row of a live list (archive, mark done)

- `dotnet levee generate action`: Start from dotnet levee generate action Archive --on Notes --operation ArchiveNote, over a generate live page: a post fragment sending the operation as the page's caller from the route, the row (its id; the Version the reader saw, into the member an IVersionedOperation's ExpectedVersion reads) and --set, answering the list read again; stale or refused, that list, 422, why above it. &lt;HxButton Post="@Archive.For(Tenant, item.Id, item.Version)"> in the row, so each push renders its current version. ([Webs: Actions on a live list's rows](../web.md#actions-on-a-live-lists-rows))

### A caller bound to one tenant by its credentials (an API key, an OAuth client)

- `IApiKeys`: IApiKeys in a scope's write (Effects.Write, Idempotency.Conflicts): IssueAsync(operation.Id, access words, expiresAt) answers the key once, as the contract's result, the key [property: Secret]; RevokeAsync(id) from a scope's write, ListAsync() from its read, never [Cached]. Its caller is a [SignedIn(Caller.Client)] record (string Subject, string ScopeKey, IReadOnlySet&lt;string> Access), an IAccessLimitedPrincipal held to its access words and scope key. ([Sign-in: API keys](../sign-in.md#api-keys))
- `IRegisteredClients`: As IApiKeys, in a scope's write: IssueAsync(operation.Id, access words) answers a client id and its secret once. ([Sign-in: Registered clients](../sign-in.md#registered-clients))
- `IScopedPrincipal`: An IScopedPrincipal, made where the app authenticates, and operations declared CallerScoped = true: they run in its scope, so the input can't name another. ([LEVEE106](../rules.md#levee106-every-operation-declares-its-scope))
- `LeveeApiKeys`: AddLeveeIdentity(...).AddLeveeApiKeys(), or AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys() without Levee.Identity; app.UseAuthentication() before MapLeveeOperations(http => LeveeSignIn.Principal(http.User)). ([Sign-in: API keys](../sign-in.md#api-keys))

### A capability: anything a caller, an agent or a job does

- `[Operation]`: A record in Contracts marked [Operation(name, access)], implementing IOperation&lt;TResult>, handled by one internal IOperationHandler in Application; `dotnet levee generate operation` writes both, with a test. ([Operations & the pipeline: An operation](../operations.md#an-operation))

### A change to an operation clients or queued jobs were built against

- `[Retired]`: A member removed from a contract's record leaves its name retired there, [Retired("score")], so nothing reuses it with another shape; a new shape is a new member, newly named. ([Clients, catalog & MCP: A retired name](../clients.md#a-retired-name))
- `dotnet levee diff`: Keep the old shape beside the new rather than strand them (a member added with a default, a new operation beside the one it replaces). `dotnet levee diff` (and `check`) fails on each change catalog.json doesn't record, naming each client, queued job or kept answer it strands, with its fix; record the change with `dotnet levee catalog --write`, in the same change, where it's reviewed; branches made in parallel merge it by entry with `dotnet levee catalog merge` as git's driver. ([Clients, catalog & MCP: What strands whom](../clients.md#what-strands-whom))

### A check that needs the database (a membership row, a lease)

- `IAdmission`: An IAdmission, run in the operation's transaction before its handler, its refusals declared with [Refuses]: in Application when it reads through a port (internal, registered by Composition, named in Application's InternalsVisibleTo), in Composition when it reads nothing of the app's. It decides; it sends, enqueues or calls nothing. ([LEVEE117](../rules.md#levee117-a-check-decides-it-doesnt-act))

### A costly read asked again (a dashboard, a price list, a report)

- `[Cached]`: [Cached(Seconds = 60)] on the read's [Operation] record: its result kept per caller in the scope's partition until a write there commits or the seconds pass; Shared = true where it doesn't depend on who asks, AcrossScopes = true too on an Unscoped read no tenant owns (a market rate): one result for all, kept its seconds. No cache, key or invalidation in the handler. ([Caching: You write](../caching.md#you-write))

### A fact no operation says (a trial converted, a quota crossed)

- `[ProductEvent]`: A [ProductEvent] record in Contracts, its members in the contract language, tracked from the handler, context.Track(new TrialConverted(...)), committing with a write's audit, nothing sent on rollback. Only what no operation says: never one restating its operation (InvoiceIssued beside invoices.issue), a first (First Invoice Sent: the warehouse reads a subject's earliest event of a kind, no table of milestones), or a name and a bag of properties. ([LEVEE119](../rules.md#levee119-a-product-event-is-declared-never-improvised))

### A form whose input may be refused

- `LeveeResults`: &lt;HxForm Post="@SaveNote.For(Tenant)"> around the fields, posting to a post fragment ([Parameter]s: the route's values, the fields) sending the operation in LoadAsync; refused by the platform (ErrorKind.Validation) or the web (return Refuse("text", "Write something first.")), it renders the form again under @if (Refused is not null), 422, in place, focused, errors beside fields (Refused.For("text"), aria-invalid="true", aria-describedby); other failures fail the render (&lt;levee-failure>). Sending nothing: Http.Refuse("text", "..."); an app's endpoint: LeveeResults.Invalid&lt;TForm>(...). ([Webs: Failures and 422](../web.md#failures-and-422))
- `dotnet levee generate form`: Start from dotnet levee generate form NewNote --operation CreateNote --on Notes: a post fragment, NewNote (Fragment&lt;TResult>), sending the operation as the page's caller from the route, --set and a field per member the reader types (named by the platform's key, refused beside it unparsed); refused, the form again, 422, input kept, errors beside fields, &lt;levee-focus> on the first; done, NewNoteEvents.Sent (an HxEvent&lt;NewNoteSent>), a toast, a fresh form. The page: &lt;NewNoteForm Tenant="@Tenant" />. ([Webs: Failures and 422](../web.md#failures-and-422))

### A job a later write makes pointless (a newer request, an undo, a stop)

- `IJobs`: await jobs.CancelAsync(&lt;yourAggregate>.Job, ct) in that write's handler, the id its enqueue answered kept by the aggregate: committed with it, held to its scope. ([Jobs & processes: A job cancelled by a write](../jobs.md#a-job-cancelled-by-a-write))

### A job run as its enqueuer is now (today's roles, not at enqueue)

- `IJobPrincipals`: An IJobPrincipals in Composition, turning each job's stored JobPrincipal back into the app's principal; one restored as someone else cancels the job. ([Jobs & processes: An operation as a job](../jobs.md#an-operation-as-a-job))

### A job's failure recorded (a message marked failed, a hold released)

- `IDiscardedAs<TDiscard>`: IDiscardedAs&lt;TDiscard> on the job's operation (Effects.Write), Discarded(JobDiscarded discarded) making an internal Effects.Write operation of its scope kind from the input and end codes (discarded.End, discarded.ErrorCode, discarded.MayHaveReached): Levee records the end and sends it once, as the job's caller in its scope. Never a catch in the handler or a sweep over stuck rows. ([Jobs & processes: A job that ends unfinished](../jobs.md#a-job-that-ends-unfinished))

### A key, password, token or identifier only the handler reads (a tax id)

- `[Secret]`: [Secret] on the property ([property: Secret] on a positional record), any type, value objects included: the handler reads it as sent; write-only in every schema, [secret] in the audit, outcomes and events, no unkeyed digest; a job or step carrying one sealed (AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = ...) over a key ring every node shares, UniqueKeySecret 32+ random bytes from a [Secret] setting, or the Host won't start); answered only by the write issuing it. Its value object's converter is unchanged; the mark is the member's. ([Security: Redaction](../security.md#redaction))

### A later query seeing pending writes, or answering what a save writes (a root's new Version)

- `IFlush`: IFlush, taken by the handler or the adapter, sends pending writes in the open transaction the dispatcher still commits. A handler answering what the save writes (a versioned edit's new Version, which the caller's next edit is held to) flushes before reading it, or answers the starting version and the next edit is refused store.stale. Never SaveChanges. ([LEVEE004](../rules.md#levee004-only-the-dispatcher-saves-and-commits))

### A library with tables of its own (OpenIddict, an identity store)

- `[SeparateContext]`: A context marked [SeparateContext("Library")], registered with AddLeveeSeparateContext&lt;T>: outside every operation, mapping one library's entities, so two libraries (OpenIddict's, ASP.NET Core Identity's) are two contexts. The app's code never holds one, reaching the store through a port. ([Postgres & RLS: Outside an operation](../postgres.md#outside-an-operation))

### A live screen

- `IChangeSignals`: The write raises a signal (RaiseAsync), delivered only if it commits; the subscription's handler watches (WatchAsync) and reads again. A signal is a kind and a key, never the data. ([Subscriptions: Following changes](../subscriptions.md#following-changes))
- `ISubscription<TItem>`: An ISubscription&lt;TItem> declared like an operation, its ISubscriptionHandler streaming items as server-sent events as they change; holding no transaction, it reads through operations. ([Subscriptions](../subscriptions.md))
- `LeveeLive`: Start from dotnet levee generate live &lt;Page> --from &lt;Subscription> (a list operation taking its input), which writes it all, with its test. One stream per page: an endpoint answering LeveeClient.Live(subscription, LiveEvent.Push(NoteEvents.Changed, NoteList.For(tenant))) renders the fragment as the page's caller per change and pushes it; the page's &lt;HxLive Stream="..."> wraps &lt;HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed"> around its first paint (&lt;NoteList Tenant="@Tenant" />), one SseEvent (new("notes")) for both. LiveEvent.Changed and Live="@..." where the stream can't render it (it reads the page's query). ([Webs: Live pages](../web.md#live-pages))

### A nightly run over thousands of rows, or every row recomputed without flooding the queue

- `IPageQueued<TCursor>`: A process paging the rows: context.EachPageAsync("&lt;your-walk>", &lt;start>, after => new &lt;YourPage>(after), ct), each page an operation reading roots past the cursor (keyset, its own order), enqueuing a job per root (new JobOptions(Queue: "&lt;your-queue>", Unique: true)) in one transaction, answering an IPageQueued&lt;TCursor> (Queued, Next, Done); the queue's MaxWorkers caps a node, Oxbow's QueueOptions.RateLimit the whole. Never one operation reading every row, or enqueuing in a loop outside a step. ([Jobs & processes: A backfill, a page at a time](../jobs.md#a-backfill-a-page-at-a-time))
- `IProcess<TInput>`: An Oxbow periodic job (AddPeriodicJob, in Composition) whose worker sends an internal platform operation as a SystemPrincipal, starting an IProcess&lt;TInput> per tenant, each retrying and resuming alone. Never a hosted loop, which runs on every node. ([Jobs & processes: Scheduled work](../jobs.md#scheduled-work))

### A page reached by a link carrying its own token (a share link, an emailed receipt)

- `LeveeProblems`: A Projection route whose caller is a delegate the Host or Composition supplies (MapSharedNote(http => ...)), verifying the token, making a principal scoped to what it opens (an IScopedPrincipal naming that record), which the policy grants that one thing. Never an operation sent as a SystemPrincipal or AnonymousPrincipal, the token in its input (LEVEE045 in a Host): only sign-in, [Operation(..., SignsIn = true)], takes a credential. ([LEVEE021](../rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes))

### A parent's caller (an organization's webhook) handing work to one of its partitions

- `IParentScopedPrincipal`: An IParentScopedPrincipal (ParentKey from authentication, never the input), made where the app authenticates: its operations are held to partitions under that parent (else scope.parent), its routing read [Operation(..., Level = ScopeLevel.Parent)], IPartitionClaims deduping and routing across them. ([Security: Work handed from a parent to one of its partitions](../security.md#work-handed-from-a-parent-to-one-of-its-partitions))

### A part of a page showing what the platform answers, which htmx fetches, posts to or refreshes

- `Fragment<TData>`: A Razor component: @inherits Fragment&lt;IReadOnlyList&lt;NoteView>>, protected override Task&lt;Result&lt;IReadOnlyList&lt;NoteView>>> LoadAsync(CancellationToken ct) => Platform.SendAsync(new ListNotes(Tenant), ct); the markup reads Data, loaded before the one render, never null. A failure answers as .OrFail() does; a post fragment's validation failure (or return Refuse("text", "...")) is its form's Refused, 422. Never an awaiting OnInitializedAsync (LEVEE036); OnInitialized if it sends nothing. ([Webs: Fragments](../web.md#fragments))
- `[Fragment]`: A Razor component marked @attribute [Fragment("/{tenant}/notes/list")] (Method = FragmentMethod.Post for a form's or button's), each {name} a [Parameter], loading as Fragment&lt;TData> does through an @inject'ed LeveeClient Platform; MapLeveeWeb maps it. Levee.Web's components wire the build's URL (NoteList.For(tenant)): &lt;HxRegion Get="@NoteList.For(Tenant)" Live="@NoteEvents.Changed"> fetches into itself, &lt;HxForm Post="@SaveNote.For(Tenant)"> posts, answered in place, &lt;HxButton Post="@..."> sends one thing, morphing its region. No hx-get, hx-post, hx-target, hx-trigger or hx-swap by hand. ([Webs: Fragments](../web.md#fragments))

### A public API of the app's own design (routes, versions)

- `LeveeApiEndpointRouteBuilderExtensions`: In a Projection, MapLeveeApi(prefix, caller, document) groups minimal-API routes, each returning the operation it sends from its path, query and LeveeBody&lt;T>, answered by the dispatcher (.Created(...) for a 201, .Translates(...) for a code kept for old clients); the caller a delegate the Host or Composition supplies (MapX(http => ...)); AddLeveeOpenApi(document) documents it. A route sending several operations: by hand through the Dispatcher, failing through LeveeProblems. ([Clients, catalog & MCP: A public API](../clients.md#a-public-api))

### A rate limit (lookups per hour, invitations per day)

- `[Quota]`: [Quota("lookups", By = QuotaBy.Subject, Limit = 100, WindowSeconds = 3600)] on the operation, counted atomically with its write, past the limit quota.exceeded; By = QuotaBy.Member, Member = nameof(Address) counts by an input's value (sign-ups per address), kept as a keyed digest. Never a count then an insert, nor a reservation in an admission. ([Operations & the pipeline: A quota](../operations.md#a-quota))

### A record of how every operation ended, a refusal included

- `IOperationOutcome`: An IOperationOutcome, told after each operation's unit of work commits or rolls back, the input and a success's Result redacted as audited, within LeveeOptions.OutcomeTimeout; it keeps anything through an operation of its own. ([Operations & the pipeline: How an operation ended](../operations.md#how-an-operation-ended))

### A record that outlives the operation's rollback (an attempt kept when it fails)

- `Dispatcher`: An internal operation, sent through the Dispatcher by a Composition class implementing an Application interface the handler takes, as a SystemPrincipal made there, who caused it (context.Principal.Subject) in its input: it commits in its own unit of work, whatever its caller does. A billed send's record is Levee's (Billed = true), never this. ([Operations & the pipeline: A record that outlives its operation's rollback](../operations.md#a-record-that-outlives-its-operations-rollback))

### A rule across rows concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer

- `IAggregateRoot`: The rows are child rows of one aggregate (a team's members, HasMany(t => t.Members) on the team), the rule a method of its root refusing the change (Team.StepDown: Error.Conflict when no other lead is left). Any child's change writes the root's row: of two concurrent changes to two members one is refused as store.stale; retried, the rule refuses it. Not `for update` in an adapter (raw SQL a renamed column breaks at run time); with each row an aggregate of its own, two changes to two rows both commit. ([Aggregates: A rule across rows, without a row lock](../aggregates.md#a-rule-across-rows-without-a-row-lock))
- `IJobs`: One job per item, enqueued by the run's operation, its result checked (var enqueued = await jobs.EnqueueAsync(new IssueBill(tenant, id), new JobOptions(Unique: true), ct); if (!enqueued.IsSuccess) return enqueued.Error;), each a transaction on one aggregate, held to its version, which Oxbow spreads across workers and retries alone. Unique skips only a job equal to one still to run, so the job's handler checks what's persisted (the bill already issued) first. Not a worker claiming a batch with `for update skip locked`. ([Aggregates: A rule across rows, without a row lock](../aggregates.md#a-rule-across-rows-without-a-row-lock))

### A second drain, or one whose receiver acts on what it's sent (a workflow)

- `LeveeEventsOxbowBuilderExtensions`: Another AddLeveeEvents(name, EventsFrom.Now, ...) with its own filter (o.Filter.Committed().On&lt;CreateInvoice>()): each drain its own cursor, buffer and losses, starting where told, taking what its filter selects. ([Product events: Several drains](../events.md#several-drains))

### A tenant's credential handed to what isn't an HTTP send (a CLI's environment, a socket's handshake)

- `ICredentialHandover`: An adapter marked [Adapter(TakesCredentials = true)] taking ICredentialHandover: in a long step, handover.OpenAsync(this, &lt;yourConnectionId>, (&lt;YourRoot> r) => r.&lt;YourColumn>, [c => c.&lt;YourMember>], (credential, ct) => ..., ct), credential.Of(c => c.&lt;YourMember>) used inside; in an External handler, the Sealed&lt;TCredential> it loaded. Never kept, returned or answered. ([A tenant's vendor connection: Handed to what isn't HTTP](../connections.md#handed-to-what-isnt-http))

### A test of the pipeline as production runs it, or of a vendor's webhook

- `LeveePostgres`: The scaffold's PipelineFixture: the Host's composition (WebApplicationFactory&lt;Entry>) on LeveePostgres.StartAsync, migrated as owner, connected as the app's role under row-level security; tests send operations through the Dispatcher as a principal in their own tenant, logs in their output (TestOutputLogs). An adapter's test fakes the vendor's wire; a vendor a job or process calls is faked in the fixture's Host, which works the queue; a process's test interrupts it, asserting it resumed. ([Testing](../testing.md))
- `LeveeStandardWebhook`: LeveeStandardWebhook.Delivery("/webhooks/&lt;vendor>/&lt;connection>", secret, body, eventId) with the Host's test client: through MapLeveeWebhook, verified, kept and processed as in production, the test awaiting what processing committed. A source signed otherwise: posted as its vendor documents, against its published vector. ([A vendor's deliveries: Testing it](../inbound.md#testing-it))

### A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format: a serial number, a registration)

- `[ValueObject]`: A value object in Kernel with its own converter, declared [ValueObject(typeof(string))] so every schema shows its scalar; a fixed format on it, [ValueObject(typeof(string), Pattern = "^[A-Z0-9]{8}$")], its converter refusing a mismatch: no handler checks it. ([Value objects: You write](../value-objects.md#you-write))

### A vendor call that acts once per send the app decides on (a charge each billing period, a message per event)

- `IExternalEffects`: OnceAsync("&lt;effect>", operation.SendId, act, landed, ct) in an External handler, outside Levee.Http. ([Jobs & processes: An effect done once](../jobs.md#an-effect-done-once))
- `[ProviderAction]`: [ProviderAction("name", Acts.ByKey)], keyed by a send id it takes as a [SendId] parameter: WithIdempotencyKey(sendId). The key names each distinct send the app means: give each intended send its own stable key, made of what durably names it (the subscription and its billing period, the id of the event that calls for a message) and copied into the input of the job that sends by the operation that decides to send, so every rerun of one send repeats it (a job's retry, a run after a crash) and the next send gets its own; context.NewId() only in an operation that runs once, held by an idempotency key (its caller's, or the one a process's step sends it under); the entity's id alone only for an action meant once per entity, ever. ([Vendor calls: What a key names](../providers.md#what-a-key-names))
- `[SendId]`: On the send id's parameter of the port, the keyed action and each method between, each passing its own on as handed; a handler passes operation.SendId. ([LEVEE130](../rules.md#levee130-a-send-id-is-made-where-the-send-is-decided))

### A vendor call that's billed per request, and a record of each for its invoice

- `IBilledSends`: IBilledSends.ListAsync(from, to, ct) in a handler reads every billed send and its outcome. No ledger, internal operation or Composition dispatcher of the app's for it. ([Vendor calls: A send the vendor bills for](../providers.md#a-send-the-vendor-bills-for))
- `[ProviderAction]`: [ProviderAction(..., Billed = true)], SendIdHeader = "..." where the vendor takes a request id, sent only from an operation's handler: each send recorded before it leaves (its own transaction, under the operation's scope), its outcome after. Tests: an adapter's registers services.AddLeveeBilledSendRecorder() (Levee.Testing), asserting its Sends; a pipeline test fakes the wire (services.AddLeveeVendorWire("&lt;provider>")), reading LeveePostgres.BilledSendsAsync(tenant), never SQL on Levee's table. Resent only if it never reached the wire; one the vendor may have answered is transient, for the caller to retry; a refused credential's send keeps Failure provider.credential_refused, the next naming it (BilledSend.RetryOf). No record of the app's. ([Vendor calls: A send the vendor bills for](../providers.md#a-send-the-vendor-bills-for))

### A vendor credential chosen per call (a tenant's key, the platform's), as a bearer token, headers, the query or the path

- `ProviderCredential`: The action takes a ProviderCredential the adapter makes of the chosen connection, ProviderCredential.Bearer(&lt;yourConnectionId>, &lt;yourToken>), .Basic(&lt;yourConnectionId>, &lt;yourUsername>, &lt;yourPassword>), .Header(...), .Query(...), or .Path(&lt;yourConnectionId>, &lt;yourKey>) for ProviderCredential.InPath (ProviderRequest.Get($"{ProviderCredential.InPath}/&lt;your-path>")), sent WithCredential(credential): to the wire alone (escaped in a path), never a log, span, exception or VendorSend; a billed record names the connection. Refused: reply.CredentialRefused() in the read. Never a key by hand in the path, WithHeader or WithQuery. ([Vendor calls: Which connection it was made with](../providers.md#which-connection-it-was-made-with))
- `ProviderCredential`: ProviderCredential.Headers(&lt;yourConnectionId>, ("&lt;Your-Account-Header>", &lt;yourAccountId>), ("&lt;Your-Key-Header>", &lt;yourKey>)): one connection, every part sent each attempt, refused and renewed whole (reply.CredentialRefused(), a ProviderCredentialExchange); never a part by WithHeader beside it. ([Vendor calls: A credential in several headers](../providers.md#a-credential-in-several-headers))
- `Sealed<TCredential>`: A tenant's own: a [Credential] sealed partial record of strings (secrets [property: Secret]), Sealed&lt;TCredential> on the app's connection aggregate, set by its methods with Sealed.Of(credential) from an operation taking it [property: Secret]; the port takes the Sealed&lt;TCredential>, the adapter sends ProviderCredential.Bearer(sealed, c => c.&lt;YourKey>) (any shape above, or .ClientCredentials with AddLeveeConnectionClientCredentials). Its first send: a job loading the connection. Each open is told, off the send's path, to an ICredentialOpenings registered in Composition. Never in a plain column or passed as text. ([A tenant's vendor connection](../connections.md))

### A vendor reached only by its SDK (AWS's, one that takes an HttpClient)

- `[Provider]`: Hand the SDK &lt;client>.Transport() (its HttpClient argument, or from its HttpClientFactory), its retries off; each SDK call in an action, &lt;client>.SendAsync&lt;T>(async t => await &lt;sdkCall>(t), ct), keyed SendAsync&lt;T>(async (key, t) => await &lt;sdkCall>(key, t), sendId, ct). ([Vendor calls: A vendor reached by its SDK](../providers.md#a-vendor-reached-by-its-sdk))

### A vendor send worthless after a time (a reminder after the appointment)

- `JobOptions`: new JobOptions(...) { Deadline = &lt;when> } on IJobs.EnqueueAsync: past it the job doesn't run and Levee.Http hands the transport nothing that changes the vendor (job.deadline_passed), checked before the billed record and each attempt. Never the handler's own time check, which a backoff or slow record outlasts. ([Jobs & processes: A job's deadline](../jobs.md#a-jobs-deadline))

### A vendor taking an idempotency key in the query or the body, not a header

- `[ProviderAction]`: [ProviderAction("name", Acts.ByKey, KeyQuery = "&lt;your_key_parameter>")] or KeyMember = "&lt;your_key_member>" (the body's top-level member as the wire names it), WithIdempotencyKey(sendId) putting the key there: KeyHeader, KeyQuery or KeyMember, as the vendor documents the endpoint's key; never the key by WithQuery, in the path, or a body not carrying it. ([Vendor calls: Where the key goes](../providers.md#where-the-key-goes))

### A vendor that acts for each of the app's users by their consent (OAuth 2.0's authorization code, a refresh token kept and refreshed on every node)

- `AuthorizationCode<TClient>`: An OAuthGrant on the connection aggregate (Grant = OAuthGrant.New() as it's made); the provider registered .AddLeveeAuthorizationCode&lt;YourSettings>(s => new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl)); the adapter takes AuthorizationCode&lt;YourApi>: ConsentAsync(connection.Grant, code, ct, verifier) from the callback's External operation, DisconnectAsync(connection.Grant, ct) before the grant's replaced or its row removed; actions send WithCredential(ProviderCredential.Granted(connection.Grant)). Never a refresh token or code exchanged by hand (LEVEE150, LEVEE151). ([A tenant's vendor connection: A user's consent](../connections.md#a-users-consent))

### A vendor that pushes over a socket held open (Slack's Socket Mode, Discord's gateway)

- `IInboundSocket`: [Port(RunsLong = true)] public interface &lt;YourSocket> : IInboundSocket; in Application, its [Adapter(TakesCredentials = true)] opening the credential with handover.OpenAsync(this, socket.Connection, ...) and, in it, connecting, framing each envelope into await socket.AcceptAsync(&lt;eventId>, &lt;body>, &lt;cursor>, t => &lt;YourAck>(t), ct) and reconnecting until ct ends; o.HoldFrom&lt;TRoot>(where) and o.HeldBy&lt;&lt;YourSocket>>(term, "&lt;your-socket-queue>") on AddLeveeInbound. Never a hosted service holding it, or an ack sent before AcceptAsync. ([A vendor's deliveries: A held socket](../inbound.md#a-held-socket))

### A vendor token the app exchanges itself per connection (not one registration's client credentials), had again when refused

- `ProviderCredential`: The action takes a ProviderCredentialExchange, sends WithCredential(exchange), its read answering reply.CredentialRefused() on a 401: Levee gets the credential before the send and again on that refusal (the refused one handed in, never back), resending once, a retry (BilledSend.RetryOf) of the first, whose Failure is provider.credential_refused. The adapter passes (refused, ct) => &lt;yourTokens>.TokenAsync(&lt;yourConnectionId>, refused, ct), answering ProviderCredential.Bearer(&lt;yourConnectionId>, &lt;yourToken>). No 401 loop, resend or retry link of the app's. ([Vendor calls: A token the app exchanges itself](../providers.md#a-token-the-app-exchanges-itself))

### A vendor's API over HTTP

- `TenantEndpoint`: A TenantEndpoint on the connection aggregate, TenantEndpoint.Of(url) taken [property: Secret], its signing secret sealed on the row; the client, registered AddLeveeEndpointProvider&lt;YourClient>(), sends ProviderRequest.Post(endpoint, body).WithCredential(ProviderCredential.Signed([c.SecretA, c.SecretB], s => s.Secret)), a write Acts.ByKey; a test adds AddLeveeEndpointResolver().Resolves(host, address) beside the faked wire. Never a URL string through a port. ([A tenant's vendor connection: A tenant's endpoint](../connections.md#a-tenants-endpoint))
- `[Provider]`: In its adapter, a class marked [Provider("name")] taking ProviderClient&lt;itself>, each action a method marked [ProviderAction] by its effect at the vendor (Acts.Reads, Idempotently, ByKey or Once), its records mapped into the app's types. Never its own HttpClient. ([Vendor calls: The typed client](../providers.md#the-typed-client))
- `dotnet levee generate adapter`: `dotnet levee generate adapter Acme --port IPrices --transport http --acts reads` (or `idempotently`; `bykey` and `once` keyed on the port's `[SendId]`) writes the adapter over a typed provider client, its registration and selection, and a test over a faked wire, red until the answer is mapped; previewed until `--write`, never over an edit. ([Vendor calls: Scaffolding an adapter](../providers.md#scaffolding-an-adapter))

### A vendor's answer read as it arrives (a model's tokens)

- `ProviderStream<TEvent>`: The action sends StreamAsync&lt;TEvent>(request, ct), or reads events by name with reply.Events(e => ...); the port answers Task&lt;Result&lt;IAsyncEnumerable&lt;T>>>. ([Vendor calls: A streamed answer](../providers.md#a-streamed-answer))

### A vendor's callback answered with an operation's result (a synchronous webhook)

- `LeveeHttpRequestExtensions`: A Projection route in MapLeveeApi's group, LeveeBody&lt;T> the vendor's payload; its caller delegate (the Host's or Composition's) reads Request.LeveeRawBodyAsync(maxBytes, ct), finds the connection's secret, verifies the signature over those bytes (CryptographicOperations.FixedTimeEquals for an HMAC), making the connection's principal, or null for 401. LeveeBody&lt;T> binds the same bytes; over the cap, 413. Never a signature checked in the operation, a SystemPrincipal sending what a webhook says, or the stream read twice. ([Clients, catalog & MCP: A webhook](../clients.md#a-webhook))

### A vendor's deliveries kept, processed as the connection with each write once, polled, replayed

- `IInboundDeliveries`: IInboundDeliveries in a handler: ListAsync(source, since, take, ct), what arrived and how each ended (never its payload); ReplayAsync(delivery, ct) in a write reprocesses one failed, refused or rejected, with fresh attempts, its committed writes kept. A tenant's operation reaches its own, a platform operation a parent's. ([A vendor's deliveries: Looked at, and replayed](../inbound.md#looked-at-and-replayed))
- `IInboundPoll<TRecord>`: An IInboundPoll&lt;TRecord> in a Projection, o.PolledBy&lt;TPoll>(every) beside ConnectFrom, or o.PollFrom&lt;TRoot>(where) for a vendor with no webhook (an IInboundHook&lt;TRecord> source): PollAsync reads past poll.Cursor through poll.ReadAsync, answering an InboundPage of InboundPolled(event id, record) and the next cursor. No cursor or poll job of the app's. ([A vendor's deliveries: Polled](../inbound.md#polled))
- `LeveeInboundServiceCollectionExtensions`: AddLeveeInbound&lt;TSource, TRecord>(name, o => o.ConnectFrom&lt;TRoot, TKey>([r => r.&lt;YourKeySlotA>, r => r.&lt;YourKeySlotB>], k => k.&lt;YourSecret>, where: r => r.&lt;YourEnabled>)) in Composition, the key a [Credential] sealed on the connection's root, found by the route's {connection}: each delivery bound where its table's isolation puts it (scope, parent or platform), its caller ConnectionInScope, ConnectionUnderParent or system, keys opened on accepting it. A key in settings: o.Connect = (services, connection, ct) => ..., making an InboundConnection. Never a key opened by hand in Connect (LEVEE126). ([A vendor's deliveries](../inbound.md))

### A vendor's token for the app's client id and secret (OAuth 2.0 client credentials)

- `ClientCredentials`: A settings record of token endpoint, client id and [property: Secret] client secret; AddLeveeClientCredentials&lt;TSettings>(settings => new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret)) on AddLeveeProvider&lt;TClient, TSettings>'s result: Levee exchanges and keeps the token, fetched once for all waiting sends, resending once on a 401, a retry. No token endpoint client, cache or authentication handler of the app's. ([Vendor calls: OAuth 2.0 client credentials](../providers.md#oauth-20-client-credentials))

### A vendor's webhook (a signed callback: an inbound text, a payment's event)

- `ConnectionInScope`: A [Credential] record for the webhook key ([property: Secret] string Secret), sealed on the connection's root in two slots (Sealed&lt;TKey>? WebhookKeyA, WebhookKeyB, and which is newest: a rotation writes the other, an app job clears the older after the vendor's window); o.ConnectFrom&lt;TRoot, TKey>([r => r.WebhookKeyA, r => r.WebhookKeyB], k => k.Secret, InboundKeyText.&lt;YourText>, where: r => r.Enabled) on its AddLeveeInbound, the route's {connection} the root's key; the policy grants ConnectionInScope or ConnectionUnderParent by Source. Never a key looked up in Connect. ([A vendor's deliveries: From a connection](../inbound.md#from-a-connection))
- `IInboundSource<TRecord>`: An IInboundSource&lt;TRecord> in a Projection (EventId from what the signature covers, Verify over the raw envelope with the connection's material, DeliverAsync through its InboundSender: DecideAsync for a deciding read, WriteAsync(step, write) per write), registered with AddLeveeInbound&lt;TSource, TRecord>(name, o => o.Connect = ...): kept before the vendor's 2xx, processed as the connection's principal, bound where accepted. Never a signature checked in the operation, or operations sent from the request. ([A vendor's deliveries](../inbound.md))
- `LeveeWebhookEndpointRouteBuilderExtensions`: app.MapLeveeWebhook&lt;TSource>("/webhooks/&lt;vendor>/{connection}") in the Host: the body read once under its cap, verified with the connection's material, kept with its processing, then 2xx; a duplicate 2xx, an unknown connection or bad signature 401, over the cap 413, the inbox or connection store down 503. Never 4xx for the payload's shape. ([A vendor's deliveries](../inbound.md))

### A webhook written once across an organization's projects, its conversation kept where it began

- `IPartitionClaims`: IPartitionClaims in the partition write an IParentScopedPrincipal sends: ClaimAsync(ClaimKind.Dedup, "event:&lt;connection>:&lt;id>") not Acquired, a duplicate, answered unwritten; ClaimAsync(ClaimKind.Route, "conversation:&lt;line>:&lt;phone>") held by another Partition fails the write naming it, for the route to send it there. FindAsync(key) from the parent-level read. ([Security: Work handed from a parent to one of its partitions](../security.md#work-handed-from-a-parent-to-one-of-its-partitions))

### A write a client may send again (a lost answer, a retry)

- `Idempotency`: Its Idempotency on [Operation] (an edit Idempotent; a create whose caller picks the id, Conflicts), and an idempotency key on the send (the Idempotency-Key header, or Levee.Client's): sent again, it answers the first result, writing once. A result carrying a [Secret] isn't kept, so its repeat answers idempotency.replayed. ([LEVEE105](../rules.md#levee105-operations-with-effects-declare-their-idempotency))

### Agents calling the platform's operations as tools

- `LeveeMcpBuilderExtensions`: WithLeveeOperations on the app's MCP server: a tool per callable operation, through the dispatcher, as the principal it resolves; tools/list shows what IAccessPolicy.ListsAsync and each IAdmission.ListsAsync list the caller; a hidden tool called anyway is judged as before. ([Clients, catalog & MCP: MCP](../clients.md#mcp))

### An adapter's own setup (a typed client, its options, a vendor's SDK)

- `[AdapterSetup]`: An internal static method in the Adapter project marked [AdapterSetup], taking (IServiceCollection services, IConfiguration configuration), which every composition root's AddLeveeOperations calls: nothing registers its needs by hand. ([LEVEE118](../rules.md#levee118-an-adapters-setup-is-its-registrations-to-call))

### An agent's tools or a client's operations, listing only what its caller may call

- `IAccessPolicy`: ListsAsync on the app's IAccessPolicy, beside AuthorizeAsync: true when some scope would grant the principal the operation by the same access words, with no input or scope. MCP's tools/list and GET /ops leave out what it doesn't list, and what an IAdmission's ListsAsync refuses the caller whatever the input; it never grants: each call is still judged as before. ([Security: What a caller is shown](../security.md#what-a-caller-is-shown))

### An edit two people may make at once, or a write derived from a root it only read, which an older one mustn't overwrite

- `IReadVersionedOperation<TId>`: An IReadVersionedOperation&lt;TId> naming the root it read (ReadRootId) and its version (ReadVersion, the root's Version): moved since, refused store.stale as the root loads or commits, nothing written. Derived from some members: e.HasInputs("&lt;name>", r => new { r.A }) in the model, the read's adapter answering await db.InputsOfAsync(root, "&lt;name>", ct), carried as ReadInputs, so a change it didn't read (a rename) doesn't refuse it. Never a counter of the app's. ([Aggregates: A write held to a root it only read](../aggregates.md#a-write-held-to-a-root-it-only-read))
- `IVersionedOperation<TId>`: An IVersionedOperation&lt;TId> naming the root it edits (RootId) and the version its caller saw (ExpectedVersion, a view's Version): a stale edit is refused store.stale before the handler acts. ([LEVEE114](../rules.md#levee114-a-versioned-operation-writes))

### Another service, a CLI or a web calling the platform

- `LeveeClient`: Levee.Client in a Client project: AddLeveeClient with a Contracts project's LeveeCatalog, then SendAsync(operation) for a typed Result, a write retried under one key; a caller resending a lost write passes its key, SendAsync(operation, key, ct); a web's form sends its own. Never its own HttpClient aimed at /ops. ([Clients, catalog & MCP: You write](../clients.md#you-write))
- `LeveeDeviceSignIn`: new LeveeDeviceSignIn(http, "&lt;your-device-client>") (http.BaseAddress the Host): StartAsync, show UserCode and VerificationUri, WaitAsync for the person's tokens, RefreshAsync before they expire. ([Sign-in: A device](../sign-in.md#a-device))

### Data about a person (a name, a phone number, an email)

- `[Personal]`: [Personal] on the property ([property: Personal] on a positional record): answered, but kept out of the audit, outcomes and events. A keyed write's answer outlives its key (24 hours) until swept, by Levee's jobs or, where no process works a queue, the owner's SweepExpiredKeys; a write needn't answer a personal value, only its id. ([LEVEE116](../rules.md#levee116-a-read-answers-no-secret))

### Data that belongs to one tenant (a team, an account)

- `IScopedOperation`: An operation whose input names its scope (IScopedOperation.ScopeKey), each table it reads held to it by row-level security (LeveeSchema.Isolation). Over every tenant: Platform = true; over none, Unscoped = true. ([LEVEE106](../rules.md#levee106-every-operation-declares-its-scope))

### Everything since a client last asked (a sync, a partner's poll), none missed, even a row committed late

- `FeedCursor`: The entity HasFeed() in the model, EnableFeed(table, key) in its migration; the read, the entity's set, filtered, AfterAsync(cursor, take, ct), answering a FeedPage&lt;T> whose Next the contract carries back as a FeedCursor. Never "where id > last" or "where created_at > last", which skip for good a row committed late with a lower id or earlier time. ([Postgres & RLS: A feed](../postgres.md#a-feed))

### Field descriptions in one vocabulary, not on each member, and a number's unit

- `[Unit]`: [property: Unit("USD")] on a contract record's numeric member or list of numbers, or [Unit("USD")] on a numeric value object's type: its unit in catalog.json, held by levee diff as its type is; the vocabulary is the app's (LEVEE104). ([Product events: In the catalog](../events.md#in-the-catalog))
- `[Vocabulary]`: [assembly: Vocabulary(typeof(Terms))] in Contracts, over a static class of const strings named as the members they describe (public const string LastName = "Surname as on record."): it describes every member written lastName in catalog.json and every schema, no [Description]. Required = true refuses a member with no term. ([Clients, catalog & MCP: Field descriptions](../clients.md#field-descriptions))

### Pages a browser shows (a marketing site, the app, an admin)

- `LeveeWebServiceCollectionExtensions`: A Web project (&lt;LeveeRole>Web&lt;/LeveeRole>) on Levee.Web: AddLeveeWeb(), AddLeveeClient(LeveeCatalog.Catalog, ...) forwarding the browser's credentials by a DelegatingHandler, MapLeveeWeb&lt;App>(). Server-rendered Razor components; what changes after first paint, a fragment wired by &lt;HxRegion>, &lt;HxForm>, &lt;HxButton>. An image beside a component's .razor: &lt;Picture Image="@TicketCard.Images.EmptyState" Alt="..." /> (sharp in ui/package.json), never &lt;img src> (LEVEE042). No handler, DbContext, HttpClient or vendor of its own. ([Webs: You write](../web.md#you-write))

### Product analytics: what every caller did, without instrumenting each screen

- `IEventDrain`: AddLeveeOxbow(jobs, ...).AddLeveeJobs().AddLeveeEvents("warehouse", EventsFrom.Beginning, sp => new MyDrain(...), o => { o.DataSource = _ => LeveeDataSource.Create(configuration, environment, "drain"); o.Filter.WithoutSubjects(SubjectKind.Operator); }) and an IEventDrain: every operation an event, committed writes from the audit (complete, replayable), the rest in-process (best effort), redacted. Staff out by that filter, never an app flag, nor a warehouse drain of declared events alone. [ProductEvent] on an operation renames or omits it; an internal read is none unless marked. ([Product events](../events.md))

### Rows belonging above the tenant (an organization's members, read by each of its projects)

- `LeveeMigrationBuilderExtensions`: The scope stays the partition's (project:mode). One table names each partition's parent, EnableScopeParents("projects", "Id", "OrganizationId"), after its own EnableScopeParentIsolation; each parent's table is EnableScopeParentIsolation(table, "OrganizationId", "uuid"): only its partitions read its rows, only platform operations write them, no query filters. Never ShareAcrossScopes for one organization's rows, nor a handler filtering by its id. ([Postgres & RLS: Setup, as the owner](../postgres.md#setup-as-the-owner))

### Script a page runs in the browser (a picker, a relative time, a menu)

- `ViteAssets`: A light-DOM element around server-rendered markup: ui/src/elements/x-name.ts default-exporting class XName extends LeveeElement, working in connected(signal) through this.on, this.every and this.later, which end with the connection; the loader defines it when a page first shows &lt;x-name>. It renders no HTML, fetches nothing (htmx does); what it or a hosted library builds that a morph must keep, its class declares: static override readonly owns = 'children' (or the attributes it sets). ([Webs: Scripts as elements](../web.md#scripts-as-elements))

### Seeing what the platform serves (every operation, its input, result and errors)

- `dotnet levee catalog`: Builds the Host and lists every operation it serves; `--json` prints it as it's published. ([Clients, catalog & MCP: What's in it](../clients.md#whats-in-it))

### Settings: a vendor's address and key, a limit, a feature's switch

- `[Settings]`: A record marked [Settings("Section")] where it's taken, by constructor: never IConfiguration or IOptions. ([The shape of an app: Settings](../shape.md#settings))

### Signing in while developing (a web, curl, an MCP client, a test over HTTP)

- `LeveeDevelopmentAuthentication`: Each web's AddAuthentication().AddLeveeDevelopmentSignIn(new("sub", "Subject"), new("tenant", "Tenant")) and app.MapLeveeDevelopmentSignIn(), the fields the identity provider's token claims: /_levee/sign-in asks for them (no password), the cookie keeps the token, ForwardCredentials sends it as a bearer. The Host's AddAuthentication().AddLeveeDevelopment() makes each a claim, so one MapLeveeOperations delegate serves Development and production. Both refuse to start outside Development. ([Webs: Signing in](../web.md#signing-in))
- `LeveeDevelopmentToken`: A Development token as the bearer: dotnet levee token sub=ada tenant=acme prints one, a test makes one with LeveeDevelopmentToken.For(("sub", "ada"), ("tenant", "acme")), each a claim the Host's AddLeveeDevelopment() reads, so production's delegate makes its principal. Development only; no token format of the app's. ([Webs: Signing in](../web.md#signing-in))

### Signing people in, in production (a password, a passkey, an external login)

- `IGuestPrincipal`: A [SignedIn(Caller.Guest)] record; o.SignIn.Guests(p => new &lt;YourKeepGuestWork>(p.Partition, p.Member)) in AddLeveeIdentity, an internal, idempotent write in the guest's partition granting the member (IMemberships.GrantAsync); a web links /_levee/guest?returnUrl=. ([Sign-in: Guests](../sign-in.md#guests))
- `LeveeEndpointRouteBuilderExtensions`: No Levee.Identity: each web signs in with AddCookie and AddOpenIdConnect (SaveTokens = true, MapInboundClaims = false), forwarding the access token as a bearer, which the Host validates with AddJwtBearer (MapInboundClaims = false), MapLeveeOperations' delegate making the app's Principal of its claims (a person: an IMemberPrincipal from sub). Never an app credential table, hand-hashed token, credential-checking operation, or cookie a web writes. ([Sign-in: An external provider](../sign-in.md#an-external-provider))
- `LeveeIdentityServiceCollectionExtensions`: builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment) and app.MapLeveeIdentity() after app.UseAuthentication() and app.UseAuthorization(); the Tool runs LeveeIdentitySetup. ([Sign-in](../sign-in.md))
- `LeveeIdentitySetup`: In the Tool, as the owner, every deploy: LeveeIdentitySetup.MigrateAsync(owner, ct); Grants("identity") after LeveeSchema.Roles(app, jobs, "identity"); WebClientAsync(owner, id, secret, redirect, signedOut, ct) per web, ScopedClientAsync(owner, id, secret, scopeKey, ct) per tenant's server, PlatformClientAsync the platform's, NativeClientAsync(owner, id, displayName, redirect, guests, ct) per native app (guests attested by the Host's IGuestAttestation, if any). ([Sign-in: You write](../sign-in.md#you-write))
- `LeveeSignIn`: builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration) (Identity:Authority, ClientId, ClientSecret), app.MapLeveeSignIn() (POST /_levee/sign-out; GET /_levee/guest?returnUrl= starts a guest); User.LeveeCaller(): Guest, Person or Staff; a test signs in with LeveeWebSession.CookieAsync. ([Webs: Signing in](../web.md#signing-in))
- `[SignedIn]`: The app's principal records, internal in Composition (public in the Host if none): [SignedIn(Caller.Person)] (IMemberPrincipal, (string Subject)), [SignedIn(Caller.Staff)] ((string Subject), Kind => SubjectKind.Operator, no membership: the policy grants it), [SignedIn(Caller.Client)] (IScopedPrincipal, (string Subject, string ScopeKey)), [SignedIn(Caller.Platform)] ((string Subject)), [SignedIn(Caller.Guest)] (IGuestPrincipal, (string Subject, string ScopeKey)), a person, staff or guest adding string SessionId (the token's sid) if it needs it; mapped by app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)). ([LEVEE044](../rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes))

### Something from outside the application (data, a vendor, a store), or one of several adapters chosen by name

- `IAdapters<TPort>`: [Port(Many = true)] with each adapter named ([Adapter("ecs")]), taken as IAdapters&lt;TPort>, asked for one by name, never a service locator. A deployment offering only some lists them, [Port(Many = true, OfferedBy = "&lt;Your:Setting>")]; never a dummy key or nullable setting. ([The shape of an app: Ports and adapters](../shape.md#ports-and-adapters))
- `[Port]`: A port: an interface in Application marked [Port], named for the need, implemented in an Adapter project. Several, chosen by a setting: [Port(SelectedBy = "Providers:Name")], [Adapter("name")] on each. ([The shape of an app: Ports and adapters](../shape.md#ports-and-adapters))

### State with rules of its own (an order, an account)

- `IAggregateRoot`: An aggregate: its root an IAggregateRoot in Domain, changed only by its methods, loaded whole, saved through an IRepository&lt;TAggregate> port its adapter implements; a part needing a table (a unique index, its own key), a child row in one collection of the root (HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired()), in the root's scope; an unconstrained value, a complex type on the root's row. ([Aggregates: You write](../aggregates.md#you-write))

### The app's database logins (the app, the jobs, a Tool's owner), over verified TLS

- `LeveeDataSource`: LeveeDataSource.Create(configuration, environment, "app") where the app composes, one per login ("jobs" for AddLeveeOxbow, "owner" in a Tool), from Postgres:Host, Postgres:Database, Postgres:RootCertificate and Postgres:Logins:&lt;login>:Username/Password, SSL Mode=VerifyFull outside Development. Never NpgsqlDataSource.Create from a connection string. ([Postgres & RLS: TLS to Postgres](../postgres.md#tls-to-postgres))

### The app's own facts about an operation (which agent may call it, its feature)

- `[OperationMetadata]`: An app attribute marked [OperationMetadata], on the operation: captured into the catalog (descriptor.Get&lt;T>()), where the access policy and every projection read it. ([Operations & the pipeline: An operation](../operations.md#an-operation))

### Third-party apps (an MCP connector) acting for a member, with their consent

- `IConsents`: AddLeveeIdentity(..., o => o.ThirdPartyClients()) with LeveeIdentityOptions.Issuer set; app.MapMcp("/mcp").LeveeResource("&lt;YourName>", "&lt;your.access>"); a [SignedIn(Caller.Delegate)] record (string Subject, string ScopeKey, string Client, IReadOnlySet&lt;string> Access) : Principal(Subject), IDelegatePrincipal. A person's unscoped read lists IConsents.MineAsync(); their write, RevokeAsync(id). ([Sign-in: Third-party clients](../sign-in.md#third-party-clients))

### Who changed a record, and when

- `IAggregateHistory`: OfAsync(the root's id) in a handler, read from the audit every write records, held to the operation's scope. No history table of the app's. ([Postgres & RLS: Per operation](../postgres.md#per-operation))

### Who may do what

- `IAccessPolicy`: The app's one IAccessPolicy, in Composition (or the Host), asked once per operation before its unit of work opens, deciding by its access and scope (request.Scope.Key), its refusals declared with [Refuses]. Handlers never authorize. ([LEVEE113](../rules.md#levee113-an-access-policy-decides-by-scope))
- `IInvitations`: IInvitations in the partition's write: InviteAsync(address, role, expiresAt) (address [property: Personal]; a role beyond the inviter's: access.beyond_issuer), RevokeAsync(id), ListAsync(); the invitee's unscoped MineAsync() and DeclineAsync(id); accepting, their write in the partition, [Operation(..., Effects = Effects.Write, Joins = Join.Invited)], matched to IVerifiedAddresses (else scope.uninvited). Its email: o.Membership(m => m....Invitations(invite => new &lt;YourSendInvitation>(invite.Address, invite.Partition, invite.Role, invite.Expires, invite.InvitedBy))), an internal operation enqueued as the platform (InvitationSender.Subject), granted by the policy. At an organization (Level = ScopeLevel.Parent, IParentScopedOperation) the same, accepted by the invitee's write there with Joins = Join.Invited, sent by o.Membership(m => m.ParentInvitations(...)). ([Security: An invitation by address](../security.md#an-invitation-by-address))
- `IMemberPrincipal`: An IMemberPrincipal (the token's sub alone), roles declared once, LeveeOptions.Membership(m => m.Role("owner", "owner", "member").Role("member", "member")): the database admits to a partition's operations only members whose role grants the access; no IAdmission of the app's. ([Security: A subject in many scopes](../security.md#a-subject-in-many-scopes))
- `IMemberships`: IMemberships in the partition's write: GrantAsync(subject, role) adds or changes a member, RevokeAsync(subject) removes one (none left in the top role: scope.last_owner); at an organization (Level = ScopeLevel.Parent, IParentScopedOperation), its members, who reach every project under it. MineAsync() in an unscoped read: the caller's partitions and organizations (Membership.Level). FoundParentAsync(parent, subject): an organization's first owner, in the platform's write creating it. ([Security: A subject in many scopes](../security.md#a-subject-in-many-scopes))
- `IParentScopedOperation`: An organization's own operation, [Operation(..., Level = ScopeLevel.Parent)] on an IParentScopedOperation input (ParentKey): its members read its rows and members, and in a write grant, revoke and invite there (IMemberships, IInvitations), reaching every project under it. ([Security: Membership at a parent's level](../security.md#membership-at-a-parents-level))
- `Join`: The founding write, an IScopedOperation keyed by the app (a fresh id or slug), [Operation(..., Effects = Effects.Write, Joins = Join.Found)]: its caller (an IMemberPrincipal) takes the partition's top role as the unit of work opens, in the handler's transaction; a partition with a member or an audited write: scope.taken. ([Security: A tenant founded by a person](../security.md#a-tenant-founded-by-a-person))

### Work after a commit (an email, a vendor call, an integration event)

- `IJobs`: A job: IJobs.EnqueueAsync an operation from the handler, in its transaction, so it's queued only if the operation commits, run at least once. Never a table or loop of the app's. ([Jobs & processes: Committed together](../jobs.md#committed-together))
- `LeveeOxbowServiceCollectionExtensions`: AddLeveeOxbow(jobs, o => o.Queues["default"] = ...).AddLeveeJobs() where the app composes, jobs the jobs role's data source (LeveeDataSource.Create(configuration, environment, "jobs")), not the app's; a process runs only the queues it works (none: it only enqueues), so some process works every queue the jobs name. ([Jobs & processes: Which process works which queue](../jobs.md#which-process-works-which-queue))

### Work outside the platform that runs for minutes (a CLI, a build, a model's loop)

- `ProcessContext`: A port marked [Port(RunsLong = true)], each method taking a CancellationToken, its adapter scoped; called only from a process: await context.LongStepAsync&lt;&lt;YourPort>, &lt;YourResult>>("&lt;your-step>", (port, ct) => port.&lt;YourCall>(&lt;YourArguments>, ct), ct). Never from a handler. ([Jobs & processes: A step that runs for minutes](../jobs.md#a-step-that-runs-for-minutes))

### Work that runs for minutes (a report, a search), or resumes where it stopped (an agent's turn, a backfill)

- `IProcess<TInput>`: An IProcess&lt;TInput> in Application, started by IJobs.StartAsync, each step a ProcessContext.StepAsync recorded on success, so a rerun resumes; a step's write commits alone under a key of the process, step and write, a rerun getting back what it committed (the same write twice in one run is refused). A vendor's send: an Effects.External operation the step sends, keyed from the process's input. ([Jobs & processes: Long-running work](../jobs.md#long-running-work))
- `JobOptions`: new JobOptions(...) { Timeout = TimeSpan.FromMinutes(&lt;n>) } on IJobs.StartAsync or IJobs.EnqueueAsync, and context.HeartbeatAsync(ct) in a step computing for minutes without sending. Never Oxbow's JobTimeout raised for every job. ([Jobs & processes: A job's timeout](../jobs.md#a-jobs-timeout))
