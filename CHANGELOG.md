# Changelog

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

## 0.8.0 (2026-12-06)

When an app signs people in, who they are and where they belong is Levee's. `Levee.Identity` composes ASP.NET Core
Identity and OpenIddict into the Host: the sign-in methods an app declares (passkeys, email and SMS codes, passwords,
external logins), a guest who becomes a member, API keys, client credentials, introspection and the device grant. Every
credential that isn't a person is held to the access words it was issued. Membership is Levee's table, read by row-level
security and the dispatcher alike: a person founds a tenant, invites by address, and a member removed is out on their
next request. `Levee.Web` keeps a session's tokens, refreshed once and revoked on sign-out. An app that signs no one in
pays for none of it. Around it: what the catalog declares, a test asserts (LEVEE127); a component's images are typed
members; `dotnet levee dev` makes the roles the Hosts name and finds the app from its solution; and deploying is a guide.

**Upgrading:**

- **Run `UpgradeLeveeSchema` and the grants:** a member's operation, a founding and an invitation are refused until the
  installation keeps memberships and invitations.
  An `IJobPrincipals` restores a member's job as the member (`job.Member`), or it's cancelled.
- **The app is its solution:** every CLI command reads the app's projects from the `.slnx` at its root, so a project it
  doesn't list is no part of the app: `dotnet sln add` one `dev`, `diff` or a `generate` should find
  ([the decision](docs/decisions/the-app-is-its-solution.md)).
- **A Tool scaffolded before reads its settings only from where it's run:** to read its `appsettings.json` and
  `appsettings.Development.json` wherever it runs (a deploy, a shell), add
  `<None Update="appsettings*.json" CopyToOutputDirectory="PreserveNewest" />` to its project and build its host with
  `Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory })`.
  `dotnet levee dev` now runs it from its own directory, so under `dev` its settings are read either way.
- **An app scaffolded before has no EF design package:** `dotnet add src/<YourApp>.Adapters package Microsoft.EntityFrameworkCore.Design --version 10.0.15`
  (`PrivateAssets="all"`), since an unpinned one resolves a release `net10.0` can't run.
- **An image in a folder with a `.razor` component is now that component's:** the web's `vite build` (so
  `dotnet publish`) encodes it with sharp, so a web whose components' folders hold images adds it,
  `pnpm add -D sharp` in its `ui/`; an `<img src>` in a component naming a file beside it by a relative path is
  LEVEE042, its fix `<Picture Image="@<YourComponent>.Images.<YourImage>" Alt="<YourAltText>" />`, and an image the page
  loads as it is moves to `wwwroot`.
- **`dotnet levee dev` makes the roles the Hosts name:** a Host whose `Postgres:Logins:app:Username` (or `jobs`) names a
  role other than `app` (or `jobs`) is now given that role, and the database dev kept, granted to `app` and `jobs`, is
  refused: run `dotnet levee dev --reset-database` once.
- **A Test project that references Levee.Testing fails the build naming each declared outcome no test asserts
  (LEVEE127):** send each operation the app declares through the dispatcher, internal ones too; assert each declared code
  with `Outcomes.Failed(result, ErrorKind.<YourKind>, "<code>")` on its send's result; answer each status a vendor action
  maps on its wire. A Test project beside the app's own (its unit tests) sets `<LeveeSecondaryTests>true</LeveeSecondaryTests>`.
- **A Host's `catalog.json` records what the app's tests assert:** run `dotnet levee catalog --write` once the tests pass
  the build, and commit it.
- **A wire made where `AddLeveeOperations` is chained in a Test project that composes itself isn't seen:** build the
  `ServiceCollection`, call `services.AddLeveeOperations(configuration);` on a line of its own, then
  `AddLeveeVendorWire`, as `generate adapter` now writes it.
- **An app that wired ASP.NET Core Identity and OpenIddict itself** moves to `AddLeveeIdentity`: its tables into the
  `identity` schema, Levee's initial migrations recorded as applied, its principals marked `[SignedIn]`
  ([adopting an existing installation](docs/sign-in.md#adopting-an-existing-installation)). An adapter that called
  `UserManager` (as the sign-in guide had it) fails the build (LEVEE043): adding someone to a tenant is `IMemberships`.
- **`AddLeveeIdentity` signs in people only by the methods it declares:** add `o => o.SignIn.Passwords()` (and whatever
  else the app supports) to keep a password sign-in; with none declared, the provider signs in clients alone. Identity's
  default UI is gone: a page of the app's own at `Areas/Identity/Pages/Account/*.cshtml` overrides Levee's, posting to its
  handlers ([the pages](docs/sign-in.md#the-pages)).

### Levee
- **A subject in many scopes:** `LeveeOptions.Membership(m => m.Role(...))` declares the roles and the access words each
  grants, the first the top one; an `IMemberPrincipal` runs a partition's operation only as a member there whose role grants
  it (`scope.member`, `scope.role`), with no admission of the app's and never across every scope; `context.Role` is its
  role ([Security](docs/security.md#a-subject-in-many-scopes)).
- **`IMemberships`:** `GrantAsync`, `RevokeAsync`, `ListAsync` in the partition's own write, so a membership commits with
  it, and no change leaves a partition without its top role (`scope.last_owner`); `MineAsync` lists the caller's own
  partitions from an unscoped read, never cached.
- **`JobPrincipal.Member`:** a member's job or process is restored as the member and pinned again as it runs.
- **`IApiKeys`:** a scope's API keys, issued and revoked in the scope's own write and listed from its reads: bound to the
  full scope key (mode and all), limited to the access words they're issued, answered once and kept as a SHA-256 hash; a
  key is issued only words some operation declares (`access.unknown`) and its issuer holds (`access.beyond_issuer`)
  ([Sign-in](docs/sign-in.md#api-keys), [built](docs/decisions/api-keys-built.md)).
- **A credential's access words, held by the dispatcher:** a caller that's an `IAccessLimitedPrincipal` (an API key, a
  registered client) runs only operations whose access it was given (`access.not_granted`), and, scoped, only in its own
  scope key whole or in no scope (`scope.violation`), whatever the policy grants. A job or a process it enqueues keeps the
  limit and runs held to it ([decision](docs/decisions/a-credential-held-to-its-access-words.md)).
- **`[SignedIn(Caller.Guest)]` and `IGuestPrincipal`:** a guest the provider started, `(string Subject, string ScopeKey)`,
  its scope its own subject; the dispatcher holds a guest and its jobs and processes to that partition whatever the policy
  grants (`scope.guest`), and `JobPrincipal.Guest` says a job was a guest's ([guests](docs/sign-in.md#guests)).
- **`LeveeMaps`, `LeveeSent`, `LeveeAsserted` and `LeveeAnswered`:** what the generator publishes on an adapter's and a
  test project's assembly, for the catalog to read from the build; never written by hand.
- **`[SignedIn(Caller.Person | Client | Platform)]`** on the app's principal records: the mapping from a token's claims
  (`LeveeClaims`) to them is generated, `LeveeSignIn.Principal(user)`, and a token it can't map is no one's.
- **A person founds a tenant:** `[Operation(..., Effects = Effects.Write, Joins = Join.Found)]` on the app's founding write,
  an `IScopedOperation` keyed by the new partition: its caller becomes the top role as the unit of work opens, in the same
  transaction as the write, and a partition with a member or an audited write is `scope.taken`
  ([Security](docs/security.md#a-tenant-founded-by-a-person)).
- **Invitations by address:** `IInvitations` (`InviteAsync`, `RevokeAsync`, `ListAsync` in the tenant; `MineAsync`,
  `DeclineAsync` the invitee's own), never granting more than the inviter holds (`access.beyond_issuer`); accepted by the
  invitee's write, `Joins = Join.Invited`, matched against their verified addresses (`IVerifiedAddresses`), else
  `scope.uninvited`. `MembershipRoles.Invitations(...)` names the app's operation that emails one, enqueued as a job with
  it ([Security](docs/security.md#an-invitation-by-address)).
- **`device.denied` and `device.expired`:** what `LeveeDeviceSignIn` answers a device whose person denied it, or whose code
  expired unanswered ([error codes](docs/reference/errors.md)).

### Levee.EntityFrameworkCore
- **`levee_membership`, read by row-level security too:** a member's transaction is pinned to its membership as it opens;
  one the dispatcher didn't pin reads no partition's rows. Reached through Levee's functions alone; changes take the
  partition's turn. `LeveeOwner.GrantMembershipAsync` seeds a partition's first owner from a Tool, keeping one already there.
- **The key table, `levee_api_key`,** made by `LeveeSchema.Create` and `Upgrade`, reached by the app's role through Levee's
  functions alone; a key's last use recorded once an hour at most.
- **Expired idempotency keys swept by Levee's jobs:** the sweep of processes' keys Oxbow already runs every ten minutes
  removes every key past its lifetime too, in every scope: no new job kind or grant, active once the owner upgrades
  Levee's schema (`UpgradeLeveeSchema`). `LeveeSchema.SweepExpiredKeys()` stays for an app whose processes work no
  queue ([its decision](docs/decisions/expired-keys-swept-by-levees-jobs.md)).
- **`levee_invitation`, and joining under the partition's turn:** founding and accepting run as the unit of work opens,
  pinned before anything reads; reached through Levee's functions alone. An invitation ended or expired 30 days is swept in
  batches.

### Levee.AspNetCore
- **`.AddLeveeApiKeys()`** on the Host's authentication: a bearer token shaped as a key (`lvk_...`) is resolved in a
  read-only unit of Levee's own into Levee's claims, so `LeveeSignIn.Principal` makes the app's
  `[SignedIn(Caller.Client)]` record from it. With Levee.Identity, on the builder `AddLeveeIdentity` answers; without it,
  `AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys()`. A stream opened with a key ends once it's revoked.
- **A credential presented that doesn't hold is 401 on every route**, an operation anyone may call included: a key unknown,
  revoked or expired, a token that doesn't verify, never answered as no one
  ([decision](docs/decisions/a-refused-credential-is-no-ones.md)).

### Levee.Identity
- **`ScopedClientAsync` and `PlatformClientAsync` take the access words** the client is registered for; its token carries
  them as `levee_access` claims, never as OAuth scopes. Registered clients may revoke their tokens.
- **The device authorization grant:** `connect/device`, and `/Identity/Account/Device`, where a person signed in however the
  app signs people in allows or denies a device, on the sign-in pages' layout (`_LeveeIdentityLayout`); a device is
  registered with `LeveeIdentitySetup.DeviceClientAsync`, its token the person's, kept going by refresh tokens
  ([Sign-in](docs/sign-in.md#a-device), [built](docs/decisions/device-authorization-grant.md)).
- **A guest who becomes a member:** `o.SignIn.Guests(promotion => new <YourKeepGuestWork>(promotion.Partition, promotion.Member))`;
  a web's guest is started with no page, and verifying promotes it in place or merges it into the account it signs into,
  the app's internal operation sent once in the guest's partition before the member's cookie is issued, resumed by the
  sweep after a stop; a few guests an hour per client address, an unused one removed after `GuestLifetime`
  ([decided](docs/decisions/a-guest-who-becomes-a-member.md)).
- **One-time codes by email and text:** `EmailCodes(code => new <YourSend>(code.Address, code.Code))`, `SmsCodes(...)`:
  six digits, single use, ten minutes, five tries, counted towards lockout, a few an hour per address and per client
  address, kept as a keyed HMAC in `identity.levee_sign_in_codes`; sent by the app's own internal operation as the system,
  the code a `[Secret]` member alone; an operation that doesn't fit refuses the Host's start
  ([one-time codes](docs/sign-in.md#one-time-codes), [decided](docs/decisions/one-time-codes.md)).
- **The provider's sweep:** every ten minutes, on one replica at a time, as the identity role: spent codes, unused guests,
  unfinished promotions, OpenIddict's expired tokens ([the sweep](docs/sign-in.md#the-providers-sweep)).
- **Passkeys, first-class:** `o.SignIn.Passkeys()` offers a passkey first on the sign-in page, makes accounts with one on
  Register, and adds and removes them on the Passkeys page, the account's last way in kept
  ([sign-in methods](docs/sign-in.md#sign-in-methods), [decided](docs/decisions/passkeys-first-class.md)).
- **Sign-in composed, not assembled:** `builder.Services.AddLeveeIdentity(configuration, environment)` and
  `app.MapLeveeIdentity()` compose ASP.NET Core Identity (users, hashing and rehash, lockout on, every wrong password
  counted, two-factor, passkeys' storage, external logins) and OpenIddict (authorization code with PKCE, refresh, client
  credentials, end session, revocation) the same way in every app, their tables two stores of Levee's in the `identity`
  schema on a role of their own (`Postgres:Logins:identity`); an operation's caller is the bearer token, never a cookie
  ([Sign-in](docs/sign-in.md)).
- **`LeveeIdentitySetup`:** the Tool's owner work every deploy: the libraries' migrations as Levee ships them, the identity
  role's grants (its schema alone), and the clients: a web, a tenant's server bound to one scope key, the platform's own.
- **Sign-in methods, declared:** `o.SignIn.Passkeys()`, `.EmailCodes(...)`, `.SmsCodes(...)`, `.Passwords(secondFactor)`,
  `.ExternalLogins()`; each composes its pages, handlers and token providers, and an undeclared one has none and stores
  nothing: with passwords undeclared, no password's hash is ever stored or honored
  ([sign-in methods](docs/sign-in.md#sign-in-methods), [decided](docs/decisions/sign-in-methods-declared.md)).
- **Levee's own sign-in pages:** Login (the declared methods, a passkey first), Code, Register, Passkeys, Password,
  ExternalLogin, Logout, Lockout, AccessDenied, sharing `Areas/Identity/Pages/Shared/_LeveeIdentityLayout.cshtml`; antiforgery on every
  form, no account enumeration.
- **A password's second factor:** `Passwords(secondFactor: true)` follows a correct password with a declared code; a
  forgotten password is a code's sign-in and a new password set within ten minutes of it
  ([held: authenticator apps](docs/decisions/authenticator-app-codes-held.md)).
- **A confirmed address names one account:** an address is kept only once a code confirms it, and the database holds one
  account to each.
- **Revoking a session's refresh token revokes the session**, every refresh token under it; a guest's token is refused at
  once once the guest is promoted or merged.
- **`IVerifiedAddresses`:** a person's confirmed email and phone number, never one given and not proved
  ([Sign-in](docs/sign-in.md#an-invitations-first-sign-in)).
- **Token introspection, `connect/introspect`:** a resource server registered with `LeveeIdentitySetup.ResourceServerAsync`
  checks any access token the Host issued, told Levee's claims alone; anything else is `active: false` and nothing more;
  each resource server at a bounded rate, 429 past it ([Sign-in](docs/sign-in.md#resource-servers),
  [built](docs/decisions/token-introspection-for-resource-servers.md)).
- **A refresh token is honored again for thirty seconds after its first use**, so two replicas of a web refreshing one
  session at once both keep it; later, it's a replay that revokes the session
  ([revoking](docs/sign-in.md#revoking-and-whats-immediate)).
- **`levee_caller` in a person's and a guest's identity token**, which a web's cookie keeps.
- **A web's sign-out no longer asks again:** the ID token it sends names who's signing out, for that web, even once the web
  revoked the session first.
- **A device's code guessed past its tries is never looked up:** the page's limit is counted before the provider reads it.

### Levee.Client
- **`LeveeDeviceSignIn`:** a device's side of the device authorization grant: `StartAsync` (the code and the address to
  show), `WaitAsync` (polling as RFC 8628 paces it, to the person's tokens) and `RefreshAsync`, asking for `offline_access`
  ([a device](docs/sign-in.md#a-device)).

### Levee.Web
- **A component's images are the component's:** an image beside a `.razor` component (PNG, JPEG, WebP, GIF, SVG) gets a
  member on every component in its folder, `TicketCard.Images.EmptyState` (a `ComponentImage`: its key and intrinsic
  size, read from its header as the web builds), so one renamed or removed fails the build where it's used.
  `<Picture Image="@TicketCard.Images.EmptyState" Alt="..." />` renders it as a `<picture>`: AVIF and WebP at the widths
  up to its own, `sizes` (`Sizes`, the page's width by default), and an `<img>` with its `width` and `height`, lazy unless
  `Priority`. Levee's Vite plugin builds each image into hashed files listed in `.vite/images.json`, and serves it as it
  is in development; a shared Web project's images reach every web that references it, as its elements do. Outside
  Development a web starts only with every image its components show built and deployed
  ([guide](docs/web.md#a-components-images), [its decision](docs/decisions/a-components-images-are-the-components.md)).
- **One refresh per session, however many requests ask at once:** requests presenting the same refresh token share one
  call to the provider and its answer for thirty seconds; a replica refused at the same instant asks once more, which the
  provider's reuse leeway honors. A token is refreshed in the last quarter of its lifetime, at most its last minute
  ([held across requests and replicas](docs/decisions/a-webs-refresh-held-across-requests-and-replicas.md)).
- **A session that ends is never sent on as no one:** a refresh refused twice, or a cookie that no longer holds, answers
  its request as signed out before anything of the app's runs: a page sent to sign in again and back, htmx told to reload
  (401 `unauthenticated`), anything else 401 ([signing in](docs/web.md#signing-in)).
- **`AddLeveeSignIn` takes an http provider in Development**, as `dotnet levee dev` serves the Host, and only there.
- **`User.LeveeCaller()`:** `Caller.Person` or `Caller.Guest` from the web's own cookie, to render a guest's page with no
  call to the platform ([decided](docs/decisions/a-web-tells-a-guest-from-a-person.md)).
- **The session's tokens kept:** `AddAuthentication().AddLeveeSignIn(configuration)` composes the web's cookie over OpenID
  Connect, refreshing the access token as the session goes on (`Recheck`, five minutes, or near its expiry) and ending the
  session when a refresh is refused; `MapLeveeSignIn()` maps `POST /_levee/sign-out`, revoking the session at the provider;
  and `GET /_levee/guest?returnUrl=`, a link that starts a guest's session (`LeveeSignIn.SignInAsGuest(returnUrl)` from an
  endpoint of the app's own) ([signing in](docs/web.md#signing-in),
  [decided](docs/decisions/session-tokens-kept-by-levee-web.md)).

### Levee.Cli
- **`dotnet levee dev tool -- <args>`:** the app's Tool run as `dev` runs it, against the database dev made, as its
  owner with the Hosts' logins, in Development, passed what follows `--`; refused, with `dotnet levee dev` as the fix,
  until dev has set that database up ([in development](docs/postgres.md#in-development),
  [the decision](docs/decisions/dev-tool-runs-the-tool-as-dev-does.md)).
- **Under `dotnet levee dev` the Tool reads its own settings and is heard:** it runs from its project directory, each
  line it writes shown as `Tool | ...`, and dev's Postgres line names the owner (`postgres`, password `levee`).
- **Every command finds the app from its solution:** `dev`, `diff`, `catalog`, `check` and each `generate` read the
  projects the app's solution lists, never every project under it; several Tools in it are refused when `dev` would run
  one ([the CLI](docs/reference/cli.md)).
- **`dotnet levee new` writes into a directory in use:** a repository with its README, `.git`, `.gitignore` (which gains
  the app's lines) and `nuget.config` (which gains the app's source beside its own) is written into; every file that
  collides is named and nothing is written ([the decision](docs/decisions/new-writes-into-a-repository.md)).
- **The scaffold pins `Microsoft.EntityFrameworkCore.Design`:** referenced by Adapters (`PrivateAssets="all"`) at the EF
  Core Levee is built on, so `dotnet ef migrations add` works as [Migrations](docs/postgres.md#migrations) writes it;
  the scaffold's Tool keeps its settings beside its build.
- **`dotnet levee dev` makes the app's roles as the Hosts name them:** `Postgres:Logins:app:Username` and
  `Postgres:Logins:jobs:Username`, wherever dev reads a Host's settings; a Host naming none takes them, `app` and `jobs`
  where none does, and Hosts that disagree refuse the run. The Tool is given the same keys beside the owner's; a Tool
  that calls `LeveeSchema.Grants` is the one that grants, and dev's grant steps aside; a kept database granted to other
  roles is refused, with `--reset-database` as the fix ([in development](docs/postgres.md#in-development),
  [its decision](docs/decisions/dev-makes-the-roles-the-hosts-name.md)).
- **`catalog`, `diff` and `check` read what the app's Test projects assert** of a Host's, a Tool's or a Composition's
  catalog, under `tested`; `diff` lists each outcome no test asserts now, as one did, apart, and fails.
- **`generate operation` writes a pipeline test that sends the operation and asserts each code it declares**, red until
  written; `--subscription --errors` is refused.
- **`dotnet levee dev` makes sign-in's role** for a Host that references Levee.Identity
  (`Postgres:Logins:identity:Username`, `identity` where none names one), gives it and the Tool its login, and grants it
  the store unless the Tool does.
- **`dotnet levee diff`** reports a change of an operation's `Joins` as breaking.
- **`generate web` for a Host that signs people in with Levee.Identity** writes `AddLeveeSignIn` and `MapLeveeSignIn` in
  every environment, and a test signed in with `LeveeWebSession`.
- **`generate web` writes `AddLeveeSignIn` and `MapLeveeSignIn`** outside Development, beside Development's own sign-in.

### Levee.Testing
- **`Outcomes.Failed(result, kind, code)`:** asserts a send failed with its kind and code, returning the error.
- **`InboundCallers.InScope(...)` and `InboundCallers.UnderParent(...)`:** the callers a webhook's delivery runs as, for a
  test that sends its operation as the connection would.
- **`LeveeWebSession.CookieAsync(web.Services, accessToken, claims)`:** the cookie a web's `AddLeveeSignIn` would have set,
  for a web's test with no provider; each platform call forwards its token
  ([decided](docs/decisions/a-webs-test-signed-in-as-its-provider-would.md)).

### Levee.Analyzers
- **LEVEE113** credits a grant to an `IMemberPrincipal` by its kind, as it does a caller held to a parent; **LEVEE041** reads
  `context.Role` as reading the caller; **LEVEE004** refuses the app's SQL setting `levee.member` or calling Levee's membership
  functions.
- **LEVEE044's fix is `internal` in Composition:** the record it shows compiles where Composition's rules (LEVEE014) hold
  it; `public` in a Host with no Composition, for its tests.
- **LEVEE042, a component's image is shown through its member:** an `<img src>` naming an image beside its component by
  hand, a `ComponentImage` made in code, and an image no member can name (two files making one name, a name with no
  letter or digit) are refused, each with its `Fix:` ([the rule](docs/rules.md#levee042-a-components-image-is-shown-through-its-member)).
- **[LEVEE044](docs/rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)** holds a
  client's record to `(string Subject, string ScopeKey, IReadOnlySet<string> Access)` and the platform's to
  `(string Subject, IReadOnlySet<string> Access)`, each an `IAccessLimitedPrincipal` whose `Access` is the positional
  parameter's own property.
- **[LEVEE044](docs/rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)** holds a
  guest's record to its shape, an `IGuestPrincipal`, and the generated mapping honors a guest's token only for its own scope.
- **LEVEE127, what the catalog declares, a test asserts:** read from what a test method runs: the operation written at a
  dispatcher's send, the code `Outcomes.Failed` asserts on that send's result, the status answered on the wire
  `AddLeveeVendorWire` returned.
- **LEVEE128, a code is asserted on the send that answered it:** `Outcomes.Failed` on a result no send in the test answered,
  or with a code that isn't a constant, counts for no operation and is refused.
- **What a test asserts, and the statuses each vendor action maps, are published on the assembly** for the catalog, and
  written by hand are refused (LEVEE020).
- **[LEVEE043](docs/rules.md#levee043-sign-in-is-the-hosts):** Identity's and OpenIddict's managers and stores, held where an
  operation runs, fail the build.
- **[LEVEE044](docs/rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes):** a
  `[SignedIn]` record of the wrong shape, two of a kind, or outside where the app composes.
- **LEVEE018** holds `LeveeIdentitySetup` to a Tool, as `LeveeOwner` is.
- **LEVEE129:** a partition is joined in its own write, an `IScopedOperation` with `Effects.Write`; **LEVEE004** refuses the
  app's SQL setting `levee.joining` or calling Levee's invitation functions.

### Docs
- **[A subject in many scopes](docs/security.md#a-subject-in-many-scopes)**
  ([built](docs/decisions/a-subject-in-many-scopes.md)); [writes at a parent's level](docs/decisions/a-scope-at-the-parent-level.md)
  settled by membership.
- **Where sign-in's pieces go beside Composition:** the `[SignedIn]` records, internal, with `AddLeveeOperations` and
  the policy in Composition; `AddLeveeIdentity` and the mapping in the Host ([Sign-in](docs/sign-in.md#you-write)).
- **The Tool's Development settings:** the web client's id, secret and redirects in the Tool's
  `appsettings.Development.json` ([Clients](docs/sign-in.md#clients)).
- **A sign-in code's address is `[Personal]`:** the audit never keeps it as written.
- **No password asked for, no hash stored:** the store's `PasswordHash` column is the same in every app, and null for an
  account made without one ([Sign-in](docs/sign-in.md#levee-decides)).
- **Deploying:** a worker that runs jobs is upgraded before the Hosts that issue keys or register clients with access, so
  no worker from before runs a limited caller's job without its limit.
- **[What the catalog declares, a test asserts](docs/testing.md#what-the-catalog-declares-a-test-asserts)**, and
  LEVEE127 and LEVEE128 in [the rules](docs/rules.md#levee127-what-the-catalog-declares-a-test-asserts).
- **[Sign-in](docs/sign-in.md)** rewritten around Levee.Identity, an external provider kept as the other choice
  ([built](docs/decisions/sign-in-composed-by-levee.md),
  [client credentials](docs/decisions/client-credentials-through-the-identity-provider.md)).
- **[A tenant founded by a person](docs/security.md#a-tenant-founded-by-a-person)**
  ([built](docs/decisions/a-person-founds-a-tenant.md)), **[an invitation by address](docs/security.md#an-invitation-by-address)**
  ([built](docs/decisions/an-invitation-by-address.md)); [who the caller is](docs/security.md#who-the-caller-is)
  ([held](docs/decisions/who-the-caller-is.md)).
- **The docs' mail names its recipient:** a sign-in code's and an invitation's email are sent to the address they carry
  ([Sign-in](docs/sign-in.md#you-write)).
- **Webs' signing in:** the callback and signed-out addresses a web is registered with, what an app with a web changes
  when it adds Levee.Identity, and how a web's test signs in ([signing in](docs/web.md#signing-in)).
- **A seed is the Tool's:** dev runs the Tool as the owner every run with no verb, so a Tool's run without one migrates
  and, in Development, seeds; dev has no seed step ([in development](docs/postgres.md#in-development),
  [held](docs/decisions/a-seed-is-the-tools.md)).
- **[Deploying](docs/deploying.md):** a guide, not a generated image: untrimmed, the Tool's migration a release task
  before the Hosts roll and its failure the rollout's stop, the database's CA in the image, a writable `TMPDIR` under a
  read-only root, one key ring every replica shares. A generated image ([declined](docs/decisions/a-generated-image.md))
  and `check` scanning published output ([declined](docs/decisions/check-scans-published-output.md)) aren't Levee's.
- **Dev provisions no second store:** `[Cached]` holds without a shared store; an app's own comes up as its compose
  service, its endpoint in the Hosts' `appsettings.Development.json`, then `dotnet levee dev`
  ([caching in development](docs/caching.md#in-development), [declined](docs/decisions/dev-provisions-no-second-store.md)).
- **Every open decision decided:** each is slotted into 0.9.0, held or declined, with why. The correctness gaps audits
  and trials found (nullability inside a result's collections, a retired name in what a process keeps, writes past the
  unit of work held to the version, a vendor key made where it's sent, a link's token checked by its handler, and the
  rest) are 0.9.0's, under a section of their own; the feature requests are held, each with what the app writes today and
  what reopens it; reserving the `Levee.` package prefix is held as the maintainer's account action, not a release's;
  Oxbow's client-only mode and its control messages are declined, Oxbow's to change.
- **[The roadmap](docs/roadmap.md) is what's next:** the sections of the releases that shipped leave it, and 0.9.0
  takes what 0.8.0's sign-in left: an external login linked to an account that exists, an abandoned registration
  removed, a guest beyond one browser, a founding that sees everything written, an invitation's email whatever becomes
  of its inviter; and a vendor polled into the inbox, an adapter whose actions act scaffolded.
- **The docs' example app in the scaffold's shape** (`dotnet levee new --composition`): Composition registers the
  operations, the unit of work, the jobs, the drains, the inboxes and the access policy, and holds the principals; the
  Host calls it, sets up sign-in and maps its surfaces. The pages that show them say where each goes
  ([Operations](docs/operations.md#you-write), [Security](docs/security.md#you-write), [Sign-in](docs/sign-in.md#an-external-provider)).
- **The brief, tightened:** the same shapes in fewer words, leaving room under its size for what's next.
- **Revoking, and what's immediate:** a member removed and a key revoked stop at once; a refresh token revoked ends its
  session or device at its next use; an access token is inactive at introspection at once and lives out its lifetime at the
  Host ([Sign-in](docs/sign-in.md#revoking-and-whats-immediate), [decision](docs/decisions/revoking-and-whats-immediate.md)).
- **[Roadmap](docs/roadmap.md):** 0.8.0's Identity adds a subject in many scopes, its membership read by row-level
  security and the dispatcher, and a guest who becomes a member, the web's tokens refreshed and revoked. 0.9.0, what
  every app still writes by hand: a declared quota, a recompute held to the inputs it read, a table only the platform
  reaches, an action with no idempotency key, a paid public read kept for everyone, a process that gives up recorded, a
  request host's observations drained, a member's unit in the catalog, every answer read only so far, and a
  tenant's endpoint: its origin a value on the connection, its credential held to it, no private destination, each send
  signed.

### Repository
- **The sample apps under `tests/Fixtures`:** the sample consumer (`tests/Fixtures/Sample`), the sample web and its
  contracts, and the identity stand-in move out from among the test suites; the brief, the guides and `AGENTS.md` point
  at their new place ([its decision](docs/decisions/sample-apps-under-tests-fixtures.md)).
