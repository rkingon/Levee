# Needs

<!-- generated from each [Brief] in Levee's packages and the tool by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

Levee's needs as `dotnet levee brief` indexes them, and each entry as `dotnet levee brief --need <name>` prints it, the
name being its heading's anchor here: each need an app meets, what to write for it, and where it's documented. Inside
an app, the pinned tool's `dotnet levee brief` is the version the app is on, and lists the app's own shapes beside
these.

The brief lists Levee's shapes, not the app's features: build everything the app needs. A feature the index doesn't
name (an email, a text message, a payment) is most often a need it does (a vendor's API over HTTP, work after a
commit); one with no shape is still built, from the shapes there are (an operation, a port and adapter, a job), its
missing shape named as Levee's gap. Never leave a feature out because the brief doesn't name it, nor build a
framework's kind of shape (a pipeline, a ledger, a dispatcher) around it.

Write each need in the shape it names, as Levee's own code does: its types, names, project and wiring, never an
equivalent of your own. The build refuses many wrong shapes, not all: compiling doesn't make it the shape. Every
public type and member, with its signature and summary, is on the API page, [API](api.md). A page's C# is compiled as it's
shown; where a page shows too little, read its section whole and the sections it links before inventing, and name
what's still missing as Levee's gap.

## Index

- [A Host set up wrong refusing to start, with the fix (a module composed without what it needs)](#a-host-set-up-wrong-refusing-to-start-with-the-fix-a-module-composed-without-what-it-needs) → an `IStartCheck` answering `StartProblem`s
- [A brand's look (colors, fonts, corners), one web or several](#a-brands-look-colors-fonts-corners-one-web-or-several) → a `LeveeTheme`, rendered by `<ThemeVariables>`
- [A browser event a response raises, for an element to hear](#a-browser-event-a-response-raises-for-an-element-to-hear) → `HxEvent<TDetail>` declared once, raised with `Response.Trigger(...)`
- [A button on each row of a live list (archive, mark done)](#a-button-on-each-row-of-a-live-list-archive-mark-done) → `dotnet levee generate action`
- [A caller bound to one tenant by its credentials (an API key, an OAuth client)](#a-caller-bound-to-one-tenant-by-its-credentials-an-api-key-an-oauth-client) → `IApiKeys` in the scope's write; `IRegisteredClients`; an `IScopedPrincipal`, its operations `CallerScoped = true`; `o.ApiKeys()` in the Host's `AddLeveeHost`
- [A capability: anything a caller, an agent or a job does](#a-capability-anything-a-caller-an-agent-or-a-job-does) → an `[Operation(name, access)]` record and handler: `dotnet levee generate operation`
- [A change to an operation clients or queued jobs were built against](#a-change-to-an-operation-clients-or-queued-jobs-were-built-against) → `[Retired("name")]` on the record; `dotnet levee diff`
- [A chat assistant that does what the signed-in person may do](#a-chat-assistant-that-does-what-the-signed-in-person-may-do) → `AddLeveeAssistant()`, then `LeveeAssistant.ToolsAsync(place, ct)`
- [A check that needs the database (a membership row, a lease)](#a-check-that-needs-the-database-a-membership-row-a-lease) → an `IAdmission`, declaring `[Refuses]`: in Application over a port, registered by Composition
- [A client's access words changed, its secret kept (no revoke and reissue)](#a-clients-access-words-changed-its-secret-kept-no-revoke-and-reissue) → `IRegisteredClients.ChangeAccessAsync`
- [A client's token narrowed to some of its access words (a read-only token)](#a-clients-token-narrowed-to-some-of-its-access-words-a-read-only-token) → `scope=` at `connect/token`
- [A costly read asked again (a dashboard, a price list, a report)](#a-costly-read-asked-again-a-dashboard-a-price-list-a-report) → `[Cached(Seconds = n)]` on the read's operation
- [A credential the app hands out (an API key, a client's id and secret), written with the app's own prefix](#a-credential-the-app-hands-out-an-api-key-a-clients-id-and-secret-written-with-the-apps-own-prefix) → `<YourApp>Credentials.Leads`, declared once: `o.CredentialLeads(...)`, and the Tool's `LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads)`
- [A document sent to a vendor (an upload as its bytes, a file's metadata and bytes as multipart/related, a form's upload)](#a-document-sent-to-a-vendor-an-upload-as-its-bytes-a-files-metadata-and-bytes-as-multipartrelated-a-forms-upload) → `ProviderContent.Bytes(...)`, `ProviderContent.Related(ProviderPart.Json(...), ProviderPart.Bytes(...))`
- [A fact no operation says (a trial converted, a quota crossed)](#a-fact-no-operation-says-a-trial-converted-a-quota-crossed) → a `[ProductEvent]` record, `context.Track(...)`
- [A feature flag decided by the app's own flag service (FeatureManagement, OpenFeature)](#a-feature-flag-decided-by-the-apps-own-flag-service-featuremanagement-openfeature) → the app's `IFlagSource`, registered in Composition
- [A feature on for some tenants (a plan's feature, a beta)](#a-feature-on-for-some-tenants-a-plans-feature-a-beta) → a `[Flag(name)]` record, `[Gated(typeof(...))]` on an operation
- [A form whose input may be refused](#a-form-whose-input-may-be-refused) → `<HxForm Post="@SaveNote.For(tenant)">` to a post fragment answering the form again, 422; `dotnet levee generate form`
- [A job a later write makes pointless (a newer request, an undo, a stop)](#a-job-a-later-write-makes-pointless-a-newer-request-an-undo-a-stop) → `IJobs.CancelAsync(jobId, ct)` from the write
- [A job run as its enqueuer is now (today's roles, not at enqueue)](#a-job-run-as-its-enqueuer-is-now-todays-roles-not-at-enqueue) → an `IJobPrincipals` in Composition
- [A job's failure recorded (a message marked failed, a hold released)](#a-jobs-failure-recorded-a-message-marked-failed-a-hold-released) → `IDiscardedAs<TDiscard>` on the job's operation
- [A key, password, token or identifier only the handler reads (a tax id)](#a-key-password-token-or-identifier-only-the-handler-reads-a-tax-id) → `[Secret]` on the property
- [A later query seeing pending writes, or answering what a save writes (a root's new Version)](#a-later-query-seeing-pending-writes-or-answering-what-a-save-writes-a-roots-new-version) → `IFlush.FlushAsync`, never `SaveChanges`
- [A library with tables of its own (OpenIddict, an identity store)](#a-library-with-tables-of-its-own-openiddict-an-identity-store) → `[SeparateContext("Library")]`, registered with `AddLeveeSeparateContext<T>`
- [A live screen](#a-live-screen) → `IChangeSignals.RaiseAsync` in the write, `WatchAsync` in the subscription; an `ISubscription<TItem>` and its `ISubscriptionHandler`; in a web, `LeveeClient.Live(subscription, LiveEvent.Push(...))` and `<HxLive>`
- [A live screen a reader resumes where it was](#a-live-screen-a-reader-resumes-where-it-was) → an `IResumableSubscriptionHandler` yielding `Resumable.At(position)` after what it read
- [A module of the app's own whose records are tables in the app's database](#a-module-of-the-apps-own-whose-records-are-tables-in-the-apps-database) → `[ModuleModel]`, applied by `modelBuilder.MapModules()`
- [A nightly run over thousands of rows, or every row recomputed without flooding the queue](#a-nightly-run-over-thousands-of-rows-or-every-row-recomputed-without-flooding-the-queue) → `context.EachPageAsync(...)` in a process, each page answering an `IPageQueued<TCursor>`; Oxbow's `AddPeriodicJob` starting an `IProcess<TInput>` per tenant
- [A page hiding the buttons its person can't use here](#a-page-hiding-the-buttons-its-person-cant-use-here) → `context.Access` in a read of the app's at the place; `GET /ops?scope=`
- [A page reached by a link carrying its own token (a share link, an emailed receipt)](#a-page-reached-by-a-link-carrying-its-own-token-a-share-link-an-emailed-receipt) → a Projection route whose delegate makes the token a principal, never a `SystemPrincipal` and the token in the input
- [A paid or slow vendor lookup kept for as long as its answer stays true (a valuation, a registry entry)](#a-paid-or-slow-vendor-lookup-kept-for-as-long-as-its-answer-stays-true-a-valuation-a-registry-entry) → `[ProviderAction(..., Acts.Reads, Keeps = true)]`, each answer `KeepFor(time)`
- [A parent's caller (an organization's webhook) handing work to one of its partitions](#a-parents-caller-an-organizations-webhook-handing-work-to-one-of-its-partitions) → an `IParentScopedPrincipal`, its routing read `Level = ScopeLevel.Parent`, `IPartitionClaims`
- [A part of a page showing what the platform answers, which htmx fetches, posts to or refreshes](#a-part-of-a-page-showing-what-the-platform-answers-which-htmx-fetches-posts-to-or-refreshes) → `@inherits Fragment<TData>`, `LoadAsync`, the markup reading `Data`; `[Fragment("/{tenant}/notes/list")]` on a component, `<HxRegion Get="@NoteList.For(tenant)">`
- [A part of the app built apart (a module), or one other code uses one way](#a-part-of-the-app-built-apart-a-module-or-one-other-code-uses-one-way) → a module's projects by one reference, its `HostPart` mapped; `[Brief(...)]` on its types
- [A person deleting their own account, and the tenant of one with it](#a-person-deleting-their-own-account-and-the-tenant-of-one-with-it) → `ICallerAccount.JudgeAsync`, then `EndAsync`, in the person's own write
- [A person's own verified email or phone (a profile's row, a vendor's check of a number they proved)](#a-persons-own-verified-email-or-phone-a-profiles-row-a-vendors-check-of-a-number-they-proved) → `ICallerAddresses.MineAsync` in the handler
- [A public API of the app's own design (routes, versions)](#a-public-api-of-the-apps-own-design-routes-versions) → `MapLeveeApi` in a Projection, each route returning its operation; `AddLeveeOpenApi`
- [A quota's limit per plan (100 lookups an hour on free, 10,000 on pro)](#a-quotas-limit-per-plan-100-lookups-an-hour-on-free-10000-on-pro) → `[PlanLimit(quota, limit)]` on a plan
- [A rate limit (lookups per hour, invitations per day)](#a-rate-limit-lookups-per-hour-invitations-per-day) → `[Quota(name, By, Limit, WindowSeconds)]`, `Member = nameof(...)` to count by an input, `QuotaBy.Parent` across an organization
- [A record of how every operation ended, a refusal included](#a-record-of-how-every-operation-ended-a-refusal-included) → an `IOperationOutcome`, keeping through an operation
- [A record that outlives the operation's rollback (an attempt kept when it fails)](#a-record-that-outlives-the-operations-rollback-an-attempt-kept-when-it-fails) → an internal operation a Composition class sends through the `Dispatcher`, behind an interface the handler takes
- [A rule across rows concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer](#a-rule-across-rows-concurrent-changes-mustnt-break-a-team-keeps-a-lead-or-work-split-across-workers-where-a-row-lock-looks-like-the-answer) → the rule a method of the one `IAggregateRoot` whose child rows those are, whose version every change moves; one job per item through `IJobs.EnqueueAsync(..., new JobOptions(Unique: true))`, its handler checking what's persisted, not a row lock
- [A search box that finds a record from what someone half remembers (a name with a typo, the start of a word, an email or phone)](#a-search-box-that-finds-a-record-from-what-someone-half-remembers-a-name-with-a-typo-the-start-of-a-word-an-email-or-phone) → `HasSearch(...)` on the entity, `EnableDeclaredSearch(TargetModel)`, `query.SearchAsync(text, take, ct)`, or `SearchTypos.None` first
- [A second drain, or one whose receiver acts on what it's sent (a workflow)](#a-second-drain-or-one-whose-receiver-acts-on-what-its-sent-a-workflow) → `e.Drain(name, EventsFrom.Now, ...)` with `d.Filter.On<T>()`
- [A sent item's status polled by its age until it settles (a text's delivery, a payment's)](#a-sent-items-status-polled-by-its-age-until-it-settles-a-texts-delivery-a-payments) → `InboundCadence.ByAge(...)` with `PolledPer(..., age:)`
- [A sign-in ended for every client it reached (a person signing out)](#a-sign-in-ended-for-every-client-it-reached-a-person-signing-out) → Levee's, at `connect/revoke` and `connect/endsession`; what the app keeps per sign-in: `o.SignIn.SignsOut(...)`
- [A tenant the platform seeds, and its first member](#a-tenant-the-platform-seeds-and-its-first-member) → `LeveeOwner.GrantMembershipAsync` in a verb of the Tool's
- [A tenant's credential handed to what isn't an HTTP send (a CLI's environment, a socket's handshake)](#a-tenants-credential-handed-to-what-isnt-an-http-send-a-clis-environment-a-sockets-handshake) → `ICredentialHandover` in an `[Adapter(TakesCredentials = true)]`
- [A test of the pipeline as production runs it, or of a vendor's webhook](#a-test-of-the-pipeline-as-production-runs-it-or-of-a-vendors-webhook) → `LeveePostgres.StartAsync` (Levee.Testing); `LeveeStandardWebhook.Delivery(path, secret, body, eventId)` with the Host's test client
- [A test, in the project for what it needs](#a-test-in-the-project-for-what-it-needs) → `<App>.UnitTests` (`UnitTest`), `<App>.PipelineTests` (`PipelineTest`), `<App>.BrowserTests` (`BrowserTest`)
- [A third-party MCP client a member connects once to a whole organization](#a-third-party-mcp-client-a-member-connects-once-to-a-whole-organization) → `t.ParentConnections()`, a `[SignedIn(Caller.ParentDelegate)]` record
- [A third-party MCP client the platform's staff connect, for staff-only work](#a-third-party-mcp-client-the-platforms-staff-connect-for-staff-only-work) → `t.Staff()`, `.LeveeStaffAccess(...)`, a `[SignedIn(Caller.StaffDelegate)]` record
- [A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format: a serial number, a registration)](#a-value-with-rules-of-its-own-an-email-address-a-postcode-a-typed-id-a-code-or-identifier-with-a-fixed-format-a-serial-number-a-registration) → `[ValueObject(typeof(string), Pattern = ...)]` in Kernel, its converter the check
- [A vendor account's children each polled from a cursor of its own (its numbers, its mailboxes)](#a-vendor-accounts-children-each-polled-from-a-cursor-of-its-own-its-numbers-its-mailboxes) → `o.PolledPer<TRoot, TChild>(...)`
- [A vendor call that acts once per send the app decides on (a charge each billing period, a message per event)](#a-vendor-call-that-acts-once-per-send-the-app-decides-on-a-charge-each-billing-period-a-message-per-event) → `IExternalEffects`; `[ProviderAction("name", Acts.ByKey)]` keyed `WithIdempotencyKey(sendId)`: each intended send its own stable key in the job's input (the subscription and its billing period, the event's id); the entity's id alone only for an action meant once per entity, ever; `[SendId]` where it's carried
- [A vendor call that's billed per request, and a record of each for its invoice](#a-vendor-call-thats-billed-per-request-and-a-record-of-each-for-its-invoice) → `IBilledSends.ListAsync(from, to, ct)` in a handler: Levee.Http records each billed send itself; `[ProviderAction(..., Billed = true)]`, recorded before it leaves
- [A vendor credential chosen per call (a tenant's key, the platform's), as a bearer token, headers, the query or the path](#a-vendor-credential-chosen-per-call-a-tenants-key-the-platforms-as-a-bearer-token-headers-the-query-or-the-path) → `WithCredential(ProviderCredential.Bearer(connection, token))`, `.Header`, `.Query`, or `.Path`; `.Headers(connection, (name, value), ...)`; a tenant's own: `Sealed<TCredential>` on the app's aggregate
- [A vendor reached only by its SDK (AWS's, one that takes an HttpClient)](#a-vendor-reached-only-by-its-sdk-awss-one-that-takes-an-httpclient) → `ProviderClient<T>.Transport()` handed to the SDK, each SDK call in an action
- [A vendor send worthless after a time (a reminder after the appointment)](#a-vendor-send-worthless-after-a-time-a-reminder-after-the-appointment) → `new JobOptions(...) { Deadline = ... }` on `IJobs.EnqueueAsync`
- [A vendor taking an idempotency key in the query or the body, not a header](#a-vendor-taking-an-idempotency-key-in-the-query-or-the-body-not-a-header) → `[ProviderAction(..., Acts.ByKey, KeyQuery = "...")]` or `KeyMember = "..."`
- [A vendor that acts for each of the app's users by their consent (OAuth 2.0's authorization code, a refresh token kept and refreshed on every node)](#a-vendor-that-acts-for-each-of-the-apps-users-by-their-consent-oauth-20s-authorization-code-a-refresh-token-kept-and-refreshed-on-every-node) → a user's consent: `OAuthGrant` on the connection, `AddLeveeAuthorizationCode`, `BeginAsync`/`MapLeveeConsent`/`FinishAsync`, `ProviderCredential.Granted`; the app's check first, `FinishPendingAsync`/`ConfirmAsync`, `ProviderCredential.Pending`; the same account again, `ConfirmContinuingAsync`; an agent's, `Holders.Consent`
- [A vendor that pushes over a socket held open (Slack's Socket Mode, Discord's gateway)](#a-vendor-that-pushes-over-a-socket-held-open-slacks-socket-mode-discords-gateway) → `IInboundSocket`, held by `o.HeldBy<TPort>(term, queue)`
- [A vendor token the app exchanges itself per connection (not one registration's client credentials), had again when refused](#a-vendor-token-the-app-exchanges-itself-per-connection-not-one-registrations-client-credentials-had-again-when-refused) → `WithCredential(exchange)`, `reply.CredentialRefused()`: Levee refetches and resends once
- [A vendor's API over HTTP](#a-vendors-api-over-http) → a tenant's URL: `TenantEndpoint`, sent through `AddLeveeEndpointProvider`; a `[Provider("name")]` class taking `ProviderClient<itself>`; `dotnet levee generate adapter`
- [A vendor's answer read as it arrives (a model's tokens)](#a-vendors-answer-read-as-it-arrives-a-models-tokens) → `StreamAsync<TEvent>(request, ct)`
- [A vendor's callback answered with an operation's result (a synchronous webhook)](#a-vendors-callback-answered-with-an-operations-result-a-synchronous-webhook) → the caller delegate verifying `Request.LeveeRawBodyAsync(maxBytes, ct)`; `LeveeBody<T>`
- [A vendor's deliveries kept, processed as the connection with each write once, polled, replayed](#a-vendors-deliveries-kept-processed-as-the-connection-with-each-write-once-polled-replayed) → `IInboundDeliveries.ListAsync` and `ReplayAsync` in a handler; `o.PolledBy<TPoll>(every)`; `AddLeveeInbound<TSource, TRecord>(name, o => o.ConnectFrom<TRoot, TKey>(...))` where the app composes
- [A vendor's delivery (a mail, a text, a push, a webhook) captured in development, not sent](#a-vendors-delivery-a-mail-a-text-a-push-a-webhook-captured-in-development-not-sent) → `[Delivers(DeliveryChannel.Email)]` on the action, `AddLeveeDelivery<TClient, TBody>(nameof(...), ...)` where it's registered (`<TClient, TBody, TAnswer>` for one that reads an answer)
- [A vendor's emulator or local server on a developer's machine (Dev = DevUses.Local)](#a-vendors-emulator-or-local-server-on-a-developers-machine-dev--devuseslocal) → a provider's local server (`DevUses.Local`): https under a development CA its handler trusts
- [A vendor's token for the app's client id and secret (OAuth 2.0 client credentials)](#a-vendors-token-for-the-apps-client-id-and-secret-oauth-20-client-credentials) → `AddLeveeClientCredentials<TSettings>(settings => new ClientCredentials(...))` on the provider
- [A vendor's webhook (a signed callback: an inbound text, a payment's event)](#a-vendors-webhook-a-signed-callback-an-inbound-text-a-payments-event) → `o.ConnectFrom<TRoot, TKey>(...)`, its key sealed on the connection; an `IInboundSource<TRecord>`, registered with `AddLeveeInbound`; `o.Webhook<YourSource>("/webhooks/<vendor>/{connection}")` in the Host's `AddLeveeHost`
- [A vendor's webhook whose deliveries aren't all the app's (an account-wide webhook), declined before they're kept](#a-vendors-webhook-whose-deliveries-arent-all-the-apps-an-account-wide-webhook-declined-before-theyre-kept) → `IInboundFilter<TRecord>` on the source, `arrival.ReadAsync` its one lookup
- [A webhook written once across an organization's projects, its conversation kept where it began](#a-webhook-written-once-across-an-organizations-projects-its-conversation-kept-where-it-began) → `IPartitionClaims` in the partition's write, `FindAsync` in the parent's read
- [A write a client may send again (a lost answer, a retry)](#a-write-a-client-may-send-again-a-lost-answer-a-retry) → its `Idempotency` on `[Operation]`, an `Idempotency-Key` on the send
- [Agents calling the platform's operations as tools](#agents-calling-the-platforms-operations-as-tools) → `.WithLeveeOperations()` on the app's MCP server builder
- [An adapter's own setup (a typed client, its options, a vendor's SDK)](#an-adapters-own-setup-a-typed-client-its-options-a-vendors-sdk) → an internal static `[AdapterSetup]` method in the Adapter project
- [An agent's tools or a client's operations, listing only what its caller may call](#an-agents-tools-or-a-clients-operations-listing-only-what-its-caller-may-call) → `ListsAsync` on the app's `IAccessPolicy`
- [An app people sign in to with no organizations (an account each)](#an-app-people-sign-in-to-with-no-organizations-an-account-each) → a tenant of one per person, keyed by their subject: `Joins = Join.Found`, the policy comparing `request.Scope.Key` with it
- [An edit two people may make at once, or a write derived from a root it only read, which an older one mustn't overwrite](#an-edit-two-people-may-make-at-once-or-a-write-derived-from-a-root-it-only-read-which-an-older-one-mustnt-overwrite) → `IReadVersionedOperation<TId>` (`ReadRootId`, `ReadVersion`, `ReadInputs` with `HasInputs`); `IVersionedOperation<TId>` (`RootId`, `ExpectedVersion`)
- [An email people read (an invitation, a receipt, a sign-in code)](#an-email-people-read-an-invitation-a-receipt-a-sign-in-code) → `dotnet levee generate emails`
- [An operation that hands out access words (issues a key, a client or an invitation holding them), called by an AI's client](#an-operation-that-hands-out-access-words-issues-a-key-a-client-or-an-invitation-holding-them-called-by-an-ais-client) → `[property: HandsOutAccess]` on the input carrying the words
- [An organization founded by the platform's staff, its row the app's](#an-organization-founded-by-the-platforms-staff-its-row-the-apps) → `IParentFounding`
- [An organization's own rows its members change](#an-organizations-own-rows-its-members-change) → `EnableScopeParentWrites`, a write at `Level = ScopeLevel.Parent`
- [An organization's own server calling any of its projects (a client registered at its level)](#an-organizations-own-server-calling-any-of-its-projects-a-client-registered-at-its-level) → `IRegisteredClients` in a `Level = ScopeLevel.Parent` write, `[SignedIn(Caller.ParentClient)]`, `AdmitsParentClients`
- [Another service, a CLI or a web calling the platform](#another-service-a-cli-or-a-web-calling-the-platform) → `AddLeveeClient(...)`, then `LeveeClient.SendAsync(operation)`; `LeveeDeviceSignIn` on a device
- [Calling another Levee platform from this one (its operations, typed)](#calling-another-levee-platform-from-this-one-its-operations-typed) → `dotnet levee connect`
- [Data about a person (a name, a phone number, an email)](#data-about-a-person-a-name-a-phone-number-an-email) → `[Personal]` on the property
- [Data that belongs to one tenant (a team, an account)](#data-that-belongs-to-one-tenant-a-team-an-account) → `IScopedOperation.ScopeKey`, each table under `EnableScopeIsolation`
- [Everything since a client last asked (a sync, a partner's poll), none missed, even a row committed late](#everything-since-a-client-last-asked-a-sync-a-partners-poll-none-missed-even-a-row-committed-late) → `HasFeed()` on the entity, `query.AfterAsync(cursor, take, ct)`, `db.Notes.NowAsync(ct)`
- [Field descriptions in one vocabulary, not on each member, and a number's unit](#field-descriptions-in-one-vocabulary-not-on-each-member-and-a-numbers-unit) → `[property: Unit("USD")]` on a number or numbers, `[Unit("USD")]` on a numeric value object; `[assembly: Vocabulary(typeof(Terms))]` in Contracts
- [One consent of a user's sent to a vendor's several hosts (Google's mail, contacts and documents, each its own API host)](#one-consent-of-a-users-sent-to-a-vendors-several-hosts-googles-mail-contacts-and-documents-each-its-own-api-host) → `.AddLeveeGrantOf<TOwner>()` on each other host's provider, sending `ProviderCredential.Granted`
- [One record that several modules' contracts carry (an address)](#one-record-that-several-modules-contracts-carry-an-address) → `[SharedRecord]` on the record
- [One vendor source over connections kept in several tables (an organization's lines, a tenant's accounts)](#one-vendor-source-over-connections-kept-in-several-tables-an-organizations-lines-a-tenants-accounts) → `o.ConnectFrom<TRoot, TKey>("<root>", ...)` per root, `o.Webhook<TSource>(pattern, "<root>")`
- [Pages a browser shows (a marketing site, the app, an admin)](#pages-a-browser-shows-a-marketing-site-the-app-an-admin) → a Web project: `AddLeveeWeb()`, `MapLeveeWeb<App>()`, sending through `LeveeClient`
- [Plans a tenant is on (free, pro) and what each allows](#plans-a-tenant-is-on-free-pro-and-what-each-allows) → a `[Plan(name)]` record, set by `IPlans.SetPlanAsync`
- [Product analytics: what every caller did, without instrumenting each screen](#product-analytics-what-every-caller-did-without-instrumenting-each-screen) → `o.Events(e => e.Drain(name, EventsFrom.Beginning, sp => drain, d => ...))` and an `IEventDrain`
- [Roles a tenant defines](#roles-a-tenant-defines) → `ITenantRoles` in the owning level's write
- [Rows a closed tenant leaves (kept for the law or a dispute, or removed with it)](#rows-a-closed-tenant-leaves-kept-for-the-law-or-a-dispute-or-removed-with-it) → `KeepAfterEnding` / `RemoveAtEnding`, in a migration
- [Rows and credentials of one agent (a source, a connection) inside a project, kept from its siblings](#rows-and-credentials-of-one-agent-a-source-a-connection-inside-a-project-kept-from-its-siblings) → an `IHeldPrincipal`, each held table under `EnableScopeHolderIsolation`
- [Rows belonging above the tenant (an organization's members, read by each of its projects)](#rows-belonging-above-the-tenant-an-organizations-members-read-by-each-of-its-projects) → `EnableScopeParents` and `EnableScopeParentIsolation`, in a migration
- [Rows the platform decides for a partition (its plan, its limits), which the partition only reads](#rows-the-platform-decides-for-a-partition-its-plan-its-limits-which-the-partition-only-reads) → `EnableScopePartitionReadOnly`, in a migration
- [Script a page runs in the browser (a picker, a relative time, a menu)](#script-a-page-runs-in-the-browser-a-picker-a-relative-time-a-menu) → `ui/src/elements/x-name.ts`: `export default class XName extends LeveeElement`
- [Seeing what the platform serves (every operation, its input, result and errors)](#seeing-what-the-platform-serves-every-operation-its-input-result-and-errors) → `dotnet levee catalog`
- [Sending a tenant's endpoints the platform's events (outbound webhooks)](#sending-a-tenants-endpoints-the-platforms-events-outbound-webhooks) → `IWebhooks` in the scope's operations, `o.Webhooks(w => w.Deliver(...))`
- [Settings: a vendor's address and key, a limit, a feature's switch](#settings-a-vendors-address-and-key-a-limit-a-features-switch) → `[Settings("Section")]` on a sealed record, taken by constructor
- [Sign-in codes a vendor makes and checks (Twilio Verify, an OTP service)](#sign-in-codes-a-vendor-makes-and-checks-twilio-verify-an-otp-service) → `o.SignIn.SmsCodes(ask => ..., tried => ...)`, `EmailCodes` the same: the send answers the vendor's reference, the check a `SignInCodeVerdict`
- [Signing in while developing (a web, curl, an MCP client, a test over HTTP)](#signing-in-while-developing-a-web-curl-an-mcp-client-a-test-over-http) → `AddLeveeDevelopment()` on the Host, `AddLeveeDevelopmentSignIn(fields)` on a web, Development only; `dotnet levee token sub=... tenant=...`, or `LeveeDevelopmentToken.For(...)` in a test
- [Signing people in, in production (a password, a passkey, an external login)](#signing-people-in-in-production-a-password-a-passkey-an-external-login) → a tenant's provider's secret: `AddLeveeSchemeSecrets<TRoot, TCredential>`; a guest: `o.SignIn.Guests(...)`; `IStaff` in a platform write; `IWebSessionStore` for a web over another provider; an external provider: `AddLeveeSignIn` in a web, `AddJwtBearer` in the Host; `AddLeveeHost(host => host.Identity(...))`, `MapLeveeHost` in the Host; a tenant's provider's first sign-in: `o.SignIn.Provisions(...)`; `LeveeIdentitySetup` in the Tool; `AddLeveeSignIn`, `MapLeveeSignIn` in a web; `[SignedIn]` principal records
- [Something from outside the application (data, a vendor, a store), or one of several adapters chosen by name](#something-from-outside-the-application-data-a-vendor-a-store-or-one-of-several-adapters-chosen-by-name) → `[Port(Many = true)]`, taken as `IAdapters<TPort>` (a launcher per workbench); `[Port]` on an interface in Application, `[Adapter("name")]` on each implementation
- [State with rules of its own (an order, an account)](#state-with-rules-of-its-own-an-order-an-account) → an `IAggregateRoot` in Domain, saved through an `IRepository<TAggregate>` port
- [The app's database logins (the app, the jobs, a Tool's owner), over verified TLS](#the-apps-database-logins-the-app-the-jobs-a-tools-owner-over-verified-tls) → `LeveeDataSource.Create(configuration, environment, "app")` where the app composes
- [The app's own facts about an operation (which agent may call it, its feature)](#the-apps-own-facts-about-an-operation-which-agent-may-call-it-its-feature) → an app attribute marked `[OperationMetadata]`
- [The platform administering an organization's people, its first owner included](#the-platform-administering-an-organizations-people-its-first-owner-included) → `IInvitations.InviteAsync(organization, ...)`, `IMemberships.GrantAsync(organization, ...)` in a platform write; `DeliverToParents`; a back office registered for the top role's words
- [Third-party apps (an MCP connector) acting for a member, with their consent](#third-party-apps-an-mcp-connector-acting-for-a-member-with-their-consent) → `o.ThirdPartyClients()`, `.LeveeResource(...)`, `IConsents`
- [Usage a vendor counts outside Levee.Http (a CLI's tokens, a socket's seconds of audio, a computed cost), per tenant](#usage-a-vendor-counts-outside-leveehttp-a-clis-tokens-a-sockets-seconds-of-audio-a-computed-cost-per-tenant) → `[Meter]` on the adapter, `IUsage.RecordAsync` in it, `IUsageRecords` in a handler; `IUsageRecords.TotalsAsync(from, to, ct)` in a handler; `[Meter(name, unit)]` on the adapter
- [Values the platform sets per tenant (its seats, how long it keeps history)](#values-the-platform-sets-per-tenant-its-seats-how-long-it-keeps-history) → a `[TenantSettings(name)]` record, read with `IPlans.SettingsAsync`
- [What a provider uses in development (no if (IsDevelopment()) in a handler)](#what-a-provider-uses-in-development-no-if-isdevelopment-in-a-handler) → `[StandIn(typeof(YourApi))]` implementing the generated `IYourApiStandIn`, or `[Provider(..., Dev = DevUses.X)]`
- [What an access word lets an app do, said to the person consenting](#what-an-access-word-lets-an-app-do-said-to-the-person-consenting) → `[assembly: AccessWord(word, description)]` in Contracts
- [Whether a Host is up and ready for traffic (an orchestrator's probes, a load balancer's health check)](#whether-a-host-is-up-and-ready-for-traffic-an-orchestrators-probes-a-load-balancers-health-check) → `app.MapLeveeHealth().AllowAnonymous()` in the Host
- [Who changed a record, and when](#who-changed-a-record-and-when) → `IAggregateHistory.OfAsync(id, ct)` in a handler
- [Who holds an email or phone number, for the platform's own work (suppression by address, a support lookup)](#who-holds-an-email-or-phone-number-for-the-platforms-own-work-suppression-by-address-a-support-lookup) → `IAddressHolders.HolderAsync` in a platform operation
- [Who may do what](#who-may-do-what) → `IAcceptsInvitation` on an invitation's accept, which tells the wrong account so; a module's `IAccessGrants`, accepted by `request.ModuleGranted`; the app's one `IAccessPolicy`, in Composition; `IInvitations` in the partition's write, `Joins = Join.Invited` on the invitee's; an `IMemberPrincipal`, its roles in `LeveeOptions.Membership`; `IMemberships` in the partition's write; an `IParentScopedOperation`, `Level = ScopeLevel.Parent`; `[Operation(..., Joins = Join.Found)]` on the founding write; `AddLeveeVerifiedAddresses` in the Host, off Levee.Identity
- [Work after a commit (an email, a vendor call, an integration event)](#work-after-a-commit-an-email-a-vendor-call-an-integration-event) → `IJobs.EnqueueAsync(operation, ...)` from the write's handler; `AddLeveeOxbow(jobs, o => ...).AddLeveeJobs()` where the app composes
- [Work outside the platform that runs for minutes (a CLI, a build, a model's loop)](#work-outside-the-platform-that-runs-for-minutes-a-cli-a-build-a-models-loop) → `[Port(RunsLong = true)]`, called from `context.LongStepAsync`
- [Work that runs for minutes (a report, a search), or resumes where it stopped (an agent's turn, a backfill)](#work-that-runs-for-minutes-a-report-a-search-or-resumes-where-it-stopped-an-agents-turn-a-backfill) → an `IProcess<TInput>`, started with `IJobs.StartAsync`; `new JobOptions(...) { Timeout = ... }`, `ProcessContext.HeartbeatAsync`

## Every need

### A Host set up wrong refusing to start, with the fix (a module composed without what it needs)

- `IStartCheck`: An IStartCheck, composed with its Application or Adapters project (elsewhere, services.AddScoped&lt;IStartCheck, &lt;YourCheck>>()), answering a new StartProblem("&lt;YourProblem>", "&lt;YourFix>") per problem, none when the Host holds; run as the Host starts. ([Deploying: A start check of the app's own](../deploying.md#a-start-check-of-the-apps-own))

### A brand's look (colors, fonts, corners), one web or several

- `LeveeTheme`: A LeveeTheme, every role required, rendered by &lt;ThemeVariables Theme="..." /> in the layout's head before &lt;ViteAssets />. Markup names roles (bg-primary, text-muted-foreground, rounded-card), never a palette color or raw value. ([Webs: Styles and the theme](../web.md#styles-and-the-theme))

### A browser event a response raises, for an element to hear

- `HxEvent<TDetail>`: In the web or shared Web project, public static readonly HxEvent&lt;NoteSaved> Saved = new("note-saved"), its detail a record, raised with Http.Response.Trigger(NoteEvents.Saved, new NoteSaved(...)). A toast: Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail("Saved.")). ([Webs: Events a response raises](../web.md#events-a-response-raises))

### A button on each row of a live list (archive, mark done)

- `dotnet levee generate action`: Start from dotnet levee generate action Archive --on Notes --operation ArchiveNote over a generate live page: a post fragment sending the operation with the row's id and Version (ExpectedVersion) and --set. In the row: &lt;HxButton Post="@Archive.For(Tenant, item.Id, item.Version)">. ([Webs: Actions on a live list's rows](../web.md#actions-on-a-live-lists-rows))

### A caller bound to one tenant by its credentials (an API key, an OAuth client)

- `IApiKeys`: IApiKeys in a scope's write (Effects.Write, Idempotency.Conflicts): IssueAsync(operation.Id, access words, expiresAt) answers the key once, [property: Secret]; RevokeAsync(id), ListAsync(), never [Cached]. Its caller: a [SignedIn(Caller.Client)] record, an IAccessLimitedPrincipal. A source's or an agent's own key: IssueForAsync(operation.Id, "&lt;your-holder>:&lt;id>", access words, expiresAt) in a Holders = Holders.Any write, its caller the record taking string Holder, an IHeldPrincipal, its operations taking it from context.Scope.Holder. The platform names the target from its own write: IssueAsync(CredentialTarget.Scope("&lt;scopeKey>") or CredentialTarget.HolderIn("&lt;scopeKey>", "&lt;your-holder>:&lt;id>"), operation.Id, access words, expiresAt). ([Sign-in: API keys](../sign-in.md#api-keys))
- `IRegisteredClients`: As IApiKeys, in a scope's write: IssueAsync(operation.Id, access words) answers a client id and its secret once. ([Sign-in: Registered clients](../sign-in.md#registered-clients))
- `IScopedPrincipal`: An IScopedPrincipal, made where the app authenticates, and operations declared CallerScoped = true: they run in its scope, so the input can't name another. ([LEVEE106](../rules.md#levee106-every-operation-declares-its-scope))
- `LeveeApiKeys`: builder.AddLeveeHost(host => host.ApiKeys()) in the Host, beside host.Identity(o => &lt;YourOptions>) or, without Levee.Identity, host.ApiKeys(asDefault: true); app.UseAuthentication() before MapLeveeOperations(http => LeveeSignIn.Principal(http.User)). ([Sign-in: API keys](../sign-in.md#api-keys))

### A capability: anything a caller, an agent or a job does

- `[Operation]`: A record in Contracts marked [Operation(name, access)], implementing IOperation&lt;TResult>, handled by one internal IOperationHandler in Application; `dotnet levee generate operation` writes both, with a test. ([Operations & the pipeline: You write](../operations.md#you-write))

### A change to an operation clients or queued jobs were built against

- `[Retired]`: A member removed from a contract's record leaves its name retired there, [Retired("score")], so nothing reuses it with another shape; a new shape is a new member, newly named. ([Clients, catalog & MCP: A retired name](../clients.md#a-retired-name))
- `dotnet levee diff`: Keep the old shape beside the new (a member with a default, a new operation beside the old). `dotnet levee diff` fails on each change catalog.json doesn't record; record the change with `dotnet levee catalog --write`, in the same change; `dotnet levee catalog merge` as git's merge driver. ([Clients, catalog & MCP: What strands whom](../clients.md#what-strands-whom))

### A chat assistant that does what the signed-in person may do

- `LeveeAssistantServiceCollectionExtensions`: AddLeveeAssistant() once, then per request await assistant.ToolsAsync(AssistantPlace.Project(&lt;yourScopeKey>), ct) in a web (its LeveeClient's session), or ToolsAsync(&lt;yourPrincipal>, place, ct) in a Host, handed to the app's IChatClient as ChatOptions.Tools; approval is o.RequiresApproval, the model, prompt, page and conversations the app's. ([A chat assistant: You write](../assistant.md#you-write))

### A check that needs the database (a membership row, a lease)

- `IAdmission`: An IAdmission, run in the operation's transaction before its handler, its refusals declared with [Refuses]: in Application when it reads through a port (internal, registered by Composition), else in Composition. It decides; it sends, enqueues or calls nothing. ([Security: Through the app's admissions](../security.md#through-the-apps-admissions))

### A client's access words changed, its secret kept (no revoke and reissue)

- `IRegisteredClients`: In the write that may revoke it: IRegisteredClients.ChangeAccessAsync(id, add, remove), words to add and to remove; a removal stops its tokens at once. ([Sign-in: A client's access changed](../sign-in.md#a-clients-access-changed))

### A client's token narrowed to some of its access words (a read-only token)

- `IRegisteredClients`: The client asks connect/token for scope=&lt;word> &lt;word>, of the words IRegisteredClients.IssueAsync gave it: the token carries those alone, and a word it wasn't issued is refused. No second client per word. ([Sign-in: A token narrowed to some of its words](../sign-in.md#a-token-narrowed-to-some-of-its-words))

### A costly read asked again (a dashboard, a price list, a report)

- `[Cached]`: [Cached(Seconds = 60)] on the read's [Operation] record; Shared = true where it doesn't depend on who asks, AcrossScopes = true too on an Unscoped read no tenant owns (a market rate). No cache, key or invalidation in the handler. ([Caching: You write](../caching.md#you-write))

### A credential the app hands out (an API key, a client's id and secret), written with the app's own prefix

- `CredentialLeads`: Declared once, in Contracts as levee new writes it: public static class &lt;YourApp>Credentials { public static CredentialLeads Leads { get; } = new CredentialLeads { RegisteredClients = new("&lt;yourapp>_"), ThirdPartyClients = new("&lt;yourapp>c_"), ApiKeys = new("&lt;yourapp>k_") }; }. The app composes with it, o.CredentialLeads(&lt;YourApp>Credentials.Leads); the Tool writes it after migrating, every run, LeveeSchema.CredentialLeads(&lt;YourApp>Credentials.Leads), and the pipeline fixture the same (an app whose migrations write the leads instead writes them as literals in a migration per change). Moving off a lead is an edit there: new("&lt;new>_", "&lt;old>_"), the old one retired. ([Sign-in: Your credentials' prefix](../sign-in.md#your-credentials-prefix))

### A document sent to a vendor (an upload as its bytes, a file's metadata and bytes as multipart/related, a form's upload)

- `ProviderContent`: ProviderRequest.Post("&lt;your-path>", ProviderContent.Bytes("&lt;media/type>", &lt;yourBytes>)), or ProviderContent.Related(ProviderPart.Json(new &lt;YourVendorMetadata>(...)), ProviderPart.Bytes("&lt;media/type>", &lt;yourBytes>)), or ProviderContent.FormData(ProviderPart.Bytes(...).Named("&lt;field>", "&lt;file name>")), with its credential as any send's (ProviderCredential.Granted(grant)). Never an HttpContent, a stream or a JSON body as bytes. ([Vendor calls: A document, sent as its bytes](../providers.md#a-document-sent-as-its-bytes))

### A fact no operation says (a trial converted, a quota crossed)

- `[ProductEvent]`: A [ProductEvent] record in Contracts, tracked from the handler, context.Track(new TrialConverted(...)), committing with the write. Only what no operation says: never one restating its operation (InvoiceIssued beside invoices.issue), a first, or a name and a bag of properties. ([Product events: A fact no operation says](../events.md#a-fact-no-operation-says))

### A feature flag decided by the app's own flag service (FeatureManagement, OpenFeature)

- `IFlagSource`: An internal sealed IFlagSource over the app's flag service, IsOnAsync(flag, partition, ct) answering the [Flag]'s name for the tenant (null to leave it to Levee.Plans), registered in Composition beside the admissions; [Gated] and IFlags read it. Never an IAdmission of the app's gating by hand. ([Plans, flags and settings per tenant: A flag from the app's own flag service](../plans.md#a-flag-from-the-apps-own-flag-service))

### A feature on for some tenants (a plan's feature, a beta)

- `[Flag]`: A [Flag("&lt;your.flag>")] public sealed record in Contracts; [Gated(typeof(&lt;YourFlag>))] on an operation behind it, refused flag.off and unlisted where it's off; await flags.IsOnAsync&lt;YourFlag>(ct) (IFlags) in a handler that only varies. Never a flag read by its name, nor a setting of the deployment's. ([Plans, flags and settings per tenant: A flag](../plans.md#a-flag))

### A form whose input may be refused

- `LeveeResults`: &lt;HxForm Post="@SaveNote.For(Tenant)"> to a post fragment; refused (ErrorKind.Validation, or return Refuse("text", "...")), the form again under @if (Refused is not null), 422, errors beside fields (Refused.For("text")). An app's endpoint: LeveeResults.Invalid&lt;TForm>(...). ([Webs: Failures and 422](../web.md#failures-and-422))
- `dotnet levee generate form`: Start from dotnet levee generate form NewNote --operation CreateNote --on Notes: a post fragment, NewNote (Fragment&lt;TResult>), a field per member; refused, the form again, 422; done, NewNoteEvents.Sent (an HxEvent&lt;NewNoteSent>). The page: &lt;NewNoteForm Tenant="@Tenant" />. ([Webs: Failures and 422](../web.md#failures-and-422))

### A job a later write makes pointless (a newer request, an undo, a stop)

- `IJobs`: await jobs.CancelAsync(&lt;yourAggregate>.Job, ct) in that write's handler, the id its enqueue answered kept by the aggregate: committed with it, held to its scope. ([Jobs & processes: A job cancelled by a write](../jobs.md#a-job-cancelled-by-a-write))

### A job run as its enqueuer is now (today's roles, not at enqueue)

- `IJobPrincipals`: An IJobPrincipals in Composition, turning each job's stored JobPrincipal back into the app's principal; one restored as someone else cancels the job. ([Jobs & processes: An operation as a job](../jobs.md#an-operation-as-a-job))

### A job's failure recorded (a message marked failed, a hold released)

- `IDiscardedAs<TDiscard>`: IDiscardedAs&lt;TDiscard> on the job's operation (Effects.Write), Discarded(JobDiscarded discarded) making an internal Effects.Write operation of its scope kind from the input and discarded.End, .ErrorCode, .MayHaveReached. Never a catch in the handler or a sweep over stuck rows. ([Jobs & processes: A job that ends unfinished](../jobs.md#a-job-that-ends-unfinished))

### A key, password, token or identifier only the handler reads (a tax id)

- `[Secret]`: [Secret] on the property ([property: Secret] on a positional record), any type: the handler reads it as sent, redacted everywhere else; a job or step carrying one needs AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = ...), from a [Secret] setting. ([Security: Redaction](../security.md#redaction))

### A later query seeing pending writes, or answering what a save writes (a root's new Version)

- `IFlush`: IFlush, taken by the handler or the adapter, sends pending writes in the open transaction the dispatcher still commits; a handler answering what the save writes (a versioned edit's new Version) flushes before reading it. Never SaveChanges. ([Aggregates: A flush](../aggregates.md#a-flush))

### A library with tables of its own (OpenIddict, an identity store)

- `[SeparateContext]`: A context marked [SeparateContext("Library")], registered with AddLeveeSeparateContext&lt;T>, one per library (OpenIddict's, ASP.NET Core Identity's), outside every operation. Never held by the app's code, which reaches the store through a port. ([Postgres & RLS: A library's own store](../postgres.md#a-librarys-own-store))

### A live screen

- `IChangeSignals`: The write raises a signal (RaiseAsync), delivered only if it commits; the subscription's handler watches (WatchAsync) and reads again. A signal is a kind and a key, never the data. ([Subscriptions: Following changes](../subscriptions.md#following-changes))
- `ISubscription<TItem>`: An ISubscription&lt;TItem> declared like an operation, its ISubscriptionHandler streaming items as server-sent events as they change; holding no transaction, it reads through operations. ([Subscriptions: The subscription](../subscriptions.md#the-subscription))
- `LeveeLive`: Start from dotnet levee generate live &lt;Page> --from &lt;Subscription>. One stream per page: LeveeClient.Live(subscription, LiveEvent.Push(NoteEvents.Changed, NoteList.For(tenant))); &lt;HxLive Stream="..."> around &lt;HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed" Rendered="true" />, its first paint the list rendered with the page. ([Webs: Live pages](../web.md#live-pages))

### A live screen a reader resumes where it was

- `IResumableSubscriptionHandler<TSubscription, TItem>`: IResumableSubscriptionHandler&lt;TSubscription, TItem>: SubscribeAsync watches, reads what is and the position read with it in one read-only operation, yields each item then Resumable.At(position), then each change and its position; ResumeAsync watches, answers null when it no longer keeps the position, else the changes past it. Positions from a feed (FeedCursor), never "where id > last". ([Subscriptions: Resuming a stream](../subscriptions.md#resuming-a-stream))

### A module of the app's own whose records are tables in the app's database

- `[ModuleModel]`: In the module's Adapters, [ModuleModel] internal static void Map(ModelBuilder modelBuilder), each table's isolation declared on its mapping (HasScopeIsolation); its repositories take DbContext. The app's context's project references the module's Adapters, and its OnModelCreating calls modelBuilder.MapModules(). Never a second context, a model customizer, or the module naming the app's context. ([Postgres & RLS: A module's tables](../postgres.md#a-modules-tables))

### A nightly run over thousands of rows, or every row recomputed without flooding the queue

- `IPageQueued<TCursor>`: A process paging the rows: context.EachPageAsync("&lt;your-walk>", &lt;start>, after => new &lt;YourPage>(after), ct), each page an operation enqueuing a job per root past the cursor (Unique: true), answering an IPageQueued&lt;TCursor>. Never one operation reading every row, or enqueuing outside a step. ([Jobs & processes: A backfill, a page at a time](../jobs.md#a-backfill-a-page-at-a-time))
- `IProcess<TInput>`: An Oxbow periodic job (AddPeriodicJob, in Composition) whose worker sends an internal platform operation as a SystemPrincipal, starting an IProcess&lt;TInput> per tenant, each retrying and resuming alone. Never a hosted loop, which runs on every node. ([Jobs & processes: Scheduled work](../jobs.md#scheduled-work))

### A page hiding the buttons its person can't use here

- `OperationContext`: A read of the app's own at the place (an IScopedOperation) answering context.Access: the access words the caller may use there, its roles' together held to its credential, null where nothing limits it; the page asks it as it renders. GET /ops?scope=&lt;scope key> (?parent=&lt;parent> at an organization's level) hides from a member what a membership there decides and none of their roles grants. Both only tell: every call is still the policy's. ([Security: What a caller may do here](../security.md#what-a-caller-may-do-here))

### A page reached by a link carrying its own token (a share link, an emailed receipt)

- `LeveeProblems`: A Projection route whose caller delegate (MapSharedNote(http => ...)) verifies the token, making an IScopedPrincipal naming that record, which the policy grants. Never an operation sent as a SystemPrincipal or AnonymousPrincipal, or the token in its input (LEVEE045). ([Security: A link that carries its own token](../security.md#a-link-that-carries-its-own-token))

### A paid or slow vendor lookup kept for as long as its answer stays true (a valuation, a registry entry)

- `[ProviderAction]`: [ProviderAction("name", Acts.Reads, Keeps = true)] (KeepsAcrossScopes = true to share one row's answer across scopes), sent &lt;yourClient>.SendAsync(&lt;yourRequest>, static reply => reply.Status switch { HttpStatusCode.OK => reply.Read&lt;YourRecord>().KeepFor(&lt;yourTime>), HttpStatusCode.NotFound => reply.KeepFor&lt;YourRecord?>(null, &lt;yourTime>), _ => reply.Unexpected() }, ct), its credential the provider's own or sealed on the connection; request.Fresh() to ask again, ForgetAsync(credential, ct) or ForgetAsync(nameof(&lt;YourAction>), &lt;yourRequest>, ct) from a write. Never a cache or a table of the app's. ([Vendor calls: A vendor's answer kept](../providers.md#a-vendors-answer-kept))

### A parent's caller (an organization's webhook) handing work to one of its partitions

- `IParentScopedPrincipal`: An IParentScopedPrincipal (ParentKey from authentication, never the input), made where the app authenticates: held to partitions under that parent, its routing read an [Operation(..., Level = ScopeLevel.Parent)], IPartitionClaims deduping and routing across them. ([Security: Work handed from a parent to one of its partitions](../security.md#work-handed-from-a-parent-to-one-of-its-partitions))

### A part of a page showing what the platform answers, which htmx fetches, posts to or refreshes

- `Fragment<TData>`: A Razor component: @inherits Fragment&lt;IReadOnlyList&lt;NoteView>>, protected override Task&lt;Result&lt;IReadOnlyList&lt;NoteView>>> LoadAsync(CancellationToken ct) => Platform.SendAsync(new ListNotes(Tenant), ct); the markup reads Data. Never an awaiting OnInitializedAsync (LEVEE036). ([Webs: Fragments](../web.md#fragments))
- `[Fragment]`: A Razor component, @attribute [Fragment("/{tenant}/notes/list")] (Method = FragmentMethod.Post for a form's or button's), each {name} a [Parameter], wired by its URL: &lt;HxRegion Get="@NoteList.For(Tenant)">, &lt;HxForm Post="@...">, &lt;HxButton Post="@...">. No hx-get, hx-post, hx-target, hx-trigger or hx-swap by hand. ([Webs: Fragments](../web.md#fragments))

### A part of the app built apart (a module), or one other code uses one way

- `[Brief]`: A module: Contracts, Domain, Application and Adapters projects, composed by one reference to its Adapters (from the context's project if it has tables, else the root); its pages a HostPart project the Host maps, app.Map&lt;YourPart>(&lt;YourCaller>). [Brief("&lt;YourNeed>", Shape = "&lt;YourShape>", Doc = "&lt;your/page.md#Your heading>")] on a type others use; dotnet levee brief in the app lists it. ([A module: You write](../modules.md#you-write))

### A person deleting their own account, and the tenant of one with it

- `ICallerAccount`: ICallerAccount in the handler of the person's own write ([Operation(..., Effects = Effects.Write | Effects.External, EndsPartition = true)] on an IScopedOperation keyed by their tenant, its access granted to the person alone, the policy comparing the key with their subject): await account.JudgeAsync(ct) first, never caught, so a call the ending refuses reaches nothing; then a vendor's act no rollback reaches, one safe to repeat (Acts.Idempotently, its already-gone answer read as done); what the app keeps of them copied while the account answers (ICallerAddresses.MineAsync onto a row of a table its migration declares KeepAfterEnding, the rest RemoveAtEnding); then if (await memberships.EndAsync(ct) is { IsSuccess: false } refused) return refused.Error; then await account.EndAsync(ct), never caught; the web returns LeveeSignIn.SignOut(returnUrl) once it succeeds. Either order; scope.last_owner where they're another partition's or organization's last owner, everything but the vendor's act rolled back; account.person_only for a delegate, staff, a guest, a key, a client, a job or a process, an assistant's or an MCP call, refused by JudgeAsync before the vendor. ([Security: An account ended by its person](../security.md#an-account-ended-by-its-person))

### A person's own verified email or phone (a profile's row, a vendor's check of a number they proved)

- `ICallerAddresses`: ICallerAddresses in the handler: (await addresses.MineAsync(ct)).FirstOrDefault(a => a.Kind == AddressKind.Phone)?.Address, Verification Confirmed or Vouched; sent by the person (an IMemberPrincipal), from a read that isn't [Cached] (LEVEE162). ([Security: A caller's own addresses](../security.md#a-callers-own-addresses))

### A public API of the app's own design (routes, versions)

- `LeveeApiEndpointRouteBuilderExtensions`: In a Projection, MapLeveeApi(prefix, caller, document) groups minimal-API routes, each returning the operation it sends from its path, query and LeveeBody&lt;T> (.Created(...) for a 201); the caller a delegate the Host or Composition supplies; AddLeveeOpenApi(document) documents it. ([Clients, catalog & MCP: A public API](../clients.md#a-public-api))

### A quota's limit per plan (100 lookups an hour on free, 10,000 on pro)

- `[PlanLimit]`: [PlanLimit("&lt;your.quota>", &lt;YourLimit>)] on the [Plan] record, for a [Quota] counted By = QuotaBy.Scope; the [Quota]'s own Limit wherever no plan names one. Never a limit read in a handler or an admission. ([Plans, flags and settings per tenant: A quota's limit per plan](../plans.md#a-quotas-limit-per-plan))

### A rate limit (lookups per hour, invitations per day)

- `[Quota]`: [Quota("lookups", By = QuotaBy.Subject, Limit = 100, WindowSeconds = 3600)] on the operation, past the limit quota.exceeded; By = QuotaBy.Member, Member = nameof(Address) counts by an input's value; QuotaBy.Parent across an organization, QuotaBy.Platform across all. Never a count then an insert, nor a reservation in an admission. ([Operations & the pipeline: A quota](../operations.md#a-quota))

### A record of how every operation ended, a refusal included

- `IOperationOutcome`: An IOperationOutcome, told after each operation's unit of work commits or rolls back, the input and a success's Result redacted as audited, within LeveeOptions.OutcomeTimeout; it keeps anything through an operation of its own. ([Operations & the pipeline: How an operation ended](../operations.md#how-an-operation-ended))

### A record that outlives the operation's rollback (an attempt kept when it fails)

- `Dispatcher`: An internal operation, sent through the Dispatcher as a SystemPrincipal by a Composition class implementing an Application interface the handler takes, who caused it (context.Principal.Subject) in its input: it commits in its own unit of work. Never for a billed send's record (Billed = true). ([Operations & the pipeline: A record that outlives its operation's rollback](../operations.md#a-record-that-outlives-its-operations-rollback))

### A rule across rows concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer

- `IAggregateRoot`: The rows are child rows of one aggregate (a team's members, HasMany(t => t.Members) on the team), the rule a method of its root (Team.StepDown); of two concurrent changes one is refused as store.stale. Not `for update`: with each row an aggregate of its own, two changes to two rows both commit. ([Aggregates: A rule across rows, without a row lock](../aggregates.md#a-rule-across-rows-without-a-row-lock))
- `IJobs`: One job per item: var enqueued = await jobs.EnqueueAsync(new IssueBill(tenant, id), new JobOptions(Unique: true), ct); if (!enqueued.IsSuccess) return enqueued.Error;. Unique skips only a job equal to one still to run, so the job's handler checks what's persisted. Not `for update skip locked`. ([Aggregates: A rule across rows, without a row lock](../aggregates.md#a-rule-across-rows-without-a-row-lock))

### A search box that finds a record from what someone half remembers (a name with a typo, the start of a word, an email or phone)

- `LeveeSearchExtensions`: e.HasSearch(s => s.Words(x => x.Name, x => x.Company).Email(x => x.Email).Phone(x => x.Phone)) in the model, on a table one scope's (HasScopeIsolation or EnableScopeIsolation); dotnet ef migrations add then writes migrationBuilder.EnableDeclaredSearch(TargetModel) into the migration's Up, which installs it (each table's isolation above it); the read: the entity's set, filtered, SearchAsync(text, take, SearchTypos.None, ct), then SearchAsync(text, take, ct) forgiving typos only where that found nothing, answering a SearchPage&lt;T> best first whose Truncated says to narrow the search. Never ILIKE '%' || text || '%', pg_trgm on the table, or a normalised column of the app's own. ([Record search: You write](../search.md#you-write))

### A second drain, or one whose receiver acts on what it's sent (a workflow)

- `LeveeEventsOptionsExtensions`: Another e.Drain(name, EventsFrom.Now, ...) in o.Events(...) with its own filter (d.Filter.Committed().On&lt;CreateInvoice>()): each drain its own cursor, buffer and losses, starting where told, taking what its filter selects. ([Product events: Several drains](../events.md#several-drains))

### A sent item's status polled by its age until it settles (a text's delivery, a payment's)

- `InboundCadence`: Each sent item a child with an age: o.PolledPer&lt;TRoot, TItem>(..., where: i => !i.&lt;YourSettled>, age: i => i.&lt;YourSentAt>), o.PolledBy&lt;TPoll>(InboundCadence.ByAge((until, every), ...)); the hook writes the status. ([A vendor's deliveries: A status by its age](../inbound.md#a-status-by-its-age))

### A sign-in ended for every client it reached (a person signing out)

- `SignInMethods`: Levee's: a web's revocation (connect/revoke) or connect/endsession ends that sign-in for every client; the person's other sign-ins go on. Only an app keeping something per sign-in adds o.SignIn.SignsOut(...), its write sent after a confirmed sign-out. ([Sign-in: Signing out](../sign-in.md#signing-out))

### A tenant the platform seeds, and its first member

- `LeveeOwner`: A verb the app writes in its Tool (the scaffold's has none): LeveeOwner.GrantMembershipAsync(transaction, tenant, subject, ["&lt;top role>"], ct) in the owner's own transaction, into a tenant with no member yet; dotnet levee dev tool -- first-member &lt;tenant> &lt;subject> in development. Every later member through an operation. ([Postgres & RLS: A tenant the platform seeds](../postgres.md#a-tenant-the-platform-seeds))

### A tenant's credential handed to what isn't an HTTP send (a CLI's environment, a socket's handshake)

- `ICredentialHandover`: An [Adapter(TakesCredentials = true)] taking ICredentialHandover: in a long step, handover.OpenAsync(this, &lt;yourConnectionId>, (&lt;YourRoot> r) => r.&lt;YourColumn>, [c => c.&lt;YourMember>], (credential, ct) => ..., ct), credential.Of(c => c.&lt;YourMember>) used inside. Never kept, returned or answered. ([A tenant's vendor connection: Handed to what isn't HTTP](../connections.md#handed-to-what-isnt-http))

### A test of the pipeline as production runs it, or of a vendor's webhook

- `LeveePostgres`: The scaffold's PipelineFixture, in &lt;App>.PipelineTests (&lt;LeveeRole>PipelineTest&lt;/LeveeRole>): WebApplicationFactory&lt;Entry> on LeveePostgres.StartAsync, connected as the app's role under row-level security, one for the run (an assembly fixture); test classes take it by constructor and run in parallel, each sending through the Dispatcher as a principal in a tenant of its own. An adapter's test fakes the vendor's wire. A store that doesn't answer: using var _ = pipeline.GrantStore.Fail(tenant); a job mid-flight: using var hold = pipeline.Jobs.Hold&lt;YourOperation>(tenant), await hold.ReachedAsync(ct), hold.Release(); Levee's own failures in a fake: LeveeRefusals.Of(LeveeErrors.&lt;YourCode>). Never a timed wait for a job. ([Testing: You write](../testing.md#you-write))
- `LeveeStandardWebhook`: LeveeStandardWebhook.Delivery("/webhooks/&lt;vendor>/&lt;connection>", secret, body, eventId) with the Host's test client, through the route the Host maps (o.Webhook&lt;TSource> in AddLeveeHost) as in production, awaiting what processing committed. Ed25519: LeveeEd25519Webhook.Delivery, a test's own key. Otherwise: as its vendor documents. ([A vendor's deliveries: Testing it](../inbound.md#testing-it))

### A test, in the project for what it needs

- `dotnet levee new`: Three test projects, by what a test needs, which dotnet levee new scaffolds (the browser's with the first web). &lt;App>.UnitTests (&lt;LeveeRole>UnitTest&lt;/LeveeRole>): pure code (the domain's rules, a handler's logic, a contract's shape), run before every commit, so it references no Levee.Testing, Testcontainers, Npgsql, EF Core (in-memory and SQLite too), WebApplicationFactory or Playwright, nor a TestSupport carrying them (LEVEE193). &lt;App>.PipelineTests (PipelineTest): operations sent through the Dispatcher on Postgres as the app's role, its PipelineFixture an assembly fixture, so classes run in parallel, each test on a tenant of its own; held to what the catalog declares (LEVEE127); no Playwright (LEVEE194). &lt;App>.BrowserTests (BrowserTest): a web's pages, through WebApplicationFactory against the platform stubbed on the wire, and in Chromium with Playwright. A fake several share: a TestSupport project. ([Testing: Three test projects](../testing.md#three-test-projects))

### A third-party MCP client a member connects once to a whole organization

- `IParentDelegatePrincipal`: builder.AddLeveeHost(host => host.Identity(o => o.ThirdPartyClients(t => t.ParentConnections().ParentNames(org => new &lt;YourNameOrganization>(org))))); [SignedIn(Caller.ParentDelegate)] record (string Subject, string ParentKey, string Client, IReadOnlySet&lt;string> Access) : Principal(Subject), IParentDelegatePrincipal; an organization-level read of its projects ([Operation(..., Level = ScopeLevel.Parent)]) so a client can name the project each call is for. ([Sign-in: A whole organization](../sign-in.md#a-whole-organization))

### A third-party MCP client the platform's staff connect, for staff-only work

- `IStaffDelegatePrincipal`: builder.AddLeveeHost(host => host.Identity(o => o.ThirdPartyClients(t => t.Staff()))), beside services.AddLeveeOperations(configuration, o => o.Staff()) where the app composes; MapMcp(...).LeveeResource("&lt;YourName>", "&lt;your.access>").LeveeStaffAccess("levee.&lt;set>.read", ...); [SignedIn(Caller.StaffDelegate)] record (string Subject, string Client, IReadOnlySet&lt;string> Access) : Principal(Subject), IStaffDelegatePrincipal with Kind => SubjectKind.Operator; the sign-in decision answering SignInAs.Staff for a third-party client's attempt under the platform's grant. ([Sign-in: Staff through any MCP client](../sign-in.md#staff-through-any-mcp-client))

### A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format: a serial number, a registration)

- `[ValueObject]`: A value object in Kernel with its own converter, declared [ValueObject(typeof(string))]; a fixed format, [ValueObject(typeof(string), Pattern = "^[A-Z0-9]{8}$")], its converter refusing a mismatch: no handler checks it. ([Value objects: You write](../value-objects.md#you-write))

### A vendor account's children each polled from a cursor of its own (its numbers, its mailboxes)

- `InboundOptions`: o.PollFrom&lt;TRoot>(where) and o.PolledPer&lt;TRoot, TChild>(c => c.&lt;YourRootKey>, c => c.&lt;YourVendorName>, where) on the source: each child its own cursor, lease and back-off, InboundPoll.Child naming it. No cursor table or poll job of the app's. ([A vendor's deliveries: Per child](../inbound.md#per-child))

### A vendor call that acts once per send the app decides on (a charge each billing period, a message per event)

- `IExternalEffects`: OnceAsync("&lt;effect>", operation.SendId, act, landed, ct) in an External handler, outside Levee.Http. ([Jobs & processes: An effect done once](../jobs.md#an-effect-done-once))
- `[ProviderAction]`: [ProviderAction("name", Acts.ByKey)], keyed by a send id it takes as a [SendId] parameter: WithIdempotencyKey(sendId). It names each distinct send the app means: give each intended send its own stable key, made of what durably names it (the subscription and its billing period, the id of the event that calls for a message) and copied into the input of the job that sends by the operation that decides to send, so every rerun of one send repeats it; context.NewId() only in an operation that runs once, held by an idempotency key (its caller's, or the one a process's step sends it under); the entity's id alone only for an action meant once per entity, ever. ([Vendor calls: What a key names](../providers.md#what-a-key-names))
- `[SendId]`: On the send id's parameter of the port, the keyed action and each method between, each passing its own on as handed; a handler passes operation.SendId. ([LEVEE130](../rules.md#levee130-a-send-id-is-made-where-the-send-is-decided))

### A vendor call that's billed per request, and a record of each for its invoice

- `IBilledSends`: IBilledSends.ListAsync(from, to, ct) in a handler reads every billed send and its outcome. No ledger, internal operation or Composition dispatcher of the app's for it. ([Vendor calls: A send the vendor bills for](../providers.md#a-send-the-vendor-bills-for))
- `[ProviderAction]`: [ProviderAction(..., Billed = true)] (SendIdHeader = "..." for a request id), sent only from an operation's handler or a process's long step. Tests: AddLeveeBilledSendRecorder() (Levee.Testing), its Sends; a pipeline test's AddLeveeVendorWire("&lt;provider>"), LeveePostgres.BilledSendsAsync(tenant). No record or SQL of the app's. ([Vendor calls: A send the vendor bills for](../providers.md#a-send-the-vendor-bills-for))

### A vendor credential chosen per call (a tenant's key, the platform's), as a bearer token, headers, the query or the path

- `ProviderCredential`: The action takes a ProviderCredential, sent WithCredential(credential): .Bearer(&lt;yourConnectionId>, &lt;yourToken>), .Basic, .Header, .Query or .Path ($"{ProviderCredential.InPath}/&lt;your-path>" as the path); refused, reply.CredentialRefused(). Never a key by hand in the path, WithHeader or WithQuery. ([Vendor calls: Which connection it was made with](../providers.md#which-connection-it-was-made-with))
- `ProviderCredential`: ProviderCredential.Headers(&lt;yourConnectionId>, ("&lt;Your-Account-Header>", &lt;yourAccountId>), ("&lt;Your-Key-Header>", &lt;yourKey>)): one connection, every part sent each attempt, refused and renewed whole (reply.CredentialRefused(), a ProviderCredentialExchange); never a part by WithHeader beside it. ([Vendor calls: A credential in several headers](../providers.md#a-credential-in-several-headers))
- `Sealed<TCredential>`: A [Credential] sealed partial record, secrets [property: Secret]; Sealed&lt;TCredential> on the connection, set with Sealed.Of(credential); the port takes it, the adapter sends ProviderCredential.Bearer(sealed, c => c.&lt;YourKey>); its first send a job loading the committed connection; opens told to an ICredentialOpenings. Never a plain column or text. ([A tenant's vendor connection: You write](../connections.md#you-write))

### A vendor reached only by its SDK (AWS's, one that takes an HttpClient)

- `[Provider]`: Hand the SDK &lt;client>.Transport() (its HttpClient argument, or from its HttpClientFactory), its retries off; each SDK call in an action, &lt;client>.SendAsync&lt;T>(async t => await &lt;sdkCall>(t), ct), keyed SendAsync&lt;T>(async (key, t) => await &lt;sdkCall>(key, t), sendId, ct), done once (Acts.Once: no key at the vendor, as Amazon SES) SendAsync&lt;T>(async t => await &lt;sdkCall>(t), sendId, ct => &lt;landedRead>, ct). ([Vendor calls: A vendor reached by its SDK](../providers.md#a-vendor-reached-by-its-sdk))

### A vendor send worthless after a time (a reminder after the appointment)

- `JobOptions`: new JobOptions(...) { Deadline = &lt;when> } on IJobs.EnqueueAsync: past it the job doesn't run and Levee.Http sends the vendor no action that changes it (job.deadline_passed). Never the handler's own time check. ([Jobs & processes: A job's deadline](../jobs.md#a-jobs-deadline))

### A vendor taking an idempotency key in the query or the body, not a header

- `[ProviderAction]`: [ProviderAction("name", Acts.ByKey, KeyQuery = "&lt;your_key_parameter>")] or KeyMember = "&lt;your_key_member>" (the body's top-level member, as the wire names it), keyed WithIdempotencyKey(sendId). Never the key by WithQuery, in the path, or a body not carrying it. ([Vendor calls: Where the key goes](../providers.md#where-the-key-goes))

### A vendor that acts for each of the app's users by their consent (OAuth 2.0's authorization code, a refresh token kept and refreshed on every node)

- `AuthorizationCode<TClient>`: OAuthGrant.New() on the connection; AddLeveeAuthorizationCode&lt;YourSettings>(s => new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl), o => o.Scope = "&lt;your-scope>"); the connect operation returns AuthorizationCode&lt;YourApi>.BeginAsync(grant, ct) through the port; the browser's side one call, MapLeveeConsent&lt;YourFormPage>("&lt;your-form-path>", (string &lt;yourKey>) => new &lt;YourConnect>(&lt;yourKey>), "&lt;your-callback>", callback => new &lt;YourFinish>(callback)) (a Host's adds LeveeIdentitySession.Scheme, LeveeSignIn.Principal), the page a LeveePage&lt;ConsentFormState>, the finish's handler FinishAsync(callback, ct); DisconnectAsync(grant, ct) before it goes; WithCredential(ProviderCredential.Granted(grant)). A consent the app checks first: FinishPendingAsync(callback, ct), who consented read by Acts.Reads actions marked ReadsWhoConsented = true (each once: a userinfo, a mailbox's profile) sent ProviderCredential.Pending(pending), then ConfirmAsync(pending, ct) last in the same handler (or RejectAsync); where the account read is the one the app kept with the connection's generation, ConfirmContinuingAsync(pending, ConsentGeneration.Parse(&lt;keptGeneration>), ct), so its poll cursors carry over, and ConfirmAsync after it answers provider.consent_discontinued. An agent's, consented by a person: begin and finish both [Operation(..., "&lt;your-access>", Holders = Holders.Consent)] on an IHeldOperation input, the finish pending, its caller an ISessionPrincipal holding none. Never an authorization URL, PKCE verifier or token exchange of the app's own. ([A tenant's vendor connection: A user's consent](../connections.md#a-users-consent))

### A vendor that pushes over a socket held open (Slack's Socket Mode, Discord's gateway)

- `IInboundSocket`: [Port(RunsLong = true)] IYourSocket : IInboundSocket; an [Adapter(TakesCredentials = true)] connects in handover.OpenAsync, each envelope to socket.AcceptAsync(eventId, body, cursor, ack, ct); o.HoldFrom&lt;TRoot>(), o.HeldBy&lt;IYourSocket>(term, queue). No hosted service; no ack before AcceptAsync. ([A vendor's deliveries: A held socket](../inbound.md#a-held-socket))

### A vendor token the app exchanges itself per connection (not one registration's client credentials), had again when refused

- `ProviderCredential`: The action takes a ProviderCredentialExchange, sent WithCredential(exchange), its read answering reply.CredentialRefused() on a 401; the adapter passes the app's own exchange, (refused, ct) => a ProviderCredential.Bearer(&lt;yourConnectionId>, &lt;yourToken>) from its cache per connection, letting the refused one go. No 401 loop or resend of the app's. ([Vendor calls: A token the app exchanges itself](../providers.md#a-token-the-app-exchanges-itself))

### A vendor's API over HTTP

- `TenantEndpoint`: A TenantEndpoint (TenantEndpoint.Of(url), taken [property: Secret]) on the connection; AddLeveeEndpointProvider&lt;YourClient>(); ProviderRequest.Post(endpoint, body).WithCredential(ProviderCredential.Signed([c.SecretA, c.SecretB], s => s.Secret)), Acts.ByKey; a test adds AddLeveeEndpointResolver().Resolves(host, address). Never a URL string through a port. ([A tenant's vendor connection: A tenant's endpoint](../connections.md#a-tenants-endpoint))
- `[Provider]`: In the Adapter project, a class marked [Provider("name")] taking ProviderClient&lt;itself>, each action a method marked [ProviderAction] by its effect at the vendor (Acts.Reads, Idempotently, ByKey or Once), its records mapped into the app's types. Never its own HttpClient. ([Vendor calls: The typed client](../providers.md#the-typed-client))
- `dotnet levee generate adapter`: `dotnet levee generate adapter Acme --port IPrices --transport http --acts reads` (or `idempotently`; `bykey` and `once` keyed on the port's `[SendId]`) writes the adapter over a typed provider client, its registration and a faked-wire test in the PipelineTest project; previewed until `--write`. ([Vendor calls: Scaffolding an adapter](../providers.md#scaffolding-an-adapter))

### A vendor's answer read as it arrives (a model's tokens)

- `ProviderStream<TEvent>`: The action sends StreamAsync&lt;TEvent>(request, ct), or reads events by name with reply.Events(e => ...); the port answers Task&lt;Result&lt;IAsyncEnumerable&lt;T>>>. ([Vendor calls: A streamed answer](../providers.md#a-streamed-answer))

### A vendor's callback answered with an operation's result (a synchronous webhook)

- `LeveeHttpRequestExtensions`: A route in MapLeveeApi's group, LeveeBody&lt;T> the payload; its caller delegate verifies Request.LeveeRawBodyAsync(maxBytes, ct), making the connection's principal or null. Never a signature checked in the operation, a SystemPrincipal sending what a webhook says, or the stream read twice. ([Clients, catalog & MCP: A webhook](../clients.md#a-webhook))

### A vendor's deliveries kept, processed as the connection with each write once, polled, replayed

- `IInboundDeliveries`: IInboundDeliveries in a handler: ListAsync(source, since, take, ct) in a read, what arrived and how each ended; ReplayAsync(delivery, ct) in a write, reprocessing one failed, refused or rejected. ([A vendor's deliveries: Looked at, and replayed](../inbound.md#looked-at-and-replayed))
- `IInboundPoll<TRecord>`: An IInboundPoll&lt;TRecord> in a Projection, o.PolledBy&lt;TPoll>(every), or o.PollFrom&lt;TRoot>(where) with no webhook (an IInboundHook&lt;TRecord> source): PollAsync reads past poll.Cursor via poll.ReadAsync, answering an InboundPage of InboundPolled(eventId, record). No cursor or poll job of the app's. ([A vendor's deliveries: Polled](../inbound.md#polled))
- `LeveeInboundServiceCollectionExtensions`: AddLeveeInbound&lt;TSource, TRecord>(name, o => o.ConnectFrom&lt;TRoot, TKey>([r => r.&lt;YourKeySlotA>, r => r.&lt;YourKeySlotB>], k => k.&lt;YourSecret>, where: r => r.&lt;YourEnabled>)); a key in settings: o.Connect = (services, connection, ct) => an InboundConnection. Never a key opened by hand in Connect. ([A vendor's deliveries: Processed as the connection](../inbound.md#processed-as-the-connection))

### A vendor's delivery (a mail, a text, a push, a webhook) captured in development, not sent

- `[Delivers]`: [Delivers(DeliveryChannel.Email)] beside the action's [ProviderAction], and no member for it on the provider's stand-in (a delivery is captured, never stood in); where the provider is registered, services.AddLeveeDelivery&lt;YourProvider, YourBody>(nameof(&lt;YourProvider>.&lt;YourAction>), body => new DevDelivery([body.&lt;YourRecipient>]) { Subject = ..., Text = ... }); for an action that reads the vendor's answer, all three type arguments, which C# can't infer: services.AddLeveeDelivery&lt;YourProvider, YourBody, YourAnswer>(nameof(&lt;YourProvider>.&lt;YourAction>), body => new DevDelivery([body.&lt;YourRecipient>]) { ... }, body => new &lt;YourAnswer>(...)). Never an IsDevelopment() branch or an adapter of the app's own that writes files. ([Developing locally: Inbox](../dev.md#inbox))

### A vendor's emulator or local server on a developer's machine (Dev = DevUses.Local)

- `[Provider]`: https, under a development CA the provider's own SocketsHttpHandler trusts (SslOptions.CertificateChainPolicy, CustomRootTrust) where the app's [AdapterSetup] registers it, the CA and the stand-in's address in appsettings.Development.json alone. Never http, nor trust widened beyond the provider's own client. ([A tenant's vendor connection: Where it's opened](../connections.md#where-its-opened))

### A vendor's token for the app's client id and secret (OAuth 2.0 client credentials)

- `ClientCredentials`: A settings record (token URL, client id, [property: Secret] client secret); AddLeveeClientCredentials&lt;TSettings>(s => new ClientCredentials(s.TokenUrl, s.ClientId, s.ClientSecret)) on AddLeveeProvider&lt;TClient, TSettings>'s result. No token client, cache or authentication handler of the app's. ([Vendor calls: OAuth 2.0 client credentials](../providers.md#oauth-20-client-credentials))

### A vendor's webhook (a signed callback: an inbound text, a payment's event)

- `ConnectionInScope`: A [Credential] record ([property: Secret] string Secret) as Sealed&lt;TKey>? WebhookKeyA and WebhookKeyB on the root; o.ConnectFrom&lt;TRoot, TKey>([r => r.WebhookKeyA, r => r.WebhookKeyB], k => k.Secret); the policy grants ConnectionInScope or ConnectionUnderParent. Never a key looked up in Connect. ([A vendor's deliveries: From a connection](../inbound.md#from-a-connection))
- `IInboundSource<TRecord>`: An IInboundSource&lt;TRecord> in a Projection (EventId from what the signature covers, Verify, DeliverAsync through InboundSender.DecideAsync or WriteAsync(step, write)), registered with AddLeveeInbound&lt;TSource, TRecord>(name, o => o.ConnectFrom&lt;TRoot, TKey>(...)) where the app composes, mapped in the Host by builder.AddLeveeHost(o => o.Webhook&lt;YourSource>("/webhooks/&lt;your-vendor>/{connection}")). Never a signature checked in the operation, or operations sent from the request. ([A vendor's deliveries: You write](../inbound.md#you-write))
- `LeveeWebhookEndpointRouteBuilderExtensions`: builder.AddLeveeHost(o => o.Webhook&lt;YourSource>("/webhooks/&lt;vendor>/{connection}")) and app.MapLeveeHost() in the Host: the body read once under its cap, verified with the connection's material, kept with its processing, then 2xx. Never 4xx for the payload's shape. ([A vendor's deliveries: You write](../inbound.md#you-write))

### A vendor's webhook whose deliveries aren't all the app's (an account-wide webhook), declined before they're kept

- `IInboundFilter<TRecord>`: IInboundFilter&lt;TRecord> on the source beside IInboundSource&lt;TRecord>: KeepsAsync(record, arrival, ct) answers false for a delivery that isn't the app's, from the record or one read, arrival.ReadAsync(new &lt;YourLookup>(&lt;YourArguments>), ct). Never a filter in DeliverAsync after the delivery is kept, or a write, a job or a vendor's send from the check. ([A vendor's deliveries: Declined before it's kept](../inbound.md#declined-before-its-kept))

### A webhook written once across an organization's projects, its conversation kept where it began

- `IPartitionClaims`: IPartitionClaims in the partition's write an IParentScopedPrincipal sends: ClaimAsync(ClaimKind.Dedup, "event:&lt;connection>:&lt;id>") not Acquired, a duplicate; ClaimAsync(ClaimKind.Route, "conversation:&lt;line>:&lt;phone>") held by another partition fails the write. FindAsync(key) in the parent's read. ([Security: Written once across the parent, kept where it began](../security.md#written-once-across-the-parent-kept-where-it-began))

### A write a client may send again (a lost answer, a retry)

- `Idempotency`: Its Idempotency on [Operation] (an edit Idempotent; a create whose caller picks the id, Conflicts) and an Idempotency-Key header on the send (or Levee.Client's): sent again, it answers the first result. A result carrying a [Secret] isn't kept, so its repeat answers idempotency.replayed. ([Operations & the pipeline: A write sent again](../operations.md#a-write-sent-again))

### Agents calling the platform's operations as tools

- `LeveeMcpBuilderExtensions`: WithLeveeOperations() on the app's MCP server builder: a tool per callable operation, sent through the dispatcher as the principal it resolves, listed as IAccessPolicy.ListsAsync and each IAdmission.ListsAsync list the caller. ([Clients, catalog & MCP: MCP](../clients.md#mcp))

### An adapter's own setup (a typed client, its options, a vendor's SDK)

- `[AdapterSetup]`: An internal static method in the Adapter project marked [AdapterSetup], taking (IServiceCollection services, IConfiguration configuration), which every composition root's AddLeveeOperations calls: nothing registers its needs by hand. ([Vendor calls: Its setup](../providers.md#its-setup))

### An agent's tools or a client's operations, listing only what its caller may call

- `IAccessPolicy`: ListsAsync on the app's IAccessPolicy, beside AuthorizeAsync (an IAdmission's ListsAsync too): true when some scope would grant the principal the operation, given no input or scope; MCP's tools/list and GET /ops leave out what it doesn't list. It never grants. ([Security: What a caller is shown](../security.md#what-a-caller-is-shown))

### An app people sign in to with no organizations (an account each)

- `Join`: Each person a tenant of one, its key their subject (one that may hold a ':' escaped, Uri.EscapeDataString, in the key and the policy alike): [Operation("accounts.open", "&lt;YourAccess>", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found)] on an IScopedOperation, sent as them after their first sign-in, which the sign-in decision admits with no membership yet; each operation on the account's data an IScopedOperation of that key, its tables under EnableScopeIsolation; the IAccessPolicy grants a person only where request.Scope.Key == &lt;YourPerson>.Subject, so a second member is refused. Deleted by its person in one write that ends the tenant and the account together (ICallerAccount), never by ending the tenant alone, whose key is refused for good. Never Unscoped rows filtered by a user id. ([Security: An account of each person's own](../security.md#an-account-of-each-persons-own))

### An edit two people may make at once, or a write derived from a root it only read, which an older one mustn't overwrite

- `IReadVersionedOperation<TId>`: An IReadVersionedOperation&lt;TId> naming the root it read (ReadRootId) and its version (ReadVersion, the root's Version): moved since, refused store.stale. Derived from some members: e.HasInputs("&lt;name>", r => new { r.A }) in the model, the adapter answering await db.InputsOfAsync(root, "&lt;name>", ct) as ReadInputs. Never a counter of the app's. ([Aggregates: A write held to a root it only read](../aggregates.md#a-write-held-to-a-root-it-only-read))
- `IVersionedOperation<TId>`: An IVersionedOperation&lt;TId> naming the root it edits (RootId) and the version its caller saw (ExpectedVersion, a view's Version): a stale edit is refused store.stale before the handler acts. ([LEVEE114](../rules.md#levee114-a-versioned-operation-writes))

### An email people read (an invitation, a receipt, a sign-in code)

- `dotnet levee generate emails`: `dotnet levee generate emails` (or `new --emails`) writes `src/<App>.Emails`, a Razor project of Mailboat templates (`EmailTemplate<TTemplate, TModel>`, its `Subject` and its `Samples()`), and a unit test holding each sample to its accepted snapshot. The port takes what the email says, never markup; its vendor's adapter renders it with `IEmailRenderer`. Seen with `dotnet mailboat dev`. ([Vendor calls: An email's templates](../providers.md#an-emails-templates))

### An operation that hands out access words (issues a key, a client or an invitation holding them), called by an AI's client

- `[HandsOutAccess]`: [property: HandsOutAccess] on the input that carries the words (IReadOnlyList&lt;string>): a connected client lacking one is challenged 403 insufficient_scope for it, so its person consents to it and the call is made again. ([Sign-in: A call handing out words its connection lacks](../sign-in.md#a-call-handing-out-words-its-connection-lacks))

### An organization founded by the platform's staff, its row the app's

- `IParentFounding`: A class in the Adapters implementing IParentFounding: FoundAsync(parent, owner, context, ct) inserts the app's organization row through its context and answers Unit.Value, or the app's refusal; registered builder.Services.AddScoped&lt;IParentFounding, &lt;YourFounding>>(). ([The platform's administration: An organization founded by staff](../admin.md#an-organization-founded-by-staff))

### An organization's own rows its members change

- `LeveeMigrationBuilderExtensions`: migrationBuilder.EnableScopeParentWrites(table, "OrganizationId") on the organization's table; an [Operation(..., Level = ScopeLevel.Parent, Effects = Effects.Write)] on an IParentScopedOperation input writes it, its role there granting the access. Never a platform write sent as the member. ([Security: An organization's own rows](../security.md#an-organizations-own-rows))

### An organization's own server calling any of its projects (a client registered at its level)

- `ParentClientAttempt`: IRegisteredClients in a Level = ScopeLevel.Parent write; its token a [SignedIn(Caller.ParentClient)] record (Subject, ParentKey, Access), each call naming its project; o.SignIn.AdmitsParentClients(...) asks whether it's issued one. ([Sign-in: An organization's own server](../sign-in.md#an-organizations-own-server))

### Another service, a CLI or a web calling the platform

- `LeveeClient`: Levee.Client in a Client project: AddLeveeClient with a Contracts project's LeveeCatalog (in a web, LeveeWebCatalog: every Contracts project it references, a module's too), then SendAsync(operation) for a typed Result; resending a lost write, SendAsync(operation, key, ct). Never its own HttpClient aimed at /ops. ([Clients, catalog & MCP: You write](../clients.md#you-write))
- `LeveeDeviceSignIn`: using var device = new LeveeDeviceSignIn(new Uri("https://&lt;your-host>/"), "&lt;your-device-client>"): StartAsync, show UserCode and VerificationUri, WaitAsync for the person's tokens, RefreshAsync before they expire. ([Sign-in: A device](../sign-in.md#a-device))

### Calling another Levee platform from this one (its operations, typed)

- `dotnet levee connect`: `dotnet levee connect Billing --url https://billing.example.com/ops` writes a typed client of the operations its OAuth client was granted into the Adapter project; an adapter of the app's port takes `BillingApi` and maps its types. `dotnet levee connect Billing` again takes what changed, naming each change; `--check` in CI. Never the other platform's Contracts project, nor a hand-written HttpClient. ([Vendor calls: Another Levee platform](../providers.md#another-levee-platform))

### Data about a person (a name, a phone number, an email)

- `[Personal]`: [Personal] on the property ([property: Personal] on a positional record): answered, but kept out of the audit, outcomes and events; a write needn't answer a personal value, only its id. ([Security: Data about a person](../security.md#data-about-a-person))

### Data that belongs to one tenant (a team, an account)

- `IScopedOperation`: An operation whose input names its scope (IScopedOperation.ScopeKey), each table it reads held to it by row-level security (migrationBuilder.EnableScopeIsolation). Over every tenant: Platform = true; over none, Unscoped = true. ([Operations & the pipeline: Its scope](../operations.md#its-scope))

### Everything since a client last asked (a sync, a partner's poll), none missed, even a row committed late

- `FeedCursor`: The entity HasFeed() in the model, EnableFeed(table, key) in its migration; the read: the entity's set, filtered, AfterAsync(cursor, take, ct), answering a FeedPage&lt;T> whose Next the contract carries back as a FeedCursor, and whose Pending says rows are held back to ask for soon; a reader that wants only what comes next starts at the entity's set's NowAsync(ct). Never "where id > last" or "where created_at > last". ([Postgres & RLS: A feed](../postgres.md#a-feed))

### Field descriptions in one vocabulary, not on each member, and a number's unit

- `[Unit]`: [property: Unit("USD")] on a contract record's numeric member or list of numbers, or [Unit("USD")] on a numeric value object's type: its unit in catalog.json and every schema (x-levee-unit), held by levee diff as its type is; the vocabulary is the app's (LEVEE104). ([Product events: In the catalog](../events.md#in-the-catalog))
- `[Vocabulary]`: [assembly: Vocabulary(typeof(Terms))] in Contracts, over a static class of const strings named as the members they describe (public const string LastName = "Surname as on record."); no [Description]. Required = true refuses a member with no term. ([Clients, catalog & MCP: Field descriptions](../clients.md#field-descriptions))

### One consent of a user's sent to a vendor's several hosts (Google's mail, contacts and documents, each its own API host)

- `AuthorizationCode<TClient>`: A provider per host: the one whose consent it is registered AddLeveeAuthorizationCode&lt;YourSettings>(...) as for a user's consent, each other host's AddLeveeProvider&lt;YourOtherApi, YourOtherSettings>(s => s.Url).AddLeveeGrantOf&lt;YourOwnerApi>(), its actions sending WithCredential(ProviderCredential.Granted(connection.Grant)); begun, finished and disconnected through AuthorizationCode&lt;YourOwnerApi> alone. Never a second consent, client or token store for the other hosts. ([A tenant's vendor connection: One consent, several hosts](../connections.md#one-consent-several-hosts))

### One record that several modules' contracts carry (an address)

- `[SharedRecord]`: [SharedRecord] public sealed record Address(string Line1, string City), in a Contracts project the others reference; the domain's own type stays in Kernel or Domain, and one mapper checks one into the other. ([Value objects: A record several modules carry](../value-objects.md#a-record-several-modules-carry))

### One vendor source over connections kept in several tables (an organization's lines, a tenant's accounts)

- `LeveeWebhookEndpointRouteBuilderExtensions`: Each root named where the app composes, o.ConnectFrom&lt;TRoot, TKey>("&lt;your-root>", ...) or o.PollFrom&lt;TRoot>("&lt;your-root>", where); o.Webhook&lt;TSource>(pattern, "&lt;your-root>") per root in the Host's AddLeveeHost; InboundDelivery.Root says which. Never a source per table. ([A vendor's deliveries: Several roots](../inbound.md#several-roots))

### Pages a browser shows (a marketing site, the app, an admin)

- `LeveeWebServiceCollectionExtensions`: A Web project (&lt;LeveeRole>Web&lt;/LeveeRole>): AddLeveeWeb(), its paths plain ones of the web's that o.Paths moves, AddLeveeClient(LeveeWebCatalog.Catalog, ...) forwarding the browser's credentials, MapLeveeWeb&lt;App>(); &lt;Picture>, never &lt;img src> (LEVEE042). No handler, DbContext, HttpClient or vendor of its own. ([Webs: You write](../web.md#you-write))

### Plans a tenant is on (free, pro) and what each allows

- `[Plan]`: A [Plan("&lt;your.plan>", Flags = [typeof(&lt;YourFlag>)])] public sealed record in Contracts per plan, one Default = true, [PlanLimit(...)] beside it; a platform write sets a partition's with IPlans.SetPlanAsync(partition, plan). Never a plan column of the app's, nor an if on a plan's name. ([Plans, flags and settings per tenant: A tenant's plan](../plans.md#a-tenants-plan))

### Product analytics: what every caller did, without instrumenting each screen

- `IEventDrain`: Levee.Events referenced from the project declaring the app's context, then in AddLeveeOperations: o.Events(e => e.Drain("warehouse", EventsFrom.Beginning, sp => new MyDrain(...), d => { d.Login = "drain"; d.Filter.WithoutSubjects(SubjectKind.Operator); })), drained where the process adds Levee's jobs, and an IEventDrain: every operation an event. d.WakeOnCommit = true starts its run as a matching write commits, rather than at its next Interval. Staff out by that filter, never an app flag. A drain never retries an event itself: what it can never deliver it throws (a refusal, OperationFailedException, or ProductEventsRejectedException), rejected alone while the rest goes on; d.Attempts, only for a receiver deduping on event_id, caps a transient failure. ([Product events: Product analytics](../events.md#product-analytics))

### Roles a tenant defines

- `ITenantRoles`: o.Membership(m => m.Role(...).Assignable("&lt;word>", ...)) declares what a tenant may hand out; ITenantRoles in a partition's write (a partition with no parent) or a member's write at the organization's level (Level = ScopeLevel.Parent): DefineAsync(name, access) answers its TenantRole, EditAsync(role, name, access), DeleteAsync(role) (role.held while held or invited); ListAsync() in any operation there; assigned as IMemberships.GrantAsync(subject, ["&lt;YourRole>", new TenantRole(id)]). ([Security: Roles a tenant defines](../security.md#roles-a-tenant-defines))

### Rows a closed tenant leaves (kept for the law or a dispute, or removed with it)

- `LeveeMigrationBuilderExtensions`: In the migration that makes each table held to a scope, after its isolation: migrationBuilder.KeepAfterEnding(table, "&lt;why it's kept>", KeptFor.Days(&lt;days>)) (KeptFor.Ever for no end) or migrationBuilder.RemoveAtEnding(table); the write declaring EndsPartition = true calls IMemberships.EndAsync and removes the rest itself. Never a table left undeclared with rows, which fails the ending. ([Postgres & RLS: Rows when a partition ends](../postgres.md#rows-when-a-partition-ends))

### Rows and credentials of one agent (a source, a connection) inside a project, kept from its siblings

- `IHeldPrincipal`: The holder's table under migrationBuilder.EnableScopeHolderIsolation(table, "&lt;YourHolderColumn>") after its scope's isolation (or HasScopeHolderIsolation on its mapping); its caller an IScopedPrincipal and IHeldPrincipal, Holder from authentication ("agent:&lt;id>"); what manages every holder's rows [Operation(..., Holders = Holders.Any)]; the platform's own work for one holder an Internal = true operation whose input is an IHeldOperation (HolderKey; null or empty names none, whoever sends it). Never a holder filter in a handler, nor the holder in the scope key. ([Postgres & RLS: A holder inside a scope](../postgres.md#a-holder-inside-a-scope))

### Rows belonging above the tenant (an organization's members, read by each of its projects)

- `LeveeMigrationBuilderExtensions`: Each parent's table EnableScopeParentIsolation(table, "OrganizationId"); the partitions' table, after its own policy (EnableScopePartitionReadOnly, say), EnableScopeParents("projects", "Id", "OrganizationId"); the scope stays the partition's. Never ShareAcrossScopes for an organization's rows, nor a handler filtering by it. ([Postgres & RLS: A parent's rows, read by its partitions](../postgres.md#a-parents-rows-read-by-its-partitions))

### Rows the platform decides for a partition (its plan, its limits), which the partition only reads

- `LeveeMigrationBuilderExtensions`: migrationBuilder.EnableScopePartitionReadOnly(table, column): every subscope of the partition reads its rows, no other partition does, and only a platform operation writes them. Never a check in the handler. ([Postgres & RLS: Read by a partition, written by the platform](../postgres.md#read-by-a-partition-written-by-the-platform))

### Script a page runs in the browser (a picker, a relative time, a menu)

- `ViteAssets`: ui/src/elements/x-name.ts default-exporting class XName extends LeveeElement: light DOM around server-rendered markup, working in connected(signal) through this.on, this.every and this.later. Renders no HTML, fetches nothing; what a morph must keep: static override readonly owns = 'children'. ([Webs: Scripts as elements](../web.md#scripts-as-elements))

### Seeing what the platform serves (every operation, its input, result and errors)

- `dotnet levee catalog`: Builds the Host and lists every operation it serves; `--json` prints it as it's published. ([Clients, catalog & MCP: What's in it](../clients.md#whats-in-it))

### Sending a tenant's endpoints the platform's events (outbound webhooks)

- `IWebhooks`: IWebhooks in the scope's own operations: SubscribeAsync(operation.Endpoint, operation.Url, operation.Events) answering WebhookSubscribed once ([property: Secret] Url on the input), UnsubscribeAsync, RotateSecretAsync, TurnOnAsync, ListAsync, DeliveriesAsync, ReplayAsync; the delivery operation's handler calls SendAsync(operation.Delivery) alone, o.Webhooks(w => w.Deliver(d => new &lt;YourDeliverWebhook>(d.Delivery, d.Scope))). Never an HTTP call to a tenant's URL of the app's own, or a drain that sends webhooks. ([Outbound webhooks: Subscribing an endpoint](../webhooks.md#subscribing-an-endpoint))

### Settings: a vendor's address and key, a limit, a feature's switch

- `[Settings]`: A record marked [Settings("Section")] where it's taken, by constructor: never IConfiguration or IOptions. ([Vendor calls: Its settings](../providers.md#its-settings))

### Sign-in codes a vendor makes and checks (Twilio Verify, an OTP service)

- `SignInCodeAsk`: o.SignIn.SmsCodes(ask => new &lt;YourSend>(ask.Id, ask.Address), tried => new &lt;YourCheck>(tried.Id, tried.Reference, tried.Code)), EmailCodes the same: the send an internal, unscoped IOperation&lt;string> answering the vendor's reference, the check an IOperation&lt;SignInCodeVerdict> with the code [Secret], both through the app's port. Never a code page or an endpoint of the app's own. ([Sign-in: A code its vendor makes and checks](../sign-in.md#a-code-its-vendor-makes-and-checks))

### Signing in while developing (a web, curl, an MCP client, a test over HTTP)

- `LeveeDevelopmentAuthentication`: Each web: AddAuthentication().AddLeveeDevelopmentSignIn(new DevelopmentSignInField("sub", "Subject")), app.MapLeveeDevelopmentSignIn() at /sign-in and /sign-out (o.Paths moves them), its page o.Pages.DevelopmentSignIn&lt;YourDevelopmentSignInPage>() (@inherits LeveePage&lt;DevelopmentSignInState>); the Host: AddAuthentication().AddLeveeDevelopment(), one MapLeveeOperations delegate for Development and production. Development only. Never beside Levee.Identity, which takes its own tokens alone: there a command line signs a person in as a device does (LeveeDeviceSignIn). ([Webs: Signing in](../web.md#signing-in))
- `LeveeDevelopmentToken`: A Development token as the bearer: dotnet levee token sub=ada prints one; a test, LeveeDevelopmentToken.For(("sub", "ada")); each a claim the Host's AddLeveeDevelopment() reads. Development only; no token format of the app's. ([Webs: Signing in](../web.md#signing-in))

### Signing people in, in production (a password, a passkey, an external login)

- `ExternalScheme`: A [Credential] record (string Issuer, [property: Secret] string Secret) as Sealed&lt;T>? on the provider's row, keyed by its Guid: a tenant's own row in a table isolated by the tenant, its scheme named SchemeName.Of(tenant, providerId) so the secret is read in the tenant's scope (a row every scope shares, the Guid alone); services.AddLeveeSchemeSecrets&lt;YourRoot, YourCredential>(r => r.Client, c => c.Issuer, c => c.Secret) in Composition; the Host's answer new ExternalScheme(...) { Confidential = true }. Never the secret in a read's answer. ([Sign-in: Its client secret](../sign-in.md#its-client-secret))
- `IGuestPrincipal`: A [SignedIn(Caller.Guest)] record; builder.AddLeveeHost(host => host.Identity(o => o.SignIn.Guests(p => new &lt;YourKeepGuestWork>(p.Partition, p.Member)))), its operation an internal, idempotent write granting the member (IMemberships.GrantAsync); a web links its /guest?returnUrl= (o.Paths.Guest). ([Sign-in: Guests](../sign-in.md#guests))
- `IStaff`: o.Staff() declared; IStaff in a platform write: GrantAsync(address), GrantDomainAsync(domain), RevokeAsync(id); ListAsync(); the first grant sent by the platform's client (LeveeIdentitySetup.PlatformClientAsync). The decision admits attempt.Staff as SignInAs.Staff. ([Sign-in: Staff granted by the platform](../sign-in.md#staff-granted-by-the-platform))
- `IWebSessionStore`: Over a provider other than Levee.Identity, builder.Services.AddSingleton&lt;IWebSessionStore, YourStore>() beside AddLeveeSignIn: ReadAsync(key) and WriteAsync(key, expected, record), the write kept only over the version read, atomically, in anything every replica of the web shares (a Redis WATCH or script, a SQL row version), and RevokingAsync() listing the unexpired keys whose latest record says Revoking; AddLeveeSignIn(builder.Configuration, o => o.ProviderRevokesRotatedTokens = true) once the provider's revocation endpoint ends what a token rotated into (or it never rotates); a web over Levee.Identity registers none. ([Webs: In production](../web.md#in-production))
- `LeveeEndpointRouteBuilderExtensions`: No Levee.Identity: each web builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration), Identity:Authority the provider's; the Host AddJwtBearer with MapInboundClaims = false; MapLeveeOperations' delegate makes the Principal. Never an app credential table, hand-hashed token, credential-checking operation or web-written cookie. ([Sign-in: An external provider](../sign-in.md#an-external-provider))
- `LeveeIdentityServiceCollectionExtensions`: builder.AddLeveeHost(host => host.Identity(o => &lt;YourSignIn>)) and app.MapLeveeHost() after app.UseAuthentication() and app.UseAuthorization(); the Tool runs LeveeIdentitySetup. A tenant's provider whose first sign-in makes a member: its supplied scheme .ProvisionedIn(partition) and o.SignIn.Provisions(first => ...), never a middleware or UserManager in the Host. ([Sign-in: You write](../sign-in.md#you-write))
- `LeveeIdentitySetup`: In the Tool, as the owner, every deploy: LeveeIdentitySetup.CheckUpgradeAsync(owner, ct) before any migration (the app's first); LeveeIdentitySetup.MigrateAsync(owner, ct); Grants("identity") after LeveeSchema.Roles(app, jobs, "identity"); WebClientAsync (guests: true for a web that starts guests server-to-server; firstParty: true for the app's own web, which signs people in from its own pages), ScopedClientAsync, PlatformClientAsync or NativeClientAsync per client (guests attested by the Host's IGuestAttestation; a first-party native app's every step by its IFirstPartyAttestation). ([Sign-in: You write](../sign-in.md#you-write))
- `LeveeSignIn`: builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration) (Identity:Authority, ClientId, ClientSecret), app.MapLeveeSignIn() with the web's own pages, AddLeveeWeb(o => { o.Pages.SignOut&lt;YourSignOutPage>(); o.Pages.SignInFailed&lt;YourSignInFailedPage>(); o.Pages.SessionUnavailable&lt;YourSessionUnavailablePage>(); }), each page @inherits LeveePage&lt;SignOutState> (its form &lt;PostForm To="@State.SignOut">) in the web's own layout, at /sign-in, /sign-out, /sign-in/continue and /guest unless o.Paths moves them; a session that ended sent to the web's own sign-in page where it names one (o.Paths.SignInAgain = "/log-in", its steps at it or beneath it; o.Paths.SignIn = null for a web that signs in only there); User.LeveeCaller(): Guest, Person or Staff; a visitor's guest made on its first write, await HttpContext.SignInAsGuestAsync(ct), from a form carrying &lt;GuestKey />; a person signed in from the web's own pages, its client registered firstParty: true, await http.SendSignInCodeAsync(address, ct), then await http.SignInWithCodeAsync(code, ct: ct) (or VerifySignInCodeAsync for an AddressProof alone, then SignInWithProofAsync(proof, ct)), each a Result; an endpoint signing its caller out returns LeveeSignIn.SignOut(returnUrl); a test signs in with LeveeWebSession.CookieAsync. ([Webs: In production](../web.md#in-production))
- `[SignedIn]`: Internal records in Composition (public in the Host if none), each (string Subject): [SignedIn(Caller.Person)] IMemberPrincipal; Caller.Staff with Kind => SubjectKind.Operator; Caller.Guest IGuestPrincipal adding string ScopeKey; a credential's kind adds IReadOnlySet&lt;string> Access, its words, and IAccessLimitedPrincipal: Caller.Platform, Caller.Client IScopedPrincipal adding string ScopeKey, Caller.ParentClient IParentScopedPrincipal adding string ParentKey; a person, staff or guest string SessionId if needed; mapped by app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)). ([LEVEE044](../rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes))

### Something from outside the application (data, a vendor, a store), or one of several adapters chosen by name

- `IAdapters<TPort>`: [Port(Many = true)] with each adapter named ([Adapter("ecs")]), taken as IAdapters&lt;TPort> and asked for one by name, never a service locator; only some offered: [Port(Many = true, OfferedBy = "&lt;Your:Setting>")], never a dummy key or nullable setting. ([Vendor calls: A port and its adapters](../providers.md#a-port-and-its-adapters))
- `[Port]`: A port: an interface in Application marked [Port], named for the need, implemented in an Adapter project. Several, chosen by a setting: [Port(SelectedBy = "Providers:Name")], [Adapter("name")] on each. ([Vendor calls: A port and its adapters](../providers.md#a-port-and-its-adapters))

### State with rules of its own (an order, an account)

- `IAggregateRoot`: An aggregate: its root an IAggregateRoot in Domain, changed only by its methods, saved through an IRepository&lt;TAggregate> port; a part needing its own table, a child row of the root (HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired()); a plain value, a complex type. ([Aggregates: You write](../aggregates.md#you-write))

### The app's database logins (the app, the jobs, a Tool's owner), over verified TLS

- `LeveeDataSource`: LeveeDataSource.Create(configuration, environment, "app") where the app composes, one per login ("jobs" for AddLeveeOxbow, "owner" in a Tool), from Postgres:Host, Database, RootCertificate and Logins:&lt;login>:Username/Password (and :MaxConnections, the process's ceiling for the login, made once and handed to each holder). Never NpgsqlDataSource.Create from a connection string. ([Postgres & RLS: TLS to Postgres](../postgres.md#tls-to-postgres))

### The app's own facts about an operation (which agent may call it, its feature)

- `[OperationMetadata]`: An app attribute marked [OperationMetadata], on the operation: captured into the catalog (descriptor.Get&lt;T>()), where the access policy and every projection read it. ([Operations & the pipeline: The app's own facts about an operation](../operations.md#the-apps-own-facts-about-an-operation))

### The platform administering an organization's people, its first owner included

- `MembershipRoles`: A Platform = true write naming the organization: IInvitations.InviteAsync(organization, address, roles, expiresAt), IMemberships.GrantAsync(organization, subject, roles); o.Invitations(i => i.DeliverToParents(invite => new &lt;YourSendOrganizationInvitation>(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires, invite.InvitedBy))) delivers it, beside a partition's Deliver. A back-office client holds every word the top role grants (access.beyond_issuer). ([Security: The platform administers an organization](../security.md#the-platform-administers-an-organization))

### Third-party apps (an MCP connector) acting for a member, with their consent

- `IConsents`: builder.AddLeveeHost(host => host.Identity(o => o.ThirdPartyClients())); MapMcp(...).LeveeResource("&lt;YourName>", "&lt;your.access>"); [SignedIn(Caller.Delegate)] record (string Subject, string ScopeKey, string Client, IReadOnlySet&lt;string> Access) : Principal(Subject), IDelegatePrincipal; IConsents.MineAsync(), RevokeAsync(id). ([Sign-in: Third-party clients](../sign-in.md#third-party-clients))

### Usage a vendor counts outside Levee.Http (a CLI's tokens, a socket's seconds of audio, a computed cost), per tenant

- `IUsage`: [Meter("&lt;your-area>.&lt;your-meter>", "&lt;YourUnit>")] on the adapter (Recorded = true for a durable row; a unit as OpenTelemetry writes it, {token}, s, or an ISO 4217 code, USD), which takes IUsage and calls await usage.RecordAsync("&lt;your-area>.&lt;your-meter>", quantity, ct) after the vendor's work, a decimal (a vendor's double read as decimal and rounded once, decimal.Round(cost, 6, MidpointRounding.AwayFromZero)); its result may be discarded (Levee logs and counts what isn't recorded), read where the app mustn't go on unrecorded, never reported again. Read back with IUsageRecords in a handler. Never a tenant, subject or table of the app's for it. ([Vendor calls: Usage an adapter meters](../providers.md#usage-an-adapter-meters))
- `IUsageRecords`: IUsageRecords.TotalsAsync(from, to, ct) in a handler reads the recorded reports of its scope and holder, summed (TotalsByHolderAsync per holder: what each agent cost; a call per window for a total per day), or ListAsync, each saying whose it is. No ledger, table or SQL of the app's for it. ([Vendor calls: Usage an adapter meters](../providers.md#usage-an-adapter-meters))
- `[Meter]`: [Meter("&lt;your-area>.&lt;your-meter>", "&lt;YourUnit>")] on the adapter-side class that reports it (Recorded = true for a durable row): a bounded name and its unit, never on the port, a handler or anything in Application. ([Vendor calls: Usage an adapter meters](../providers.md#usage-an-adapter-meters))

### Values the platform sets per tenant (its seats, how long it keeps history)

- `[TenantSettings]`: A [TenantSettings("&lt;your.settings>")] public sealed record in Contracts, every member defaulted; await plans.SettingsAsync&lt;YourSettings>(ct) in the partition's operation, plans.SetSettingsAsync(partition, value, ct) from a platform write. Never [Settings] (the deployment's), nor a table of the app's a tenant's write can change. ([Plans, flags and settings per tenant: A tenant's settings](../plans.md#a-tenants-settings))

### What a provider uses in development (no if (IsDevelopment()) in a handler)

- `DevUses`: [Provider("name")] with a stand-in, [StandIn(typeof(&lt;YourApi>))] internal sealed class &lt;YourApi>StandIn : I&lt;YourApi>StandIn, one member per action but a delivery ([Delivers], captured, never stood in); or [Provider("name", Dev = DevUses.Sandbox)], Local, Off, Drop (every action Unit), Real with Because = "&lt;why>". Per run: dotnet levee dev --real|--off|--record &lt;provider>, --scenario &lt;provider>=&lt;name>. ([Vendor calls: In development](../providers.md#in-development))

### What an access word lets an app do, said to the person consenting

- `[AccessWord]`: [assembly: AccessWord("&lt;your.access>", "&lt;YourLine>")] in Contracts, once per word, one line written to the person consenting; every word a .LeveeResource(...) offers needs one. ([Sign-in: An access word's line](../sign-in.md#an-access-words-line))

### Whether a Host is up and ready for traffic (an orchestrator's probes, a load balancer's health check)

- `LeveeHealthEndpointRouteBuilderExtensions`: app.MapLeveeHealth().AllowAnonymous() in the Host: GET /health/live answers while the process does, GET /health/ready runs every health check (Levee's, and the app's own, AddHealthChecks().AddCheck&lt;T>(...)); either moved where the app composes, o.Paths.Live, o.Paths.Ready. Never a hand-mapped MapHealthChecks, nor a check that reads the app's rows. ([Deploying: A Host's health](../deploying.md#a-hosts-health))

### Who changed a record, and when

- `IAggregateHistory`: OfAsync(the root's id) in a handler, read from the audit every write records, held to the operation's scope. No history table of the app's. ([Postgres & RLS: History](../postgres.md#history))

### Who holds an email or phone number, for the platform's own work (suppression by address, a support lookup)

- `IAddressHolders`: IAddressHolders in the handler of an [Operation(..., Platform = true, Internal = true)] the system, staff or the platform's client sends: await holders.HolderAsync(address, ct) is { } subject; never in a [Cached] read (LEVEE162). Levee.Identity's. ([Security: Who holds an address](../security.md#who-holds-an-address))

### Who may do what

- `IAcceptsInvitation`: The invitee's accepting write names the invitation its email's link carried: record AcceptInvitation(string Tenant, Guid? Invitation) : IOperation&lt;YourTenant>, IScopedOperation, IAcceptsInvitation, with Joins = Join.Invited; signed in as another account, it's refused invitation.another_address, the invited address masked in its message. ([Sign-in: Invite-only](../sign-in.md#invite-only))
- `IAccessGrants`: An internal IAccessGrants in the module's Application, composed with it: Words its operations alone declare, GrantsAsync deciding by caller and scope as a policy does; the app's policy accepts it, _ when request.ModuleGranted => null, below what it refuses everyone. It sends, enqueues or calls nothing. ([Security: A module's grants](../security.md#a-modules-grants))
- `IAccessPolicy`: The app's one IAccessPolicy, in Composition (or the Host), asked once per operation before its unit of work opens, deciding by its access and scope (request.Scope.Key), its refusals declared with [Refuses]. Handlers never authorize. ([LEVEE113](../rules.md#levee113-an-access-policy-decides-by-scope))
- `IInvitations`: IInvitations in the partition's write: InviteAsync(address, ["&lt;YourRole>", ...], expiresAt), RevokeAsync(id), ListAsync(); the invitee's MineAsync(), DeclineAsync(id) and accepting write (Joins = Join.Invited) against IVerifiedAddresses. Email: o.Invitations(i => i.Deliver(invite => new &lt;YourSendInvitation>(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.Roles), invite.Expires, invite.InvitedBy))), with the Levee.Invitations package referenced where the app's context is. ([Security: An invitation by address](../security.md#an-invitation-by-address))
- `IMemberPrincipal`: An IMemberPrincipal (the token's sub alone), roles declared once, LeveeOptions.Membership(m => m.Role("owner", "owner", "member").Role("member", "member")): the database admits only members one of whose roles grants the access. No IAdmission of the app's. ([Security: A subject in many scopes](../security.md#a-subject-in-many-scopes))
- `IMemberships`: IMemberships in the partition's write: GrantAsync(subject, ["&lt;YourRole>", ...]) (the member's whole set of roles), RevokeAsync(subject) (scope.last_owner), at an organization too (Level = ScopeLevel.Parent); MineAsync() in an unscoped read; a platform write names an organization: FoundParentAsync(parent, subject), GrantAsync(parent, subject, roles); a platform read lists them, ParentsAsync(after, limit); a platform write ends one, EndParentAsync(parent), retiring the app's rows of it in the same write (scope.parent_held); the partition's own write declaring EndsPartition = true ends it, EndAsync(), its tables' rows removed or kept as its migrations declare (scope.partition_held, then scope.ended). ([Security: A subject in many scopes](../security.md#a-subject-in-many-scopes))
- `IParentScopedOperation`: An organization's own operation: [Operation(..., Level = ScopeLevel.Parent)] on an IParentScopedOperation input (ParentKey); its members write its own rows there (tables under EnableScopeParentWrites), and grant, revoke and invite (IMemberships, IInvitations), reaching every project under it. ([Security: Membership at a parent's level](../security.md#membership-at-a-parents-level))
- `Join`: The founding write: an IScopedOperation keyed by the app (a fresh id or slug), [Operation(..., Effects = Effects.Write, Joins = Join.Found)]; its caller (an IMemberPrincipal) takes the partition's top role, in the handler's transaction; a partition already taken: scope.taken. ([Security: A tenant founded by a person](../security.md#a-tenant-founded-by-a-person))
- `VerifiedAddressesServiceCollectionExtensions`: Signed in by another provider: services.AddLeveeVerifiedAddresses&lt;YourMember>(m => [m.&lt;YourVerifiedEmail>]), the Host's record carrying only what the provider verified. ([Security: Verified addresses](../security.md#verified-addresses))

### Work after a commit (an email, a vendor call, an integration event)

- `IJobs`: A job: IJobs.EnqueueAsync an operation from the handler of a write (Effects.Write), in its transaction, so it's queued only if the operation commits, run at least once. Never a table or loop of the app's. ([Jobs & processes: Committed together](../jobs.md#committed-together))
- `LeveeOxbowServiceCollectionExtensions`: AddLeveeOxbow(jobs, o => o.Queues["default"] = ...).AddLeveeJobs() where the app composes, jobs the jobs role's data source (LeveeDataSource.Create(configuration, environment, "jobs")), not the app's; some process works every queue the jobs name. ([Jobs & processes: Which process works which queue](../jobs.md#which-process-works-which-queue))

### Work outside the platform that runs for minutes (a CLI, a build, a model's loop)

- `ProcessContext`: A port marked [Port(RunsLong = true)], each method taking a CancellationToken; called only from a process: await context.LongStepAsync&lt;YourPort, YourResult>("&lt;your-step>", (port, ct) => port.&lt;YourCall>(&lt;YourArguments>, ct), ct). Never from a handler. ([Jobs & processes: A step that runs for minutes](../jobs.md#a-step-that-runs-for-minutes))

### Work that runs for minutes (a report, a search), or resumes where it stopped (an agent's turn, a backfill)

- `IProcess<TInput>`: An IProcess&lt;TInput> in Application, started by IJobs.StartAsync, each step a ProcessContext.StepAsync recorded on success, so a rerun resumes. A vendor's send: an Effects.External operation the step sends, keyed from the process's input. ([Jobs & processes: Long-running work](../jobs.md#long-running-work))
- `JobOptions`: new JobOptions(...) { Timeout = TimeSpan.FromMinutes(&lt;n>) } on IJobs.StartAsync or IJobs.EnqueueAsync, and context.HeartbeatAsync(ct) in a step computing for minutes without sending. Never Oxbow's JobTimeout raised for every job. ([Jobs & processes: A job's timeout](../jobs.md#a-jobs-timeout))
