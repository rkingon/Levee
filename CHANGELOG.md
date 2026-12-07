# Changelog

## 0.9.1 (2026-12-07)

Two callers that couldn't reach a Levee app now can. A third party a member consents to (Claude's and ChatGPT's MCP connectors, any MCP client) connects through `Levee.Identity`: discovered from the resource's 401, its client id a metadata document fetched through the same checks as a tenant's endpoint, a consent page that grants access words no wider than the member holds, a `Caller.Delegate` whose token is bound to its one resource and named in the audit, and consents the member lists and revokes. A native app's guest builds before anyone signs in: a guest grant at the token endpoint, held per address or per attested device, carried into the system browser's sign-in by a single-use proof so the member keeps what the guest made. Both are opt-in; an app that turns neither on pays for neither. Around them, what a trial of both found: `dotnet levee dev` honours the launch profile's https URLs, a third-party client's loopback redirect may change its port, and a compiled example opens an MCP server to connectors.

**Upgrading:**

- **Third-party clients are opt-in:** an app that doesn't call `o.ThirdPartyClients()` changes nothing. One that does deploys
  this release to every replica of its identity provider first, then turns them on, so no replica issues a person's token
  to a client a newer one made.
- **A Host that takes third-party clients starts only with a `[SignedIn(Caller.Delegate)]` record** where it marks its
  others; without one, every delegate's call was refused.
- **The audit has a `client` column**, made by the Tool's next run of Levee's schema: null for every record but a
  delegate's.

### Levee
- **`[SignedIn(Caller.Delegate)]` and `IDelegatePrincipal`:** a third-party client acting for a member, held to the
  partition and the access words they consented to; the audit names the client beside the member
  ([Sign-in](docs/sign-in.md#third-party-clients)).
- **`IConsents`:** a person's consents, listed and revoked by their own unscoped operations.

### Levee.EntityFrameworkCore
- **`LeveeAuditRecord.Client`:** the third-party client a delegate's write was made through.

### Levee.Identity
- **A native app's client, `LeveeIdentitySetup.NativeClientAsync(owner, id, displayName, redirect, guests, ct)`:** a public client signing a person in through the system browser by the authorization code flow with PKCE, sent back to a claimed `https` link or a private-use scheme the app owns (RFC 8252); any other redirect is refused as it's registered ([guide](docs/sign-in.md#a-native-app)).
- **A native app's guest:** with `guests: true` and `Guests(...)` declared, the app starts the same guest a web does at the token endpoint, no browser (`grant_type=urn:levee:params:oauth:grant-type:guest`), and carries it into its sign-in with a proof it mints by the guest's token (`POST connect/guest/proof`: once, five minutes, its client and session) and opens after the `#` of `/Identity/Account/GuestHandoff`, where the sign-in promotes or merges it as a web's guest is ([decision](docs/decisions/a-guest-in-a-native-app.md)).
- **`IGuestAttestation` and `GuestsPerDevicePerHour`:** a guest grant is counted per client address, or, where the app's attestation vouches for a device, per device (its key kept as a keyed HMAC); refused starts none, and past either count the grant answers 429.
- **A web's guest (`levee_guest`) is a confidential client's alone:** a public client asking it at the authorization endpoint is sent to sign in, never started as a guest.
- **Third-party clients a member consents to:** `o.ThirdPartyClients()` and `.LeveeResource(name, access)` on an endpoint
  (an MCP server), per the MCP authorization specification: protected-resource metadata and a 401 naming it, discovery
  from the issuer alone, client metadata documents fetched through a tenant's endpoint's checks, dynamic registration
  opt-in, a consent page and a connected-apps page, and a token bound to its one resource
  ([Sign-in](docs/sign-in.md#third-party-clients)). An MCP tool a delegate wasn't consented to answers 403
  `insufficient_scope`, naming the word.
- **A loopback redirect matches on any port** (`http://127.0.0.1` and `http://[::1]`, as RFC 8252 has it, and
  `http://localhost`, which it discourages), so a local client listening on a new port each run connects; every other
  redirect is held exactly.
- **`t.PartitionNames(partition => new <YourNamePartition>(partition))`:** the consent page and Connected apps name a
  member's partitions by the app's own read, sent in each, the key where it names none.
- **`ThirdPartyClients(..., localhost: builder.Environment.IsDevelopment())`:** a client's metadata document served from
  this machine, in Development alone with the provider on loopback; the loopback refusal's Fix names it.
- **A sign-in code the hourly cap refused is logged at Warning**, naming the cap and never the address; the Code page
  states the cap to everyone, and still answers alike whether this address reached it.

### Levee.Cli
- **`dotnet levee dev` listens where the Host's launch profile says, https included**, the `Project` profile `dotnet
  watch` runs, every port of it kept from the app's Postgres; a port it picks is said as it's picked
  ([cli](docs/reference/cli.md)).
- **`dotnet levee dev` names its database** beside its server and roles, and says each project as its first build finishes
  it.
- **`dotnet levee generate operation` refuses a name the scaffold's build refuses** (CA1716: `me.who` would write a
  namespace `Me`), and writes nothing.
- **The scaffold's MCP server runs each call as its request's caller**, through the same `Authentication.Principal(user)`
  as `/ops`, where it ran every call as anonymous.
- **The scaffold logs EF's commands at Warning**, so a Host's log isn't its sweeps' SQL.
- **The scaffold's `AGENTS.md` and the brief point at `docs/Examples`**, never Levee's own test fixtures.

### Levee.Analyzers
- **LEVEE044 knows the delegate's shape:** `(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) :
  Principal(Subject), IDelegatePrincipal`, each of its credential's values the positional parameter's own.

### Docs
- **[Sign-in](docs/sign-in.md#a-native-app): a native app**, its client, its guest, the proof that carries it into the sign-in, and the attestation hook.
- **[Third-party clients](docs/sign-in.md#third-party-clients)**, and why an MCP server apart from the identity provider is
  held: an MCP server over HTTP as each request's caller, the delegate's record (`ConnectedApp`), `IConsents`' operations
  and a partition's name, compiled; developing a connector over https; and why a delegate reaches no sub-scope yet.
- **[From the scaffold](docs/sign-in.md#from-the-scaffold):** moving a scaffolded app to Levee.Identity, step by step,
  each building; `levee new --sign-in` is held for 0.10.0.

### Repository
- **A release publishes when it merges:** Publish runs KeyBump's actions on every push to main and publishes each
  release `CHANGELOG.md` has that no tag does, then tags it and makes its GitHub release; it no longer waits for a tag
  pushed by hand. See [RELEASING.md](RELEASING.md).

## 0.9.0 (2026-12-07)

What every app still wrote by hand is Levee's. A tenant brings its own endpoint, and Levee holds where the call may go and what it carries: the URL a value on the connection, its credential bound to its origin, no private destination, each send signed by the tenant's secret. A vendor action with no idempotency key is done once, an effect outside `Levee.Http` leaves a marker before it acts, a paid public read is kept for every tenant, an answer is read only so far, a vendor with no webhook is polled into the same inbox, and every send is metered as a product event. An operation declares its quota, a recompute is held to the inputs it read, a table can be the platform's alone, and a write past the unit of work (raw SQL, `ExecuteUpdate`) is held to its aggregate's version by the database. Sign-in links an external login to the account that exists, brings a guest back on another browser, and a founding sees everything written. A process records how it gave up, nullability holds at every depth, a member carries its unit, and events drain into S3 (`Levee.S3`). Upgrading takes one owner migration, `UpgradeLeveeSchema()` then `HoldAggregates<TContext>()`, before a Host starts.

**Upgrading:**

- **A null inside a list, a map's value or a generic record's member is refused where the contract says it isn't
  nullable:** `List<string>` takes no `[null]` now, as `List<string?>` does; a caller sending one is answered
  `invalid_input` naming where (`$.lines[2]`), and a handler answering one fails `internal`. `dotnet levee diff` names
  each such place (`input.lines[] no longer takes null`); declare it nullable where a null is meant, then write the
  catalog again ([decision](docs/decisions/nullability-inside-result-collections.md)).
- **Every aggregate's tables are held by Levee's triggers, and a Host doesn't start until they are:** add one migration, run
  by the owner, after the ones that create your aggregates' tables, and call it again in each later migration that adds a
  root, a child table, or renames one of their columns:
  `migrationBuilder.UpgradeLeveeSchema(); migrationBuilder.HoldAggregates<YourDbContext>();` (the context is built from its
  `DbContextOptions<YourDbContext>` constructor; for any other, `migrationBuilder.Sql(LeveeSchema.HoldAggregates(model))`).
  Run Levee's grants again after it ([Aggregates](docs/aggregates.md#database-guarantees)).
- **A raw write of a child row now moves its root's version:** one committed after an operation loaded the aggregate and
  before its save is `store.stale` where it was `internal`, and one in the same operation, before a save of that root, makes
  that save stale. Write an aggregate through its root or past the unit of work, and past it last.
- **A versioned operation that writes another aggregate's root past the unit of work** (raw SQL, `ExecuteUpdate`), or
  inserts one, is refused `internal`; one that writes its own root set-based is held to the version its caller saw.
- **A `Conflicts` create keyed by `context.NewId()` with nothing unique to refuse its repeat now fails `internal` as it
  commits:** take the id from the input, declare a unique natural key (`HasIndex(...).IsUnique()`), or declare it
  `Idempotent` ([its decision](docs/decisions/conflicts-on-a-create-whose-id-levee-picks.md)).
- **An invitation's email is sent as the platform, `InvitationSender.Subject` (`levee.invitations`):** grant the delivery
  operation's access to it, `("<your-access>", { Subject: InvitationSender.Subject, Kind: SubjectKind.System }) => null`,
  which matches it as it's enqueued and as its job runs; until then an invitation is refused. `InvitationDelivery` gains
  `InvitedBy`. Deliveries already queued run as their inviter: keep the old grant, and give the operation's new member a
  default (`string? InvitedBy = null`), until they've drained; deploy every node before the old grant goes, since a node
  from before can't run a delivery enqueued as the platform.
- **Run `UpgradeLeveeSchema` and the grants:** a founding reads the audit by partition through a new index on it, built
  as the upgrade runs (on a large audit, a while), and probes every isolated table for the partition's rows. Index a
  table's scope column if it isn't, or a founding reads it whole.
- **Run the Tool's `LeveeIdentitySetup.MigrateAsync`:** sign-in's store keeps registrations waiting on their code and
  guests' links. An unconfirmed account from before is kept.
- **A Host route sending an operation whose input carries a `[Secret]` as a principal it makes there fails the build
  (LEVEE045):** make the link's principal where the app authenticates, from the token, and send as it; a sign-in that
  establishes its caller says so, `[Operation(..., SignsIn = true)]`.
- **A sealed credential on an entity that gains a `TenantEndpoint` no longer opens:** every sealed credential on a row with an endpoint is held to its origin, and one sealed before the row had an endpoint wasn't. Its send answers `provider.credential_unreadable`; have the tenant supply it again, which seals it held to the endpoint. A vendor's key the tenant brings belongs on a connection of its own, with no endpoint.
- **Run `UpgradeLeveeSchema` and the grants again:** a Host whose jobs or processes declare a discard doesn't start until the installation can mark a job whose run handed an unbilled send that changes a vendor to the wire, and a Host with an inbound source until its inbox counts a later copy that took a rejected delivery's place.
- **`quota.exceeded` answers HTTP 429**, where it answered 503: still `Unavailable`, transient, with `Retry-After`. A `Levee.Client` from before reads it as `platform.unreachable`, its wait kept.
- **A Host with a vendor's wire faked (`AddLeveeVendorWire`) polls nothing on its schedule:** a test that relied on a background poll drives it (`wire.PollAsync(source, connection, ct)`), or its fixture says `PollsInBackground()` as it composes.
- **`MayHaveReached` is true after an unbilled keyed or idempotent send the run handed over**, a 4xx answer included: a discard that read `false` there now reads `true`.
- **Run `UpgradeLeveeSchema`:** a billed send's writers stop counting in a read's generation, so a tenant's `[Cached]` read that bills a vendor is answered again and drops none of the tenant's other kept reads. Until the owner upgrades, each send still drops the tenant's kept reads, as before; the writers an earlier release calls keep working through a rolling deploy.
- **What's kept for a `[Cached]` read is a result and the billed sends its fill made:** every key carries the format, so what an earlier release kept is never answered and the first call after a deploy runs its handler.
- **A delivery's hook, and each item of a stream a delivery's handler opens, send only as the delivery's caller:** a send there as anyone else (a Composition service the hook calls that dispatches as its own) is refused before it runs, a bug thrown as a handler's is. Send it through the hook's `InboundSender`, or a handler's or a stream's `context.Principal`.
- **The once markers need this release's schema and grants:** run `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`) and the runtime role's grants (`dotnet levee db grants`) before a Host that declares an `Acts.Once` action starts, or one that calls `IExternalEffects` serves; a Host doesn't start while the runtime role may write `levee_once` past its writers.
- **A read handed to `SendAsync` that only throws (`_ => throw ...`) names its parameter's type**, `(ProviderReply _) => throw ...`: it would bind to the overload with a landed read as well.
- **A source's hook is `IInboundHook<TRecord>`, which `IInboundSource<TRecord>` extends:** `DeliverAsync` moved there, so a source compiles as it did; code that names `IInboundSource<TRecord>.DeliverAsync` explicitly names `IInboundHook<TRecord>.DeliverAsync`. A source polled needs the owner's schema upgrade (`LeveeSchema.Upgrade`) and the runtime role's grants again; a Host with a polled source over an inbox from before 0.9.0 doesn't start.
- **A keyed send's send id is marked where it's carried, and the build refuses one made on the way (LEVEE130, LEVEE023):** mark the send id's parameter `[SendId]` on the port's method, the keyed action and any method between (`Task<Result<Unit>> ChargeAsync(Guid subscription, [SendId] string sendId, CancellationToken ct)`). An adapter passes on the parameter its port's method marks as handed, and a handler passes a member of its operation (`operation.SendId`): a key built in the handler that sends (`$"invitation:{operation.Invitation}"`) moves to where the send is decided, into the operation's input (for an operation Levee sends, the lambda that makes it in the app's composition).

### Levee
- **Nullability at every depth:** the contract wire, its schemas and the catalog hold a list's items, a map's values and
  a generic record's members to the contract's annotations, as they held a member and a result
  ([Clients](docs/clients.md#whats-in-it)).
- **A retried write's self-committing child is sent once:** a keyed write that rolled back and is retried is answered
  what each write its handler sent committed on its own, matched by its place among the parent's sends of that operation
  ([A record that outlives its operation's rollback](docs/operations.md#a-record-that-outlives-its-operations-rollback)).
- **A member's unit:** `[property: Unit("USD")]` on a contract record's numeric member, published with the catalog
  (`"unit": "USD"`) so a warehouse reads the value by it ([In the catalog](docs/events.md#in-the-catalog)).
- **`[Quota(name, By, Limit, WindowSeconds)]`:** an operation's calls counted by subject or scope in fixed windows, a
  write's in its own transaction (a rollback gives the call back, a key's repeat isn't counted), a read's apart (refused
  when it can't be counted, unless `WhenUncounted = Uncounted.Allow`); past the limit, `quota.exceeded` with the time until the
  window ends ([Operations](docs/operations.md#a-quota)).
- **`IReadVersionedOperation<TId>.ReadInputs`:** a write held to the fingerprint of the inputs it read, refused
  `store.stale` only when they moved, not over every write of the root ([A value derived from an aggregate](docs/derived.md#its-inputs)).
- **A flush from a `DetectedAllChanges` handler is refused** as one inside the save is.
- **`[Operation(..., SignsIn = true)]`:** the operation that establishes who its caller is, the one a Host may send a
  credential to as a principal it makes ([LEVEE045](docs/rules.md#levee045-a-links-token-is-turned-into-a-principal-where-the-app-authenticates-never-checked-by-a-handler)).
- **An invitation's email whatever becomes of its inviter:** enqueued with the invitation and run as the platform
  (`InvitationSender.Subject`), the inviter named in its input (`InvitationDelivery.InvitedBy`)
  ([security](docs/security.md#an-invitation-by-address)).
- **`TenantEndpoint`:** where a tenant has the platform send, a value on the app's connection aggregate; `TenantEndpoint.Of(url)` judges its syntax (https, no user info or fragment, no private IP literal), `provider.endpoint_refused` otherwise. Its origin is kept in the clear, its path and query sealed on its row ([guide](docs/connections.md#a-tenants-endpoint)).
- **`provider.endpoint_refused` and `provider.destination_refused`:** a URL that can't be a tenant's endpoint, and an endpoint that resolved, as it connected, to an address a tenant may not reach.
- **A delivery whose record didn't read is logged at `Warning`** (its source, event id and what didn't read, never a value), and a later copy of the same event (the vendor's retry, a poll's) takes its place and is processed afresh; `InboundDeliveryView.Reopened` counts them. The record's naming is the source's `o.Naming` ([guide](docs/inbound.md#how-a-delivery-ends), [decision](docs/decisions/a-later-copy-of-a-delivery-that-didnt-read.md)).
- **`JobDiscarded.MayHaveReached` counts unbilled sends that change a vendor** (`Acts.ByKey`, `Acts.Idempotently`, through a provider or a tenant's endpoint), marked on the job as each is handed to the wire ([guide](docs/jobs.md#a-job-that-ends-unfinished), [decision](docs/decisions/unbilled-sends-in-may-have-reached.md)).
- **`quota.exceeded` answers 429**, read back at 429 or 503 ([decision](docs/decisions/quota-exceeded-answers-429.md)).
- **`[Cached(Shared = true, AcrossScopes = true)]`:** on an `Unscoped` read of what no tenant owns (a market rate, a public search), one result for every caller in every scope, kept its seconds whatever commits. A tenant's credential sent under it (an `Authorization` or `Cookie` header set by hand included) is refused before anything leaves, a stream is neither opened nor read under it, and a kept read it sends is neither answered from the cache nor kept ([guide](docs/caching.md#kept-for-every-tenant), [decision](docs/decisions/a-paid-public-read-kept-for-everyone.md)).
- **`ProductEvent.Provider` (`ProductEventProvider`), kind `provider.attempt`:** each attempt of a provider's send as an observed product event, under the call whose handler made it; and each billed send a kept read saved a call, `outcome: saved`, `saved_from` its id ([guide](docs/events.md#a-vendors-sends), [decision](docs/decisions/a-providers-sends-metered.md)).
- **A delivery's caller held through its hook and its streams:** what `DeliverAsync` sends outside any handler, and what a stream's items send, as another principal, in the same scope or not, is refused; one as the caller is held to the delivery's binding ([decision](docs/decisions/a-deliverys-caller-through-its-hook-and-its-streams.md)).
- **`IExternalEffects.OnceAsync(effect, key, act, landed, ct)`:** an effect outside `Levee.Http` done once per key from an External operation's handler, its marker committed before it acts; a run that may have acted reads `landed` (`Landing.Of`, `Landing<T>.Absent`, `Landing<T>.Unknown`) and acts again only on absent, else answers `effect.may_have_acted` ([decision](docs/decisions/interrupted-run-of-an-external-operation.md)).
- **`IExternalEffects.PendingAsync` and `SettleAsync(marker, landed, ct)`:** the platform's operator lists the pending markers and settles one, in a platform write.
- **`effect.in_flight` and `effect.may_have_acted`:** another run holds the effect's key; it may have acted and nothing says whether.
- **A job's discard is told an effect done once may have acted** (`JobDiscarded.MayHaveReached`): its marker landed, or pending once handed over.
- **A vendor polled into the inbox:** `o.PolledBy<TPoll>(every)` beside `ConnectFrom`, or `o.PollFrom<TRoot>(where)` for a vendor with no webhook (its source an `IInboundHook<TRecord>` alone); `IInboundPoll<TRecord>.PollAsync(poll, ct)` reads the connection's events since `poll.Cursor` with `poll.ReadAsync(read)`, as the connection, and answers an `InboundPage<TRecord>` of `InboundPolled<TRecord>(eventId, record)` and the next cursor. Each event is kept under its webhook's key, so what both bring is one delivery ([guide](docs/inbound.md#polled), [decision](docs/decisions/a-vendor-polled-into-the-inbox.md)).
- **Refused as a source is registered:** a poll from `Connect` or of an `IdentifyByBody` source, a poll of another record, one every less than a second, a `PollFrom` with no poll, a hook alone that takes webhooks, and a connection named twice; `MapLeveeWebhook` refuses a source that takes no webhook, and a poll's read that writes is refused.
- **`[SendId]`:** marks a parameter as a send id, made once by the operation that decides to send and carried as made to the action that keys on it ([LEVEE130](docs/rules.md#levee130-a-send-id-is-made-where-the-send-is-decided), [decision](docs/decisions/key-made-where-its-sent.md)).

### Levee.EntityFrameworkCore
- **`HasInputs(name, ...).WithParts(...)` and `InputsOfAsync(root, name, ct)`:** a root's inputs named in the model, and
  their fingerprint taken where the root is read ([its decision](docs/decisions/a-recompute-held-to-the-inputs-it-read.md)).
- **`EnablePlatformOnly(table)` (`LeveeSchema.PlatformOnly`):** a table only platform operations
  read and write, granted and taken by the start check as Levee's other isolations
  ([its decision](docs/decisions/a-table-only-the-platform-reaches.md)).
- **`HoldAggregates<TContext>()` (`LeveeSchema.HoldAggregates(model)`):** each root's table and child table held by
  triggers: a raw child write moves its root's version, and a versioned operation is held to one aggregate and its caller's
  version whatever writes it ([one aggregate per transaction](docs/decisions/one-aggregate-per-transaction-in-the-database.md),
  [raw SQL against a child table](docs/decisions/raw-sql-against-a-child-table.md),
  [set-based writes](docs/decisions/set-based-writes-held-to-a-version.md)).
- **Each save runs in a savepoint of Levee's own,** so the history names an update whatever EF's `AutoSavepointsEnabled`
  ([its decision](docs/decisions/history-without-automatic-savepoints.md)).
- **`levee_quota` and `levee_quota_take`** in Levee's schema (`UpgradeLeveeSchema`), granted by `Grants`, swept with expired
  keys.
- **A founding that sees everything written:** `scope.taken` also where the audit names the partition (from before writes
  were counted too), or any isolated table holds a row of it (a platform's write, a backfill's, raw SQL's), read as the
  platform for that check alone ([security](docs/security.md#a-tenant-founded-by-a-person)).
- **A `TenantEndpoint` column:** `text`, its origin and its sealed path, mapped by `AddLeveeConventions()`; every sealed credential on its row is sealed held to its origin, so a changed endpoint, by the app or by hand, leaves them unopenable. An entity keeps one endpoint at most.
- **`levee_job_reached` and `levee_job_end_reach`:** the mark, committed beside the run as a billed send's record is, held to its attempt and caller; swept once the job's row is gone. **`levee_inbound.reopened`.**
- **The `HoldAggregates` start check's fix** says the migration that creates the tables, after them, will do.
- **A billed send counts in no read's generation:** `levee_billed_send_begin` and `levee_billed_send_end` no longer move the partition's generation; a read of `IBilledSends` keeps nothing, nor does any read it's part of; a partition with one is still taken to a founding, which reads the sends themselves.
- **`levee_once`:** the markers, written through Levee's writers beside the operation, read by the runtime role held to its scope, swept 30 days after they end with the expired keys, once their job's end is recorded; a partition with one is taken to a founding.
- **`levee_inbound_cursor`:** each polled connection's cursor and lease, by source and owner's namespace, reached through Levee's functions alone; a delivery records the way it came in (`via`, `webhook` or `poll`). A poll's page is kept, and its cursor advanced, in one transaction that holds the root for share, or none of it is.

### Levee.Oxbow
- **A process that gives up, recorded:** `IDiscardedAs<TDiscard>` on a process's input sends its discard once as the process
  ends unfinished (its attempts spent, its caller no longer restored), its success recorded as its run returns, and its
  billed sends named by its job so the end says whether one may have reached its vendor ([Jobs](docs/jobs.md#a-job-that-ends-unfinished)).
- **A request host's observations drained:** a Host that works no queue (`AddLeveeOxbow(jobs: null)`) registers its
  drains, schedules none of their jobs, and sends the reads, refusals and streams it observes on each drain's own role
  ([Drains](docs/events.md#drains)).
- **A job of Levee's own enqueued as the platform:** the invitation's delivery, held to the queue's insert policy as the
  platform for its insert alone.
- **Polls held in a test's Host:** no fan-out scheduled, and none queued run, while a faked wire holds them.
- **A fan-out per polled source** (`levee_inbound_poll:<source>`, every `every`, on the source's queue), enqueueing one connection's poll at a time.

### Levee.S3
- **`S3EventDrain(s3, bucket, prefix)`, a new package:** a product-event drain into S3, or a store that speaks its API
  (R2, MinIO, through the client's `ServiceURL` and `ForcePathStyle`): each batch one JSON Lines object at
  `{prefix}{source}/{EventBatch.Id}.jsonl`, its lines as `JsonLinesEventDrain` writes them, so a retry overwrites it, and
  a PUT that fails throws, so the batch is delivered again ([Events](docs/events.md#you-write)).

### Levee.Identity
- **An external login linked to an account that exists:** a login no account holds asks whether the person is new or has
  an account; having one, they sign into it and confirm adding the login, never added silently. The Logins page adds one
  within ten minutes of a sign-in and removes one, never the last way in that still works ([sign-in](docs/sign-in.md#an-external-login-added-to-an-account)).
- **An abandoned registration removed:** a password's registration whose code never came is removed by the sweep an hour
  on; an account unconfirmed by design is kept ([sign-in](docs/sign-in.md#the-providers-sweep)).
- **A guest beyond one browser:** a link the guest keeps brings another browser, or a cleared one, back to it, its key
  after a `#` that no server sees ([sign-in](docs/sign-in.md#guests)). A credential a lost or abandoned attempt attached to a
  guest ends when it becomes a person by another; a guest manages no passkeys or logins.
- **Sign-in's stores log the SQL they run at `Debug`**, so the provider's sweep stays out of a Host's Information log.

### Levee.Web
- **`/_levee/guest/link?returnUrl=` (`LeveeSignIn.GuestLinkPath`):** a guest's way back, made on the provider's page; a
  return comes back through `/_levee/guest?resume=1`, which takes that guest and never starts another ([webs](docs/web.md#signing-in)).

### Levee.Http
- **`AddLeveeEndpointProvider<TClient>(options, localhost)`:** a typed client that sends only to tenants' endpoints (`ProviderRequest.Post(endpoint, body)`, `Get`, `Put`, `Patch`, `Delete`), each connection made to an address judged as it's made (no loopback, private, link-local, CGNAT, metadata, multicast, reserved, or IPv6 form of IPv4), through Levee's own transport: no redirect, proxy, cookie, client certificate, HTTP/3, handler of the app's or default header. `localhost: true` is Development's alone, refused at start anywhere else. Its actions aren't billed (`Billed = true` is refused as it's registered): a tenant's endpoint isn't a vendor the platform pays.
- **`ProviderCredential.Signed(slots, s => s.Secret)`:** a send signed as Standard Webhooks sign one, under every live slot of a rotation, per attempt at the wire; a write's `webhook-id` is its `Acts.ByKey` key, a read's minted for the call.
- **The job's mark is committed at the transport's edge**, last before the hand-off; one that can't be kept sends nothing (`store.unavailable`).
- **Every attempt metered:** a provider's, a tenant's endpoint's and a client-credentials token endpoint's, through the app's drains where it registers one: its provider, action, connection, an endpoint's origin, attempt, outcome, duration and call id. Nothing is written per send, and nothing is built without a drain.
- **`Acts.Once`:** an action the vendor holds to no key, held to one send per key by Levee's marker, sent `SendAsync(request.WithIdempotencyKey(sendId), landed, ct)`; its claim is checked at the last handler before each hand-off, the wire's 2xx lands it (and its 401 leaves it unsent) whatever is thrown after, and a later run sends again only where its read says absent, once the call's `TotalTimeout` has passed since the earlier hand-off ([decision](docs/decisions/vendor-without-a-header-idempotency-key.md)).
- **An answer read only so far:** every provider's answer is read up to `ProviderOptions.MaxAnswerBytes` (4 MiB, set per registration), a tenant's endpoint's and a token endpoint's included; past it, the send is `provider.unexpected_response`, never tried again ([decision](docs/decisions/an-answer-read-only-so-far.md)).

### Levee.Cli
- **What a process keeps is in the catalog:** `catalog.json` gains `processes`, each process's input and its steps'
  results by name, and `dotnet levee diff` and `check` hold them as a queued job's input and a kept answer, a retirement
  dropped there included ([What's in it](docs/clients.md#whats-in-it)). Writing the catalog again records them.
- **`dotnet levee diff` holds a member's unit:** one changed or no longer said is breaking, one added isn't.
- **`dotnet levee db platform <table>`:** prints `EnablePlatformOnly`'s SQL.
- **`dotnet levee dev` makes the drains' role** in an app that registers a drain, grants it and gives each Host its login ([decision](docs/decisions/dev-makes-the-drain-role.md)).
- **`levee new --output .` adds its tools to the repository's own manifest**, at its root or in `.config`, never a second ([decision](docs/decisions/a-tool-manifest-shared-with-the-repository.md)).
- **`generate adapter`** marks `[SendId]` where the adapter passes the send id on, and writes a placeholder `<Name>:Url` for a port no setting selects, so the Host starts with only its key to set.
- **`dotnet levee generate adapter --acts idempotently|bykey|once`:** an adapter whose actions act at the vendor, each
  port method an action of that kind, its test sending it inside `AdapterOperation.Enter()`. `bykey` and `once` key each
  on the send id the port's method marks `[SendId]`, passed on as handed (LEVEE130), and refuse a method that marks none;
  `once` writes its landed read too, and its test keeps the markers with `AddLeveeOnceRecorder()` and answers each status
  that read takes. `--billed` writes any kind billed ([guide](docs/providers.md#scaffolding-an-adapter),
  [decision](docs/decisions/scaffolding-adapters-whose-actions-act.md)).

### Levee.Testing
- **`AddLeveeEndpointResolver().Resolves(host, addresses)`:** what a tenant's endpoint's host resolves to in a test, beside the faked wire, which judges each send's destination as production's connection would.
- **`VendorSend.SignedWith(secret)`:** whether a send was signed under a Standard Webhooks secret.
- **`VendorWire.PollAsync(source, connection, ct)`** drives one poll (`InboundPollEnd`), and **`PollsInBackground()`** keeps the schedule ([decision](docs/decisions/polls-held-in-a-host-with-a-faked-wire.md)).
- **`LeveeStandardWebhook.Delivery(path, secret, body, ...)`** takes the `whsec_` text, as the connection and `SignedWith` do.
- **`services.AddLeveeOnceRecorder()`:** an `Acts.Once` action's marker kept in memory for a test of the adapter alone, inside `AdapterOperation.Enter()`; assert its `Marks`.

### Levee.Analyzers
- **LEVEE104 and LEVEE119 refuse a `[Unit]` that names nothing, or one on what isn't a number.**
- **LEVEE123 holds a process's input's discard** as it holds a job's operation's, in any scope kind.
- **LEVEE045:** a Host sending an operation whose input carries a `[Secret]` as a principal it makes there (inline, a local,
  a static or read-only field), unless the operation is `SignsIn`.
- **LEVEE121 refuses `AcrossScopes`** on any read that isn't `Unscoped` and `Shared`, as the catalog does.
- **LEVEE023 holds an `Acts.Once` action as keyed,** its key reading a `[SendId]` parameter, and refuses one sent without its landed read; LEVEE004 refuses SQL calling the markers' writers.
- **LEVEE130, a send id is made where the send is decided:** what's passed to a `[SendId]` parameter is the method's own marked parameter, the one an adapter's method implements from a port that marks it, or a member of a handler's operation; never an interpolation, a call, a local or `context.NewId()`, and never one the method writes. A method implementing an interface's is held by the interface's mark, never its own alone; and a method or lambda that marks one isn't made a delegate whose parameter doesn't. Judged by the mark, so it holds across projects.
- **LEVEE023 refuses a keyed action's key that reads no parameter marked `[SendId]`**, whatever the action's kind, or one an interface the action implements doesn't mark.

### Docs
- **[A value derived from an aggregate](docs/derived.md)** rewritten around a campaign's estimate held to its inputs, with no
  read-again loop; **[Operations](docs/operations.md#a-quota)** gains a quota.
- **Decisions:** an external login linked to an account that exists, an abandoned registration removed, a guest beyond one
  browser, a founding that sees everything written, an invitation's email whatever becomes of its inviter, built; a link's
  token checked by its handler, refused (built).
- **Derived values:** a root a version-held operation names is keyed by a typed id of its own, and why ([decision](docs/decisions/a-roots-id-of-its-own-type.md)).
- **Jobs:** a compiled process discard; what `MayHaveReached` covers; `IJobPrincipals` for members' jobs; why `StartAsync` answers `Enqueued` ([decision](docs/decisions/start-answers-the-job-not-a-result.md)).
- **Inbound, testing, events, aggregates, providers, quickstart:** a source's naming, polls in tests, the S3 drain's `IAmazonS3`, `HoldAggregates` in the tables' own migration, what an `Acts.Once` read sees, and the changelog linked.
- **[Vendor calls](docs/providers.md#an-action-the-vendor-holds-to-no-key) and [Jobs](docs/jobs.md#an-effect-done-once):** an action and an effect done once.
- **[The roadmap](docs/roadmap.md) is 0.10.0's:** 0.9.0's section leaves, each of its items a built decision, and 0.10.0
  holds what 0.9.0 left: [a billed action on a tenant's endpoint](docs/decisions/billed-actions-on-a-tenants-endpoint.md),
  [a quota counted by an input's member](docs/decisions/a-quota-counted-by-an-input-member.md) and
  [a unit on a list's numeric items](docs/decisions/a-unit-on-a-lists-items.md), each held until it's built.
- **The changelog is linked** from the README, the docs' index and the roadmap, with its earlier releases in
  `docs/changelog/`.
- **The docs name no consumer's domain:** the example port is shipping rates (`IShippingRates`), the secret input an
  identity check (`VerifyIdentity`), the derived value a campaign's estimate, and a tenant a team in `IScopedOperation`'s
  summary, a team or an account in its brief and LEVEE106's fix.
- **The brief, tightened:** needs that said one thing twice are one (a fragment, a billed call and its record, a
  credential in one header or several, a delivery kept and replayed, signing in while developing), the same shapes in
  fewer words, leaving room under its size and its index's for what's next. `[Unit]` is briefed beside the vocabulary.
