# Options

<!-- generated from each public *Options type in src/ by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What an app sets on Levee's options types, by package: each setting, its type, its default and what it does.

## Levee

### InboundOptions

A source's settings, where the app composes.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Connect` | `Func<IServiceProvider, string, CancellationToken, ValueTask<InboundConnection?>>?` |  | The connection a delivery names in its route, read once from where the app keeps it: null when there's none (the vendor is answered 401, or the delivery isn't processed); a throw when it can't be read now (503, or tried again). |
| `MaxAttempts` | `int` | `10` | How many times a delivery is processed before it's kept as failed: a failure that may pass spends one. |
| `Retain` | `TimeSpan` | `TimeSpan.FromDays(3)` | How long a delivery's key is kept after it was last received, so the vendor's retries are its duplicates: the app's choice, at least the vendor's retry window. |
| `ReplayFor` | `TimeSpan` | `TimeSpan.FromDays(7)` | How long a delivery that didn't process keeps its payload, to be replayed. |
| `MaxBytes` | `int` | `256 * 1024` | The largest body taken: over it, 413 as it's read. |
| `Queue` | `string` | `"default"` | The queue its processing runs on; some process works it. |
| `IdentifyByBody` | `bool` |  | Deliveries are told apart by their body's hash, for a vendor that names no event: two identical events are one delivery, and the same event encoded twice is two. |
| `FilterTimeout` | `TimeSpan` | `TimeSpan.FromSeconds(1)` | How long a source's filter (`IInboundFilter{TRecord}`) has to decide, from a millisecond to 5 seconds: past it, the delivery is kept as if the filter had kept it, and its lookup goes on detached, still only reading. |
| `Naming` | `System.Text.Json.Serialization.JsonKnownNamingPolicy` | `System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase` | How the vendor names members on the wire, where its record's `[JsonPropertyName]` doesn't say; camelCase when unset. |

### JobOptions

When and where a job runs. `Unique` skips the insert while an equal job is still to run: the same operation and input, enqueued by the same caller in the same scope, since who it runs as is part of what's stored.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `RunAt` | `DateTimeOffset?` | `null` |  |
| `Queue` | `string?` | `null` |  |
| `MaxAttempts` | `int?` | `null` |  |
| `Unique` | `bool` | `false` |  |
| `Deadline` | `DateTimeOffset?` |  | The latest time Levee hands a send of the job's to a vendor: past it the job isn't run, and an action that changes the vendor isn't sent (`job.deadline_passed`). An operation's job only; a process takes none. Not part of what `Unique` compares: an equal job still to run keeps its own. |
| `Timeout` | `TimeSpan?` |  | How long one run of the job may take before its cancellation token is signalled, in place of Oxbow's `JobTimeout` (a minute by default) for every job of the node: a process that computes for minutes takes its own. Finite, from a millisecond to `MaxTimeout`. A run that ignores the token and returns still completes; one that ends on it spends an attempt. A dead run that never heartbeat is rescued once both this and Oxbow's `RescueStuckJobsAfter` have passed. Not part of what `Unique` compares. |

### LeveeOptions

| Setting | Type | Default | What it does |
|---|---|---|---|
| `RefuseUndeclaredErrors` | `bool` |  | A handler failing with a code its operation doesn't declare is a bug, answered `internal`, rather than only logged. For tests, where every path an assertion takes is checked against the contract; production keeps the code. |
| `SubscriptionKeepAlive` | `TimeSpan` | `TimeSpan.FromSeconds(15)` | How often a projection streaming a subscription writes something, so an idle proxy doesn't close it. |
| `SubscriptionRecheck` | `TimeSpan` | `TimeSpan.FromSeconds(30)` | How often a projection checks again that a subscription's caller may still read it (a revoked key, a lost membership), ending the stream when not: a subscription is authorized as it opens, and may outlive that. |
| `SubscriptionResume` | `TimeSpan` | `TimeSpan.FromHours(1)` | How long a position a resumable subscription's stream hands its reader holds (`IResumableSubscriptionHandler{TSubscription, TItem}`): one older opens the stream anew, the reader told to discard what it holds. A source that keeps its changes for less says so itself, as its replay can't reach a position. |
| `OutcomeTimeout` | `TimeSpan` | `TimeSpan.FromSeconds(5)` | How long the `IOperationOutcome` recorders, together, have to record how an operation ended: built, recording and disposed. The caller waits for them, after the commit too, so past it they're cancelled, logged, and left running, unawaited. |
| `CredentialOpeningTimeout` | `TimeSpan` | `TimeSpan.FromSeconds(5)` | How long the `ICredentialOpenings`, together, have to be told of an opening. Nothing that opened it waits: past it, they're cancelled, logged, and left running. |
| `IdempotencyKeyLifetime` | `TimeSpan` | `TimeSpan.FromHours(24)` | How long a write's idempotency key holds, counted from just before its commit (what runs at COMMIT, a deferred constraint, runs inside it): a retry within it gets the first result back; one after it runs as a new request. A process's step's key isn't held to it: it's kept while the process's job's row is in Oxbow's table, in any state. |
| `AppVersion` | `string?` | `EventFacts.EntryVersion()` | The release writing the audit and product events: the entry assembly's informational version by default, so a fact says which build made it, during a rolling deploy too. |
| `Paths` | `LeveePaths` | `new()` | Where the Host maps what Levee serves over HTTP: its operations and its health. |

## Levee.EntityFrameworkCore

### LeveeDataSourceOptions

How `Create` builds a data source beyond its settings.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Builder` | `Action<NpgsqlDataSourceBuilder>?` |  | What else the data source is built with (a type mapping, `EnableDynamicJson`, a root certificate callback, a periodic password provider), after the settings: an SSL Mode it weakens is refused as the settings' would be. Run again for the pool of its own Levee writes beside an operation from (a billed send's record), so that pool is built the same way. A callback that verifies the server itself (an SSL options callback's validation, its target host) is the app's to get right: Levee judges the mode, not the code. |
| `VerifiedElsewhere` | `string?` |  | Why this data source isn't verified TLS and needn't be: what verifies the server instead (a proxy beside the process, Cloud SQL's Auth Proxy). Set, a Host's start lets it connect unverified outside Development, and says so, with this reason, every time it starts. Never set to quiet the refusal: set `Postgres:RootCertificate` instead. |

## Levee.Events

### DrainOptions

How one drain reads the audit and its share of what's observed.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Login` | `string?` |  | The drain role's login, its key under `Postgres:Logins` (`drain`): the conventional shape, its data source made as every login's is (`LeveeDataSource.Create`), and what the Tool grants as the drain's role, read from the same declaration (`LeveeOwnerPlan`). Set this, `DataSource` or `ConnectionString`, one alone; with either of the others, the owner grants the role by hand. |
| `ConnectionString` | `string?` |  | The drain role's connection string, verified TLS outside Development as every data source is; `DataSource` is the shape, from the app's settings. A role of its own, granted `LeveeSchema.DrainGrants(role)`, which reads every scope's audit, its cursor and its rejections; it revokes nothing, so the role is a fresh one. Never the app's runtime role, which reads one scope at a time. |
| `DataSource` | `Func<IServiceProvider, NpgsqlDataSource>?` |  | The drain role's data source, where it's built rather than given as a string (`LeveeDataSource.Create(configuration, environment, "drain")`, or with callbacks a connection string can't carry): made once per process, and disposed with it. Set this or `ConnectionString`, never both. |
| `Schema` | `string` | `"public"` | The schema Levee's objects are in. |
| `BatchSize` | `int` | `500` | How many audit records one read takes: at least one. |
| `Interval` | `TimeSpan` | `TimeSpan.FromSeconds(5)` | How often the drain's job runs: at least a second, as Oxbow's periodic schedule allows. |
| `RunFor` | `TimeSpan` | `TimeSpan.FromSeconds(30)` | How long one run of the job delivers before it ends and leaves the rest to the next, inside Oxbow's job timeout. |
| `Attempts` | `int?` |  | How many times in a row a batch may fail transiently before it's sent an event at a time, and an event failing alone while the rest of its batch is taken is rejected (recorded, counted, replayable): null, the default, for never, the batch retried whole however long. A refusal is sent an event at a time whatever this is. Set it only for a receiver that dedupes on `EventId`: an event sent alone is a batch of its own id, and may repeat one whose answer was lost. |
| `WakeOnCommit` | `bool` |  | Whether a write that commits an event this drain may take starts its run at once, rather than at its next `Interval`: off unless set. Each process sends the wake after the commit, and a process working `Queue` enqueues the drain's job on it; the schedule stays, delivering what a wake missed (a process that died between the commit and the wake, one that polls only). Turn it on once every worker runs this release. |
| `Queue` | `string?` |  | The queue the drain's job is enqueued on: one some process works. |
| `ObservedFlush` | `TimeSpan` | `TimeSpan.FromSeconds(1)` | How long observed events gather in each process before they're sent, unless a batch fills first: with `Interval` and `BatchSize`, the latency what's downstream of the drain sees. |
| `ObservedCapacity` | `int` | `10_000` | How many observed events wait for this drain in each process before the newest are dropped and counted. |
| `Filter` | `DrainFilter` | `new()` | What this drain takes: everything, unless narrowed. |

### EventsOptions

The drains of product events the app declares, where it composes its operations: `o.Events(e => e.Drain(...))`.

| Setting | Type | Default | What it does |
|---|---|---|---|

## Levee.Invitations

### InvitationOptions

How Levee's invitations are delivered, configured where the app composes its operations (`AddLeveeOperations(configuration, o => o.Invitations(i => i.Deliver(...)))`). Without a delivery, an invitee finds theirs once signed in (`MineAsync`).

| Setting | Type | Default | What it does |
|---|---|---|---|

## Levee.Webhooks

### WebhookOptions

How Levee's webhooks are sent, configured where the app composes its operations (`AddLeveeOperations(configuration, o => o.Webhooks(w => w.Deliver(...)))`).

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Every` | `TimeSpan` | `TimeSpan.FromSeconds(5)` | How often Levee's job looks for deliveries due: the most a recorded event waits once its write has committed. |
| `Attempts` | `int` | `8` | How many attempts a delivery gets, since its write or its replay, before it has failed. |
| `RetryAfter` | `TimeSpan` | `TimeSpan.FromSeconds(30)` | The wait after a delivery's first failed attempt, doubled after each one since, to six hours at most. |
| `TurnOffAfter` | `int` | `20` | How many failed attempts in a row, its endpoint's answer or its silence, turn an endpoint off until its tenant turns it on. |
| `Overlap` | `TimeSpan` | `TimeSpan.FromHours(24)` | How long the secret a rotation replaces still signs beside the new one, while the tenant moves to it. |

## Levee.Identity.Host

### LeveeIdentityOptions

What of sign-in is the app's to choose; the rest is composed the same way in every app (`builder.AddLeveeHost(host => host.Identity(o => ...))`).

| Setting | Type | Default | What it does |
|---|---|---|---|
| `AccessTokenLifetime` | `TimeSpan` | `TimeSpan.FromMinutes(15)` | How long an access token is honored: a web refreshes it before then with its refresh token. |
| `RefreshTokenLifetime` | `TimeSpan` | `TimeSpan.FromDays(14)` | How long a refresh token lasts unused: how long a session outlives its last request. |
| `Issuer` | `Uri?` |  | The issuer tokens name, the provider's address under its mount (`https://example.com/auth/`). Left unset, it's the `Identity:Issuer` setting; with neither, the Host's own address, as each request reaches it. |
| `Paths` | `LeveeIdentityPaths` | `new()` | Where each of the provider's endpoints and pages is. |
| `Pages` | `LeveeIdentityPageComponents` | `new()` | The sign-in pages the app renders itself, each its own component (`o.Pages.Login<SignIn>()`); a page it doesn't name is Levee's plain one. |
| `Identity` | `Action<IdentityOptions>?` |  | Identity's own options: password rules, lockout's thresholds, what an account must confirm before signing in. |
| `SignIn` | `SignInMethods` | `new()` | How people sign in: each method the app supports, declared; what isn't declared has no page and stores nothing. |

## Levee.Assistant

### LeveeAssistantOptions

How a person's operations are made into tools. Every choice has a default that works unset.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Include` | `Func<OperationDescriptor, bool>?` |  | Narrows the tools, by an operation's metadata, say (`d.Get<T>()`). Unset, every operation the person is listed. |
| `Name` | `Func<OperationDescriptor, string>?` |  | A tool's name. Unset, its operation's with each dot an underscore (`notes.create` is `notes_create`), as MCP names it. |
| `Description` | `Func<OperationDescriptor, string>?` |  | What the model reads of a tool. Unset, its operation's summary, else its name. |
| `BoundInputs` | `IReadOnlyCollection<string>` | `[]` | Inputs the app fills rather than the model (a conversation's id), by their name on the wire: taken out of every tool's schema, whatever the model sends for them dropped, in any casing, and filled from the place's `With`. A tool taking one its place doesn't supply is refused as the tools are made. |
| `RequiresApproval` | `Func<OperationDescriptor, bool>?` |  | Which tools ask before they run: each it picks is an `ApprovalRequiredAIFunction`, and asking is the app's (its chat client hands it the call to approve). Unset, none: every call just runs, judged as the person. |
| `Render` | `Func<OperationDescriptor, JsonElement, object?>?` |  | A result as something other than its JSON (an `AIContent` the model should see), or null for the JSON. One that throws is logged, and the model told the call completed without seeing its result, never the JSON it would have hidden. |

## Levee.Client

### LeveeClientOptions

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Prefix` | `string` | `"/ops"` | Where the platform maps its operations (its `o.Paths.Operations`), beneath the client's `BaseAddress`, which names where the platform is mounted (`https://example.com/api/`). |
| `Retries` | `int` | `2` | How many times a transient failure (`Transient`) is tried again before it's answered. A write is retried under the idempotency key it was first sent with, so a retry after a lost response gets the first result. What one did outside the platform (`External`) is harmless to repeat, as it declares (`Idempotent`, LEVEE105). |
| `RetryDelay` | `TimeSpan` | `TimeSpan.FromMilliseconds(200)` | The wait before the first retry, doubled each time, unless the failure says when to come back. |
| `RetryWindow` | `TimeSpan` | `TimeSpan.FromSeconds(30)` | How long after its first send a call is still sent again. A write's key is the platform's for its `LeveeOptions.IdempotencyKeyLifetime` (24 hours, from just before its commit), so a window well inside that is what makes a retry find the first result rather than write again. |
| `IdempotencyKeys` | `bool` | `true` | Whether each write carries an idempotency key. Off for a client that sends as no one (what anyone may do), whose caller the platform can't tell apart from anyone else's, so it holds no key: its writes are sent once, never retried. A web (Levee.Web) whose visitors may sign in leaves it on: a signed-out visitor's write goes with no key, and once. |

## Levee.Http

### AuthorizationCodeOptions

How a provider's users' grants are exchanged, as the app's code decides it.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Authentication` | `TokenEndpointAuthentication` | `TokenEndpointAuthentication.Basic` | How the client authenticates at the token endpoint: HTTP Basic, which RFC 6749 has every server take, unless the vendor says otherwise. |
| `ExpirySkew` | `TimeSpan` | `TimeSpan.FromMinutes(1)` | How long before an access token ends it's refreshed, so none is sent as it runs out: a minute. One the vendor issued no refresh token for is sent until it ends, since nothing would be had in its place. |
| `Scope` | `string?` |  | The scope a consent asks for, written into the authorization request as the vendor spells it: space-separated (`files.read offline_access`), comma-separated where the vendor's are (`read,write`). None by default. |
| `Parameters` | `IDictionary<string, string>` | `new OrderedDictionary&lt;string, string>(StringComparer.Ordinal)` | The vendor's own parameters on each authorization request, in order: Google's `access_type=offline` and `prompt=consent` for a refresh token, Linear's `actor=app`. Never a name Levee writes (`response_type`, `client_id`, `redirect_uri`, `scope`, `state`, `code_challenge`, `code_challenge_method`). |
| `AttemptLifetime` | `TimeSpan` | `TimeSpan.FromMinutes(10)` | How long a begun consent waits for its callback before it ends: ten minutes, and a minute to an hour. |

### ClientCredentialsOptions

How a provider's OAuth 2.0 client-credentials tokens are asked for, as the app's code decides it: the scope, how the client authenticates at the token endpoint, and how long before a token expires it's had again.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Scope` | `string?` |  | The scope the token is asked for, space-separated, where the vendor takes one; none when unset. |
| `Authentication` | `TokenEndpointAuthentication` | `TokenEndpointAuthentication.Basic` | How the client authenticates at the token endpoint: HTTP Basic, which RFC 6749 has every server take, unless the vendor says otherwise. |
| `ExpirySkew` | `TimeSpan` | `TimeSpan.FromMinutes(1)` | How long before a token expires it's had again, so none is sent as it runs out: a minute, or half the token's lifetime when that's shorter. |
| `Connections` | `int` | `1000` | Where each connection is a client of its own (`AddLeveeConnectionClientCredentials`), how many connections' tokens this process keeps: past it, the least recently sent is let go, and had again when it's next sent. |

### ProviderOptions

A provider's timeouts and retries: how a deployment tunes its calls. What the vendor's contract says is its typed client's.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `TotalTimeout` | `TimeSpan` | `TimeSpan.FromSeconds(30)` | A call's whole time, every attempt and the waits between them included, to its answer's last byte. |
| `AttemptTimeout` | `TimeSpan` | `TimeSpan.FromSeconds(10)` | One attempt's time, to its answer's last byte. |
| `Retries` | `int` | `3` | How many times an action is sent again within its call after a transient failure that names no wait: every action, since each is harmless to repeat by what it does (`Acts`), a keyed one with its one key; a billed one (`Billed`) only after an attempt that failed before the wire. |
| `RetryDelay` | `TimeSpan` | `TimeSpan.FromSeconds(2)` | The wait before the first retry, doubled for each one after it, with jitter. |
| `MaxAnswerBytes` | `long` | `4 * 1024 * 1024` | The most of an answer's body Levee reads, from 1 KiB to 256 MiB: past it, the send is `ProviderUnexpectedResponse`, never read whole, never tried again. |
| `StreamIdleTimeout` | `TimeSpan` | `TimeSpan.FromSeconds(30)` | The longest a streamed answer goes, once its first bytes are read, with nothing reaching its reader: a vendor gone quiet, or a reader that let go. Past it, the stream is `ProviderUnavailable`. |
| `MaxStreamBytes` | `long` | `16 * 1024 * 1024` | The most of a streamed answer read, from 1 KiB to 1 GiB, in place of `MaxAnswerBytes`: past it, the stream is `ProviderUnexpectedResponse`. |
| `MaxRequestBytes` | `long` | `32 * 1024 * 1024` | The most of a document's body (`ProviderContent`) Levee sends, as written (a multipart's parts, headers and framing included), from 1 KiB to 256 MiB: it's kept whole, so every attempt sends the same bytes, never streamed. Past it, the send is `ProviderRequestTooLarge`, nothing recorded or sent. |
| `UnscopedKeys` | `bool` |  | Whether a keyed action's key goes to the vendor as the send id itself, as before 0.11.0, rather than made of it and its scope. For the deploy that upgrades alone: a send made before it and sent again after would otherwise carry a new key, a new act at the vendor. Set off once nothing sent under the send id can be sent again (docs/providers.md). |

## Levee.Mcp

### LeveeMcpOptions

How the catalog is projected as MCP tools.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Principal` | `Func<RequestContext<CallToolRequestParams>, ValueTask<Principal?>>?` |  | Who a call runs as, in-process (the request's user, a turn's agent), or null for no one. Required unless `Send` is set. It's who a `tools/list` is for too, asked with that request and no `Params`, and listed as `GET /ops` lists them: what the access policy and the admissions list (`ListsAsync`), within their credential's access words. |
| `Include` | `Func<OperationDescriptor, bool>?` |  | Narrows the tools further, by an operation's metadata, say. |
| `BoundInputs` | `IReadOnlyCollection<string>` | `[]` | Inputs the server supplies rather than the model (a turn's id), by their name on the wire: taken out of every tool's schema, and filled from `Bind` on each call, over anything the model sent. |
| `Bind` | `Func<RequestContext<CallToolRequestParams>, OperationDescriptor, ValueTask<IReadOnlyDictionary<string, JsonElement>>>?` |  | The values of `BoundInputs` for a call: asynchronous, so it can look them up itself rather than rely on `Principal` having run first. |
| `Render` | `Func<OperationDescriptor, JsonElement, IList<ContentBlock>?>?` |  | A result as content other than its JSON (an image the model should see), or null for the JSON. |
| `Send` | `Func<RequestContext<CallToolRequestParams>, string, JsonElement, CancellationToken, Task<Result<JsonElement>>>?` |  | How a call is sent when this process has no dispatcher: to the app over the wire (its `/ops`), for an MCP server that runs beside the client. The default sends in-process through the `Dispatcher`'s client path. Such a server projects no operation a module of Levee's own contributes for staff alone: those are the Host's own MCP server's, in-process, where the staff it serves are judged. |
| `List` | `Func<RequestContext<CallToolRequestParams>, CancellationToken, Task<Result<JsonElement>>>?` |  | How a `tools/list` asks the app what its caller is shown, required with `Send`: the app's `GET /ops` answer, over the same wire, for the same request a call's `Send` is handed (with no `Params`). The tools it doesn't name are left out; its failure fails the listing. |
| `Catalog` | `OperationCatalog?` |  | The catalog to project, when the process has none of its own (a remote server: a Contracts project's `LeveeCatalog`). |

## Levee.Testing

### LeveePostgresOptions

What `StartAsync` sets up, beyond Levee's own schema and grants.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Image` | `string` | `LeveeDevPostgresImage` | The image: the one `dotnet levee dev` runs, the app's `<LeveeDevPostgresImage>` as its Test project evaluates it (an extension's, `pgvector/pgvector:pg17`), else `postgres:17-alpine`. Postgres 16 or later. |
| `Role` | `string` | `"app"` | The role the app connects as: no superuser, no bypassing row-level security, owning nothing. |
| `Database` | `string` | `"postgres"` | The database, by the name the app's own owner SQL uses for it (`grant connect on database app`). |
| `Shared` | `bool` |  | Whether the database is one of its own, named by Levee.Testing, on a server the run's other shared starts of the same `Image` share, rather than on a container of the fixture's own: a container started once, not once a fixture. Roles are the server's, so what a start does to one (made, granted a role, its settings, and Levee's grants taking back what it held on any database but connecting) every database on that server sees: a fixture whose roles must be its own leaves it off. The database is made from `template1`, so an image that installs what the app needs only into its own database (`POSTGRES_DB`) leaves it off too. Owner SQL names the database as `current_database()`, and `Database` is left as it is. |
| `LeveeSchema` | `bool` | `true` | Whether Levee's schema is run before `Migrate`, as `dotnet levee db schema` prints it. Off when the app's own migrations add it (`migrationBuilder.AddLeveeSchema()`), as they do in production; on, they still may, since it's made again harmlessly. |
| `Jobs` | `bool` |  | For an app that registers `AddLeveeOxbow`: Oxbow's tables unless `JobsSchema` is off, and the grants `dotnet levee db grants <role> --jobs-role <jobs_role>` prints: the app's role enqueues, and `JobsRole`, a login of its own (`Jobs`), works the queue. |
| `JobsRole` | `string` | `"jobs"` | With `Jobs`, the role Oxbow's worker connects as: no superuser, owning nothing, reaching none of the app's tables. |
| `JobsSchema` | `bool` | `true` | With `Jobs`, whether Oxbow's tables are run before `Migrate`, as `dotnet levee db schema --jobs` prints them. Off when the app's own migrations or Tool install them, whichever installs Levee's. |
| `Schema` | `string` | `"public"` | The schema Levee's objects are in, as production has them (`LeveeSchema.Create(schema)`): its grants follow. |
| `Migrate` | `Func<string, CancellationToken, Task>?` |  | The app's schema, run as the owner after Levee's: its migrations (`Database.MigrateAsync`), given the owner's connection string. |
| `Sql` | `string?` |  | SQL the owner runs after `Migrate`: each table's isolation policy, seed rows. |
| `Modules` | `IReadOnlyList<LeveeModule>` | `[]` | The modules of Levee's own the app composes (`LeveeComposition.Modules`), installed after `Sql` and before the grants, as the owner's deploy step installs them (`LeveeSchema.Modules`). |
| `CredentialLeads` | `CredentialLeads?` |  | The app's credential leads, the declaration its Host composes with (`o.CredentialLeads(...)`), written after `Modules` installs API access (`Levee.ApiAccess`) and before the grants, as the owner's Tool writes them. Null writes none: a Host that declares none composes no API access. |
| `Grants` | `string?` |  | SQL the owner runs after Levee's grants: another package's (Oxbow's), or the app's own narrowing. |
| `DrainRole` | `string?` |  | A drain's role granted by hand (`LeveeSchema.DrainGrants`), for a drain kept on a connection string of its own: its connection string is `Drain` and its login (`Postgres:Logins:drain`) is in `Settings`. Made with the other roles before `Migrate`, so a migration may name it; granted after Levee's grants. Unset, there is none: a drain the app declares is made and granted from `Plan`, never from the modules it composes. Ignored with `Plan`. |
| `Plan` | `LeveeOwnerPlan?` |  | What the app's owner grants, read from the registration its Hosts compose with (`LeveeOwnerPlan.Of(services)` after the Composition's `services.Add<YourApp>(configuration, environment)`): each drain's login made a role of that name and granted as the Tool grants it (`LeveeSchema.Drains`), in place of `DrainRole`'s, its login in `Settings`; none where the app declares no drain. |

## Levee.Web

### LeveeSignInOptions

What of a web's sign-in is the app's to choose; the rest is composed by `AddLeveeSignIn`.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Recheck` | `TimeSpan` | `TimeSpan.FromMinutes(5)` | How often a session's access token is refreshed, however long the provider lets it live: the longest a session goes on after the provider ended it (a sign-out elsewhere, a revoked session). A token is refreshed sooner once it's near its expiry: the last quarter of its lifetime, at most its last minute. A live page's stream pushes with its opening token no longer than this either: it ends, to be opened again by a request that refreshes. |
| `SessionLifetime` | `TimeSpan` | `TimeSpan.FromDays(14)` | How long the session lasts at most: its refresh token's lifetime at the provider ends it sooner. |
| `ProviderRevokesRotatedTokens` | `bool` |  | Over a session store of the web's own (a provider other than Levee.Identity), required: the app's word that its provider, asked to revoke a refresh token at its revocation endpoint, ends every refresh token rotated from it too (OAuth 2.0's refresh token family, RFC 9700 §4.14.2), or never rotates one. A rotation whose answer a replica received and lost before the store kept it (the replica stopped) is ended only so: another replica revokes the token it replaced. A web over Levee.Identity needs none; its store's own write ends a sign-in. |

### LeveeWebOptions

A web's settings. Its `Pages` are the app's to name; every other has the conventional default, a path a plain one of the web's, which a web sets only to move away from it.

| Setting | Type | Default | What it does |
|---|---|---|---|
| `Paths` | `LeveeWebPaths` | `new()` | Where the web answers what Levee.Web maps for it: plain paths of the web's, each the app's to move. |
| `Pages` | `LeveeWebPages` | `new()` | The pages a person reads that Levee.Web answers with, each the app's own component: none has a default. |
| `Ui` | `string` | `"ui"` | The web's Vite project, relative to its content root. |
| `RunVite` | `bool` | `true` | Whether the host runs the web's Vite in Development. Off, it proxies a Vite you run yourself on `VitePort`. |
| `VitePort` | `int` |  | The port Vite's dev server listens on, which the host proxies; 0 picks a free one as the host starts. |
| `ViteStartTimeout` | `TimeSpan` | `TimeSpan.FromSeconds(90)` | How long the host waits for Vite to listen, a first install included, before it refuses to start. |
| `LiveKeepAlive` | `TimeSpan` | `TimeSpan.FromSeconds(15)` | How often an idle live page's stream sends something, so a proxy doesn't close it. |
| `LiveRetry` | `TimeSpan` | `TimeSpan.FromSeconds(2)` | How long a browser waits to open a live page's stream again after it ended for a reason that may pass. |
| `LiveCoalesce` | `TimeSpan` | `TimeSpan.FromMilliseconds(20)` | How long a live page's stream waits after a change for others that come with it (a burst of writes), so the page is sent one push or one signal for them all. |
| `LiveRecheck` | `TimeSpan` | `TimeSpan.FromSeconds(30)` | How often a live page's stream asks the browser who's signed in there now, as the platform rechecks the stream's own caller (`LeveeOptions.SubscriptionRecheck`): signed out, or signed in as someone else, the stream ends and the page loads again as whoever is. A browser that doesn't answer before the next has its stream ended, to open again as it is. It asks who, and never replaces the stream's token: the token a push is rendered with is held to `LeveeSignInOptions.Recheck`, whatever an answer here says. |
| `ViewTransitions` | `bool` | `true` | Whether a swap (a morph, a boosted navigation) and a navigation between pages animate as a view transition, where the browser has them and the reader hasn't asked for less motion. Off, every page and swap changes at once. |
| `Prefetch` | `Prefetch` | `Prefetch.Moderate` | How early the browser fetches the page a same-origin link goes to, before it's followed (Speculation Rules). Never a link marked `data-no-prefetch` (or inside one), nor one htmx sends or boosts. |
