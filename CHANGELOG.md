# Changelog

## 0.11.0 (2026-12-08)

What an app that drives long-running work outside the platform used to write by hand is Levee's: a running job cancelled by the write that makes it pointless, a step that runs for minutes outside any transaction, a sealed credential handed to what isn't an HTTP send, a vendor's answer read as it streams, a vendor reached only by its SDK on a provider's pipeline, a vendor's socket held open by one node at a time, and OAuth's authorization-code and refresh-token grants, with every send of a grant's token decided by one authority in the store. With them, what a consumer found still open: a delivery's binding held through its jobs and its poll, a fragment held by the web's sign-in, a catalog listed through the app's admission, Ed25519 signatures, a vendor key no two tenants can share, drains no vendor's wait holds back, aggregates on a model with a provider plugin, tests on the app's own Postgres, a web's keyed retry, and every Host's URL in development; and a polled inbox or held socket whose node dies mid-run no longer stops for an hour. An installation upgrades from 0.10.0 or 0.10.1 alike (0.10.1 changed no schema); read **Upgrading** before deploying, since keyed sends' keys, the poll and the drain's cursor change once.

**Upgrading:**

- **A design-time factory in the context's assembly is made by `HoldAggregates` too**, given no arguments, as each migration
  that calls it runs: one that reads its arguments gets none there, so it configures the provider alone, as the docs' does.
- **Run `LeveeSchema.Upgrade` before a Host whose jobs declare a discard starts:** a job's end keeps the binding of the
  vendor's delivery that enqueued it, and a schema from before it keeps none, so such a Host doesn't start until it's
  upgraded.
- **Upgrade every process that works a queue before any that enqueues:** an earlier worker ignores a job's binding and
  runs it as it would have. A job or a process a delivery enqueued or started before the upgrade carries none either; let
  it drain, or cancel it, before relying on the hold.
- **A job or a process a delivery enqueues or starts that wrote outside the delivery's binding is now refused**
  `scope.violation` as it runs, and one that sends as another caller (a Composition service sending as the system) throws,
  as the delivery's own handler's does. Send what the delivery may do from the delivery, or as the platform's own work.
- **A unique job's key now includes the binding of the delivery that enqueued it:** an equal job enqueued by no delivery
  is another job.
- **`dotnet levee dev` refuses two projects that listen whose names it lists alike, ignoring case, a Host's and a web's
  included** (a Host `src/Acme.Site` beside a web `src/Site`), where it refused only two webs: dev runs each by that name
  (`dotnet levee dev Site`, `--port Site=`). Rename one of the projects.
- **`dotnet levee dev` refuses a Host that listens whose name has `__`**, which the variable `Levee__Hosts__<Host>` would
  split into sections, as it refused such a web. Rename the project without `__`.
- **Run the grants again before a write cancels a job** (`LeveeJobsSchema.Grants`, or what `dotnet levee db grants
  <app_role> --jobs-role <jobs_role>` prints): they make `levee_oxbow_cancel_job` and grant it to the app's role; until
  then `IJobs.CancelAsync` is refused, saying so.
- **An implementation of `IJobs` of the app's own (a test's fake) adds `CancelAsync`.**
- **Upgrade every process that works a queue before a write cancels a job:** an earlier one can run again a job a rescue
  let go before its cancel committed.
- **A job queued before the upgrade is cancelled by the platform's write alone**, unless it's a process (cancelled from
  the scope it was started in) or an unsealed operation's job with a declared discard (from the scope that keeps): what else was
  queued then records no scope it was authorized in.
- **The owner upgrades the schema, then the grants, before a polled source's Host starts on 0.11.0** (`LeveeSchema.Upgrade`,
  then `LeveeSchema.Grants`): a poll's fan-out takes the lease a running poll is held to and the cursors it listed, and a
  Host that polls doesn't start on an inbox without it. A node still on 0.10.0 fails its fan-outs once the schema is
  upgraded, and polls nothing until it's replaced; one on 0.11.0 polls every connection.
- **Every `Acts.ByKey` action's key changes once.** The vendor is sent a key made of the send id and the operation's scope,
  so a send made before the upgrade and sent again after it is a new act at the vendor. To upgrade without that, set
  `ProviderOptions.UnscopedKeys = true` where each keyed provider's options are set, deploy, then switch: pause what decides
  keyed sends, let every started send finish, reconcile or retire every intent already sent that could be sent again (a
  failed job, an operator's rerun), set it off on every node, resume (docs/providers.md, "Upgrading to scoped keys").
- **The owner upgrades the schema and grants** (`LeveeSchema.Upgrade`, then `LeveeSchema.Grants`): a Host with a keyed
  action, its keys scoped, doesn't start until `levee_vendor_key_secret()` is there and granted.
- **A keyed SDK call hands the SDK the key its call is handed:** `SendAsync(async (key, t) => await sdk.ChargeAsync(..., key, t), sendId, ct)`,
  in place of the send id.
- **An adapter's test reads the send id as `VendorSend.SendId`;** `VendorSend.Key` is what the vendor read. A test sending a
  keyed action with neither `AddLeveeVendorWire` nor `AddLeveePostgres` registers no secret, and its send is refused: register
  the wire.
- **A fixture that names no `Image` runs the app's `<LeveeDevPostgresImage>`**, where it ran `postgres:17-alpine`: an app
  that names one for `dotnet levee dev` and wants its tests elsewhere sets `LeveePostgresOptions.Image`. The property is
  read from the Test project's evaluation, so one named in a Host's project alone moves to `Directory.Build.props`.
- **A fixture on Postgres before 16 is refused as its container starts** (Levee's schema never ran there): an image the
  fixture names, or `<LeveeDevPostgresImage>`, moves to 16 or later.
- **Run Levee's schema upgrade for drains to read by passes** (`migrationBuilder.UpgradeLeveeSchema()`,
  `LeveeSchema.Upgrade(schema)`, or what `dotnet levee db schema` prints): it adds the pass's columns to
  `levee_event_cursor` and, last, the trigger that holds them. Until then a drain reads as before, below the oldest running
  transaction. The drain's role needs no grant again.
- **Going back to an earlier Levee, let a 0.11.0 worker end each drain's pass first:** an earlier worker that takes a
  drain in the middle of one is refused before it delivers anything. Clearing a pass by hand delivers it again from its
  start, regrouped: the owner, holding the drain's lock (events.md, The cursor), clears it whole in one statement,
  `update levee_event_cursor set pass = null, pass_txid = null, pass_id = null, pass_pending_txid = null,
  pass_pending_id = null where drain = '<drain>'`; the table refuses clearing `pass` while a position or a batch of it is
  left.
- **A drain's `BatchSize` under one is refused as the app starts.**
- **Hold a socket only once every process that works its source's delivery queue runs 0.11.0:** the owner upgrades the
  schema and grants, then those processes, then the Host that holds the source. A worker from before 0.11.0 takes a
  socket's delivery for a webhook's, and settles it `inbound.binding_changed` where its connection has no webhook key.
- **Levee's schema of 0.11.0 keeps connections' OAuth grants:** `migrationBuilder.UpgradeLeveeSchema()` as the owner, then
  Levee's grants. Nothing uses them until a provider authenticates by a connection's consent; a Host that has one doesn't
  start before both have run.
- **Levee.EntityFrameworkCore takes `Microsoft.AspNetCore.DataProtection`** (it took its abstractions), so a grant's key ring
  is checked as the Host starts; `Microsoft.Extensions.Hosting.Abstractions` moves to 10.0.15 with it.
- **An app scaffolded before answers a caller who isn't signed in 403 `access.unconfigured`** on its members'
  operations, where `new` now answers 401, and a member of another tenant `access.unconfigured`, where it now answers
  `access.denied`. To take the same: in the app's `AccessPolicy` (the Host's, or the Composition project's), after the
  member's grant, add `(var access, AnonymousPrincipal) => Error.Unauthenticated(...)` and
  `("member", Member) => Error.Forbidden("access.denied", ...)`, declare it (`[Refuses("access.denied",
  "access.unconfigured")]`), then `dotnet levee catalog --write`
  ([decision](docs/decisions/the-scaffolds-policy-answers-no-caller-401.md)).

### Levee
- **A delivery's binding is held through the jobs its handlers enqueue and the processes they start**, as they run:
  what their handlers or steps send, a job they enqueue next and a discard of their end included, refused
  `scope.violation` outside the scope, partition, parent or platform level the delivery was accepted under
  ([guide](docs/inbound.md#processed-as-the-connection),
  [decision](docs/decisions/a-deliverys-binding-held-through-its-jobs-and-its-poll.md)).
- **A poll's hook is held as a delivery's hook is:** a Composition service it calls that sends as its own is refused
  before that send runs, and so is one from a task a delivery's or a poll's hook left running
  ([guide](docs/inbound.md#polled)).
- **`IJobs.CancelAsync(jobId, ct)`:** a job or a process cancelled by the write that makes it pointless, from that write's
  handler and committed with it: one waiting never runs (`JobCancelled.Waiting`), a running one's cancellation token is
  signalled on whichever node runs it once the write commits (`JobCancelled.Running`). Held to the jobs of the write's
  own scope, as each was authorized; another scope's answers `JobCancelled.None`
  ([guide](docs/jobs.md#a-job-cancelled-by-a-write), [decision](docs/decisions/a-running-job-cancelled-by-a-write.md)).
- **A node that dies mid-poll no longer stops its source being polled for up to an hour (since 0.9.0):** a polled
  source's fan-out is unique within its `every`, not for as long as one runs, so one stranded `running` by its node's
  death no longer blocks every later one until Oxbow rescues it (an hour by default). A connection whose poll was
  stranded the same way is polled again once that poll's lease lapses, not once it's rescued; still never by two at once.
  Two fan-outs that overlap sweep only a cursor that hasn't changed since they listed, never one a later poll made.
- **A Test project carries `<LeveeDevPostgresImage>` into its run** (its runtimeconfig), where `LeveePostgres` reads it.
- **`IAdmission.ListsAsync` and `ListingContext`:** an admission leaves out of a listing (`GET /ops`, MCP's
  `tools/list`) what it would refuse the caller whatever the input (a suspended tenant's key, an operator no longer
  kept). Asked once per listing with every operation the policy listed, all admissions in one read-only unit of work at
  the caller's own scope, so a long catalog is one transaction; nothing opens where no admission answers. It only hides:
  a call is judged as before ([decision](docs/decisions/a-catalog-listed-through-the-apps-admission.md)).
- **`[Adapter(TakesCredentials = true)]` and `ICredentialHandover`:** a sealed credential handed to what isn't an HTTP send
  (a CLI's environment, a socket's handshake), in the marked adapter's own call, the members it uses selected and judged
  first: in a process's long step by its row's key, read as the step's caller in a short transaction of its own that holds
  the run's attempt and the table's isolation and has ended before the adapter uses it, handed only to that step's adapter
  while it runs; in an `External` operation's handler, as that operation loaded it. Told to `ICredentialOpenings`, whose
  `CredentialOpening` names the `Adapter` and the long `Step`. A long step's result that carries a handed secret is refused
  before it's recorded ([decision](docs/decisions/a-credential-handed-to-what-isnt-http.md)).
- **`InboundSignatures.Ed25519`:** a vendor that signs with Ed25519 (Telnyx, Discord's interactions) verified over its
  timestamp, its separator and the raw body, `Ed25519(envelope, material, now, signatureHeader, signatureText,
  timestampHeader, separator, tolerance)`, in a window (5 minutes unless given another), any of the connection's public
  keys verifying while one rotates, a key that isn't one matching nothing; `Ed25519(publicKey, signature, parts)` for a
  message built otherwise. `InboundSignatureText` says how the vendor writes its signature (base64 or hex), and
  `InboundKeyText.Hex` reads a public key issued as hex. .NET has no Ed25519, so core verifies with its own, verification
  alone, held to RFC 8032's vectors and Wycheproof's corpus and as strict as libsodium, with no package
  ([decision](docs/decisions/ed25519-webhook-signatures.md)).
- **A vendor's socket held open, by one node at a time:** `o.HoldFrom<TRoot>(where)` and `o.HeldBy<TPort>(term, queue)` on
  `AddLeveeInbound`, `TPort` a port of the app's over `IInboundSocket`, marked `[Port(RunsLong = true)]`, whose adapter
  connects with the connection's credential (`ICredentialHandover`), hands each envelope to `InboundSocket.AcceptAsync`,
  acknowledged only once it's kept, and reconnects until its term ends. A supervisor starts, replaces and succeeds holders,
  each a long step on the holders' own queue, and sweeps claims no root names. Registration refuses a socket from settings,
  one named by its body's hash, a port not marked to run long, a term outside a minute to a day, and a holders' queue any
  source delivers on; a Host whose socket port isn't bound, or whose root is isolated under a parent, doesn't start
  ([decision](docs/decisions/a-vendors-socket-held-for-a-term.md)).
- **A held socket's long step is handed its own connection's credential alone:** asking for another's is refused.
- **`[Port(RunsLong = true)]` and `ProcessContext.LongStepAsync<TPort, T>(name, run, ct)`:** a process's
  step that runs for minutes outside the platform (a CLI, a build, a model's loop), outside any transaction, its adapter
  resolved for the step alone and disposed as it ends, the run kept alive as it goes and cancelled with it, rescued from a
  dead node, its result recorded and replayed as a step's is. What it changes in the platform is still an operation it
  sends. It refuses, before it acts, a start inside an operation's call, a port not marked to run long (a set, a
  repository) and a result declaring a `[Secret]`, sealed process or not
  ([decision](docs/decisions/a-step-that-runs-for-minutes.md)).
- **A user's consent, kept for the connection:** `OAuthGrant`, a value of the app's connection aggregate made with
  `OAuthGrant.New()` as the row is (a `uuid` column `AddLeveeConventions()` maps), whose tokens Levee keeps sealed in its own
  store, never on the row. A grant replaced, or its row removed, is disconnected in the same operation, or the save is
  refused; a row made again under the same key starts with no consent.
- **`provider.consent_required`** (the connection's grant can't be sent with: never consented, disconnected or spent) and
  **`provider.consent_superseded`** (a code delivered before, or a consent changed during the call).
- **LEVEE150, LEVEE151:** a refresh token or an authorization code exchanged by a form of the app's is refused; Levee
  exchanges both.
- **A delivery from a vendor's socket held open is processed as a poll's is**, with its connection's root and `where`
  but no webhook key.
- **An `OperationFailedException` a handler lets go is its result**, held to its contract and rolled back as a returned
  failure is, and a subscription's handler that throws one ends with its error, held to its contract, rather than `internal`.
- **A node that dies mid-supervision no longer holds up its held sockets' replacement:** a held source's supervisor is
  unique within a lease, not for as long as one runs. A supervisor stranded `running` by its node's death blocked every
  later one until Oxbow rescued it (an hour by default), so a dead holder's connection waited that long to be held again,
  not a lease.

### Levee.EntityFrameworkCore
- **`HoldAggregates<TContext>` builds the model from the context's design-time factory** in its assembly, so a
  column a provider plugin maps (pgvector's `UseVector`) no longer stops the migration that holds the aggregates. A
  context with no factory is built on the bare provider as before; one whose model needs a plugin is refused, naming the
  factory as the fix ([guide](docs/postgres.md#migrations),
  [decision](docs/decisions/aggregates-held-on-a-model-with-a-provider-plugin.md)).
- **`levee_vendor_key_secret`:** made once with the schema, read by the runtime role through `levee_vendor_key_secret()`
  alone; a start check for a Host with a keyed action.
- **A long step's handover reads its one column as the step's caller**, the table held for share and its isolation proven
  (Levee's own policies, `EnablePlatformOnly`'s included) in that transaction.
- **`levee_event_cursor` keeps a drain's pass** (`pass`, `pass_txid`, `pass_id`, `pass_pending_txid`, `pass_pending_id`),
  its trigger refusing a worker from before 0.11.0 while one is open, as `levee_event_replay_take` does; a 0.11.0 worker's
  replay waits on a pass's batch in flight.
- **The inbox holds a socket's term:** its claim's end of term (`held_until`), no lease live past it, a fence its
  credential's read holds, and the supervisor's due holders and sweep; an inbox from before it doesn't start a Host with a
  held source.
- **The grant store's read says whether a refresh token is kept, and a grant with none is retired once it's refused or has
  ended; a refresh's end says whether the consent changed since its claim:** `levee_oauth_grant_read`,
  `levee_oauth_refresh_begin` and `levee_oauth_refresh_end` change in place within 0.11.0's schema.
- **Connections' OAuth grants, kept between nodes:** `levee_oauth_grant` and `levee_oauth_code`, which the runtime role
  holds no privilege on, reaching them only through Levee's writers, each held to its transaction's scope and refusing a
  platform's or a parent's. Every token is sealed under the app's Data Protection key ring before the store sees it,
  bound to its database, row, scope, provider, consent and part. A consent's generation only grows; a refresh is claimed
  and committed before anything is exchanged and ended only under its live claim, so a lease that ran out writes nothing
  and its refresh token, which may have reached the vendor, is never handed out again; an authorization code is recorded
  as spent before it's handed over, and its consent's end is fenced by any newer consent or disconnect; a disconnect
  commits or rolls back with its operation's write.
- **A Host keeping grants starts only on what keeps them:** Levee's schema of 0.11.0 and its grants, the runtime role
  reaching neither table nor in a predefined role that reads every table; a key ring that's Data Protection's own and seals
  what it opens; and, outside Development, the ring kept in a repository every node reads, under an application name of
  the app's, not its directory.
- **The inbox keeps a vendor's socket held open by one holder at a time** (what a held connection, Slack's Socket Mode or
  Discord's gateway, is accepted under): `levee_inbound_socket` keeps each connection's claim and the cursor its envelopes
  committed, and `levee_inbound_socket_accept` keeps envelope after envelope under one claim, each with the root held, as
  a webhook's delivery is kept. A successor takes the claim over once the accepts in flight under it commit; from then a
  superseded holder's accept keeps nothing and is answered nothing it could acknowledge, a duplicate included. A
  delivery's `via` admits `socket`, processed with its root and `where` but no webhook key. The next
  `LeveeSchema.Upgrade` and grants install it; a Host with a held socket's source doesn't start until both have run.
- **A grant is its row's:** on a root every subscope of a partition shares, one consent is sent from every subscope and a
  disconnect or replacement in any holds in all (each subscope kept a grant of its own). A grant on a root that isn't
  isolated by scope or by partition, or asked from a scope spelled other than the row's owner, is refused. A row handed
  another row's grant value is removed or regranted only once its own grant is disconnected.
- **The grant store's answers are a closed type:** `levee_oauth_grant_decide`, answering `levee_oauth_verdict`, replaces
  `levee_oauth_grant_read`, `levee_oauth_refresh_begin` and `levee_oauth_refresh_end`, and the consent and disconnect writers
  take the row's table, key and grant; within 0.11.0's own schema, so nothing upgraded from 0.10.0 changes.

### Levee.Oxbow
- **A job or a process a delivery enqueued or started keeps the delivery's binding**, in its envelope and its end.
- **A job's row keeps the scope it was authorized in** (`levee:target`): an operation scoped by its input, or the
  platform's job enqueued from a tenant's write, is where its input or its target points, not where its enqueuer was.
  A job runs only there: one whose row says otherwise is refused, not run.
- **A job a rescue let run again before its cancel committed isn't run:** it ends cancelled.
- **A drain isn't held back by a transaction held open:** it reads in passes, each up to a snapshot it takes as it opens,
  and a transaction running then (a job's handler waiting on a vendor under its attempt's lock) is read by a later pass
  once it commits, never skipped. `levee.events.held` stays 0 once the schema is upgraded
  ([decision](docs/decisions/a-drain-not-held-back-by-a-vendors-wait.md)).
- **A held socket's supervisor and holders:** a periodic job per held source on its delivery queue, and a job per
  connection's term on its holders' queue, alive by its long step's heartbeat.
- **A process's long step heartbeats as often as Oxbow writes one** (a tenth of `RescueStuckJobsAfter`, at most every 30
  seconds), and is handed the run's token whatever the process passes.

### Levee.Client
- **`SendAsync(operation, key, ct)` sends a write under the caller's own idempotency key**, kept across its retries, so
  a write resent after its answer was lost gets the first one's. A key a header can't carry intact, or any key on a
  client with `IdempotencyKeys` off, is `idempotency.invalid_key` before it's sent.

### Levee.Web
- **A fragment is held by the web's sign-in as a page is.** A session that ends on a fragment's request (its refresh
  refused, its lifetime over, its cookie no longer holding, or no access token in it) sends the browser to sign in again
  and back to the page it was on, as the page's own request does: htmx is answered 401 with `HX-Redirect` to
  `/_levee/sign-in?returnUrl=<the page>` (`LeveeSignIn.SignInPath`, mapped by `MapLeveeSignIn`), where it was told to
  reload with the cookie already cleared and so showed the page as no one. A live page's stream opened on an ended
  session is answered `levee:sign-in`, and its recheck 401 with where to sign in, on whichever replica it lands; the
  runtime goes there and back. A refresh answered with no access token ends the session rather than send it on as no one
  ([decision](docs/decisions/a-fragment-held-by-the-webs-sign-in.md)).
- **A live page's push carries a token that holds.** Under `AddLeveeSignIn`, a stream pushes nothing once its session's
  token is due a refresh it can't make: it ends there, the browser opens it again, its request refreshes the session, and
  the page is brought up to date. It used to push with the token it opened with until the platform refused it and closed
  the stream for good.
- **A form sent again after its answer was lost gets the first answer:** `HxForm` carries an idempotency key, kept
  across its own 422, and a signed-in visitor's post sends its writes under it, with no change to the post fragment.
- **A signed-out visitor's write through a web is no longer refused:** the web's `LeveeClient` sends it with no
  idempotency key, which the platform refuses from an anonymous caller (`idempotency.invalid_key`), and sends it once,
  never retried; a signed-in caller's write still carries its key and is retried under it
  ([decision](docs/decisions/a-signed-out-visitors-write-goes-with-no-key.md)).

### Levee.Http
- **An idempotency key for a vendor account several tenants share:** two tenants' equal send ids reach the vendor as two
  keys, an HMAC of the send id and the scope under the installation's secret, a 36-character UUID that says nothing of
  either; one send id in one scope is one key on every node, run and release. A key in a body's member is carried there by
  Levee, every other byte as written. `ProviderOptions.UnscopedKeys` keeps keys as before for an upgrade's deploy.
- **A send id that isn't well-formed text is refused** by `WithIdempotencyKey` and the SDK's keyed `SendAsync`
  (`ArgumentException`): an unpaired surrogate is written as U+FFFD, so two such send ids would be one key.
- **OAuth's authorization-code and refresh-token grants:** `AddLeveeAuthorizationCode<TSettings>(s => new AuthorizationCodeClient(...))`
  on a provider; the adapter takes `AuthorizationCode<TClient>` to `ConsentAsync` (the code recorded spent before it
  leaves, so a callback delivered twice exchanges it once) and `DisconnectAsync`, and sends
  `WithCredential(ProviderCredential.Granted(connection.Grant))`. Every send reads the grant from the store; an ended or
  refused token is refreshed by one node at a time, its claim committed before the form leaves and ended on no caller's
  time; a 401's retry is under the consent the call read, or not sent. A refresh that may have reached the vendor with no
  usable answer is spent, never sent again. The token endpoint's pipeline is Levee's alone, its transport reusing no
  connection and answering no challenge, and held to the origin the Host started with: settings that move it are refused
  before a code or refresh token is spent.
- **Levee's start checks run where a provider keeps grants** whether or not `AddLeveePostgres` registers its runner.
- **A vendor's SDK on a provider's pipeline:** `ProviderClient<T>.Transport()` is handed to the SDK (its `HttpClient`, or
  returned from its HTTP client factory, as AWS's asks), and each SDK call is made in an action,
  `SendAsync(t => <the SDK's call>, ct)`, or `SendAsync((key, t) => <the SDK's call with key>, sendId, ct)` where it's keyed,
  the SDK handed the key Levee makes of the send id: its one request has the
  provider's timeouts, retries, failures, billed record and logs. Whatever Levee doesn't answer is handed back to the SDK
  to read, its trailers included; a 401 is `provider.credential_refused`, a redirect `provider.unexpected_response`. A request outside any action,
  a second in one call (the SDK's own retry), or an SDK call of an `Acts.Once` action is refused before anything leaves
  ([decision](docs/decisions/a-vendors-sdk-on-a-providers-pipeline.md)).
- **An answer to HEAD keeps its `Content-Length`**, past `MaxAnswerBytes`: it's the object's, not a body.
- **`StreamAsync<T>(request, ct)`: a vendor's answer read as it arrives**, its server-sent events each read into the
  vendor's record, answered as a `ProviderStream<T>` to enumerate once. `StreamAsync(request, read, ct)` with
  `reply.Events(e => ...)` reads events by name, each answering an `EventRead<T>`: an item (`e.Read<T>()`, with `Map` and
  `Bind`, or `EventRead<T>.Item(value)`), `e.Skip()`, `e.End()`, or a failure, any `Error` (`e.BrokeOff(why)`,
  `e.Unexpected()`); `e.DataIs("[DONE]")` compares a sentinel, and `endsWithEvent: true` is for a vendor that always ends
  with a last word.
- **A streamed answer is sent again only before its first byte**, by Levee's retries, a handler of the provider's or a
  credential had again alike, then held to `ProviderOptions.StreamIdleTimeout` (30 s)
  and `MaxStreamBytes` (16 MiB) in place of the call's total timeout and `MaxAnswerBytes`, which still bound its refusals.
  It asks for `text/event-stream`. A failure mid-stream is thrown as `OperationFailedException` with Levee's code
  (`provider.unavailable` for a break, a silence or a cut-off; `provider.unexpected_response` past the cap or for an event
  its read refuses). Its call's span and log carry its events and bytes, never its data.
- **A read that opens a stream's events and answers something else is refused** at run time: nothing would read them.
- **An attempt is a call's one hand-off where its action may not be sent again:** a billed action and one done once are
  retried only before the wire, and a handler that hands one attempt to the wire
  twice is refused there; what's read whole, a streamed answer, a request someone else built and what each send did at
  the wire are one send path's, settled before streaming, a vendor's SDK and OAuth's grants build on it.
- **Whether a connection's OAuth token may be sent is one decision, the store's:** every send, wait, 401 retry and refresh's
  end is decided with the grant held, against the consent the call holds and the grant's state, and a send carries only a
  token the store chose. Each attempt is asked again as it's handed to the wire, a retry's included, so a reconnect or a
  disconnect committed before then holds for it on every node. A refresh's end the store never answered sends nothing
  (it sent the former account's token after a reconnect); a disconnect after a call read the grant answers
  `provider.consent_superseded` on every node (it answered `provider.consent_required` on another); a refresh claimed as a
  call runs out is ended on its own, the call answering `provider.unavailable` on time and the next sending what it got.
- **Whether an attempt may go on the wire is decided once, directly before the transport,** from what the call holds:
  past any handler of the provider's or wrapper of its primary handler, a request leaves only within its attempt and its
  call, before its total timeout, its attempt's and its job's deadline on the provider's clock (a timer that hasn't fired
  yet no longer lets it through), uncancelled by its caller whatever token a handler forwards, and never once its
  streamed answer's first bytes arrived, which is now told there, so a wrapper of the primary can't send an opened stream
  again. A handler that sends after its attempt or call returned, hands a call to Levee's retries twice, or sends
  synchronously is refused before anything leaves; a refusal of the credential is sent again only where the vendor
  answered it at the wire ([guide](docs/providers.md#what-an-attempt-is)).
- **An SDK's request is held to its action:** sent under the action's cancellation and ended with it whatever token the
  SDK passes, refused once its call's total timeout has run, and its answer handed back keeps the request it made
  (`RequestMessage`) ([guide](docs/providers.md#a-vendor-reached-by-its-sdk)).

### Levee.Mcp
- **`tools/list` asks the caller where only an admission answers listing**, and answers `cacheScope: private`, as it
  does where the policy answers it.

### Levee.Cli
- **`dotnet levee dev` gives each Host and the Tool every listening Host's URL as `Levee:Hosts:<Host>`** (the variable
  `Levee__Hosts__Api`), its own included, beside every web's `Levee:Webs:<Web>`, chosen as a web's is: where it listens
  this run, else where dev last gave it, else its `launchSettings.json`'s, unless dev gave that port to anything else. A
  gateway calling the API, or a worker calling the platform, reads it instead of a port typed into its settings
  ([decision](docs/decisions/dev-gives-each-host-every-hosts-url.md)).
- **An `--acts once` adapter's scaffolded test holds on a loaded machine:** its `Calls:TotalTimeout` is 2 seconds, not
  0.2, and it waits 2.1 before sending again. Its second ask must land inside the first's whole timeout from the
  hand-off to be in flight; a stall of a fifth of a second between the two asks took it past, so its read found none and
  it sent again, failing the test now and then. Levee kept its promise each time.
- **`generate adapter` refuses a port method answering a stream** (`Task<Result<IAsyncEnumerable<T>>>`), naming the
  hand-written shape (an action answering `ProviderStream<T>` from `StreamAsync`), where it wrote an action answered
  whole, which would wait out the vendor and read the stream at once.
- **`generate operation --result` takes C#'s keyword for a scalar** (`int`, `string?`, `IReadOnlyList<long>`,
  `IReadOnlyDictionary<string, decimal?>`), declaring nothing for it; a lowercase name that isn't one, a keyword given
  type arguments and a type nullable twice are refused.
- **`new`'s scaffold answers a caller who isn't signed in 401 on what needs one, and a member of another tenant 403
  `access.denied`**, its `AccessPolicyTests` holding both
  ([decision](docs/decisions/the-scaffolds-policy-answers-no-caller-401.md)).
- **`new --web` installs the webs' packages before its build** where Node.js runs Vite and pnpm (or corepack) is there,
  as `dotnet levee dev` installs them, so the first build holds their scripts to the rules rather than warning they
  didn't run.
- **`new`'s next steps name `dotnet levee dev`** to run the app, with a web or without, not `dotnet run`.

### Levee.Testing
- **`VendorSend.SendId`:** the key the action was handed; `AddLeveeVendorWire` registers a fixed secret for an adapter's test.
- **`LeveePostgres` on the app's development Postgres:** `LeveePostgresOptions.Image` defaults to the image
  `dotnet levee dev` runs, so an extension the app's image carries (pgvector) is there in its tests
  ([the decision](docs/decisions/tests-on-the-apps-dev-postgres.md)).
- **An image on Postgres before 16 is refused as its container starts**, naming where it was named, rather than failing in
  Levee's schema.
- **`VendorSocket`:** a vendor's push socket faked on loopback, for an app's socket adapter's test: started alone
  (`VendorSocket.StartAsync`) for its Host's holders to run on their own, or registered (`services.AddLeveeVendorSocket()`)
  for a test to hold a connection's term itself (`HoldAsync`), playing the vendor on each connection the adapter opens.
- **`AddLeveeVendorWire("<provider>_authorization_code")`** fakes a token endpoint a user's consent is exchanged at.
- **`VendorWire.Streams(status, events => ...)`**: a streamed answer faked, `Event(record, name)` or `EventData(json, name)`
  in order, then its end, `BreaksOff()` or `GoesIdle()`; its status credited as any answer's (LEVEE127).

### Levee.Analyzers
- **LEVEE004 refuses SQL that sets `levee.job_bound`**, the binding a job's end keeps.
- **LEVEE022 refuses SQL that calls `levee_<prefix>cancel_job`:** a job is cancelled through `IJobs.CancelAsync`, from a
  write's handler. LEVEE117 and LEVEE018 name cancelling among what a check doesn't do and what `IJobs` does.
- **LEVEE152:** a credential is handed only to an adapter marked for it: `ICredentialHandover` taken in its constructor,
  handed to itself (`this`) into its own code, never made a delegate.
- **LEVEE153:** what's handed stays in the call it's handed to: never returned, kept beyond its body's locals, handed to a
  delegate it didn't make, or put in an error or an exception.
- **LEVEE142** holds `IInboundSocket` as it holds a port marked to run long: never held or called outside a long step.
- **LEVEE142:** a port that runs long is called only from a long step, with the token it was handed, which a helper it's
  handed to is handed beside it: held nowhere (a
  member, a local, a lambda's or local function's capture, a factory's answer, a locator, an adapter made by hand), never
  made a delegate.
- **LEVEE143:** a long step calls a port marked to run long through an adapter of its own (no set, repository, singleton,
  shared adapter or hand registration), directly, from a process no other project derives from; the catalog publishes its
  result for `levee diff`.
- **LEVEE144:** a long step's result carries no secret.
- **LEVEE023 allows the transport handed straight to a vendor's SDK and nothing looser**: kept, used or handed to anything
  else it's refused. An SDK call is a send, held to an action, its key to the key language, never `Acts.Once`, and
  `Error.Unavailable` in it only with the vendor's wait.
- **LEVEE023 holds a streamed answer's events to the vendor's records** (`StreamAsync<T>`, `reply.Events<T>()`,
  `ProviderEvent.Read<T>`), and an event's read, with a message of its own, to answering a vendor's break with
  `e.BrokeOff(...)`, not `Error.Unavailable`.
- **LEVEE023 finds a send by the action the compiler names**, not by the name `SendAsync`, so a send of another shape is
  held the same, and its message names the method called; a vendor's body is a send's that reads a 2xx as its record.
- **LEVEE127 credits a status a test answers on a vendor's wire by any of the wire's ways of answering**, not by name.

### Docs
- [Jobs & processes](docs/jobs.md#a-job-cancelled-by-a-write) gains "A job cancelled by a write"; `docs/Examples` keeps
  a reminder's job and cancels it when the reminder is called off. [Security](docs/security.md) says what the app's role
  may cancel.
- [What a caller is shown](docs/security.md#through-the-apps-admissions) has an admission's listing; the operator
  admission in [Postgres](docs/postgres.md) answers it.
- [A tenant's vendor connection](docs/connections.md#handed-to-what-isnt-http) shows a credential handed to a CLI from a
  long step, and from an `External` operation's handler.
- **[Signed with Ed25519](docs/inbound.md#signed-with-ed25519):** a Telnyx source and its registration, Discord's
  interactions as a hand-written route, and a source tested against a vector signed apart from the app where the vendor
  publishes none.
- [Webs](docs/web.md#signing-in) says what each request is answered when its session ends, and
  [Live pages](docs/web.md#live-pages) that a push carries a token that holds.
- [A vendor's deliveries](docs/inbound.md#a-held-socket) shows a socket held open, and [Testing](docs/testing.md) its fake.
- [Jobs](docs/jobs.md#a-step-that-runs-for-minutes) shows a step that runs for minutes: the port, the process, the CLI's
  adapter, and what it does when rescued or cancelled.
- [Vendor calls](docs/providers.md#a-vendor-reached-by-its-sdk) shows S3 reached by AWS's SDK.
- [Vendor calls](docs/providers.md#a-streamed-answer) has a streamed answer: its send, its bounds, its failures and its test.
- [Clients](docs/clients.md#a-typed-client) says what a caller's key answers and refuses;
  [Failures and 422](docs/web.md#failures-and-422) what a form sent twice gets, and a button's.
- **[Roadmap](docs/roadmap.md#0120):** 0.12.0 takes what 0.11.0's release audit left for a design of its own: LEVEE142
  held to every way a long step's port is reached, a live push held to the session as it is now, and an authorization
  code exchanged exactly as registered.
- **The brief, tightened:** the same shapes, conventions and fixes in fewer words (each need's shapes, the rules'
  fixes, the error codes, the shape of an app, an operation's path and every kind of failure), its introduction a
  line a paragraph, leaving room under its size and its index's for what's next.
- [Vendor calls](docs/providers.md#what-an-attempt-is) says what a call and an attempt are, and who sends one again.
- **A release's site links main's files on GitHub at its own tag**, as its relative links already did: its quickstart's
  changelog, its roadmap's earlier releases.

### Repository
- **The grant ledgers' conformance kit** (`src/Shared/OAuthGrantLedgers.cs`) checks every ledger Levee ships through what a
  send uses, on two nodes over one store: Postgres's across two hosts as the runtime role, and an in-memory one.
- **Tests that failed now and then under load hold what Levee promises, not a timing or a coincidence:** `LiveTests`
  answers a recheck as it's written, as a browser does, where an answer from the test's thread could miss the next 50 ms
  recheck, which rightly ended the stream unanswered. `SquadTests`' marked column and `PipelineTests`' two secret-input
  job tests look for the secret quoted, its quotes escaped or not, or the whole tax id, not for four digits that the hex
  of a tenant or an id beside it can hold.
- **`HeldSocketTests`' killed holder dies mid-supervision every run:** its supervisor is held waiting on the source's lock
  as its node is cut, so the replacement is proved with a supervisor left running, which CI hit only now and then.
- **A process cancelled mid-write is seen cancelled wherever it hears its token:** the cancel commits once the step's
  write does, so a run can hear it while that step's result is still being recorded, before its wait between writes;
  `JobCancelTests`' mid-write case asserted it was heard only in that wait, and failed now and then under load. Levee
  kept its promise each time: the cancel waited for the write, and the run ended cancelled without sending its second.
- **A provider test hears only its own trace's spans:** the provider and vendor-trace tests that listened to every span
  of Levee's (and asserted one by name) took a span of another test running at once; each now holds to its own root's
  trace, as `Traced` does, so `Levee.Tests` no longer fails now and then on a span that isn't its own.
- **A trial runs in fresh `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH` and `DOTNET_CLI_HOME`** ([releasing](RELEASING.md)):
  the SDK's tool-resolver cache otherwise runs a local build of the version a published trial is of.
- **An upgrade from 0.10.0 is tested:** `ReleaseUpgradeTests` brings what v0.10.0's CLI printed (`db schema --jobs`,
  `db grants app --jobs-role jobs`, `db drain drain`) up to this release's installation, and a drain started on it reads
  past a running transaction once upgraded, as the role 0.10.0 granted.

## 0.10.1 (2026-12-08)

What agents working in parallel hit first: branches that each add an operation conflict in `catalog.json` as lines,
though not as a catalog. `dotnet levee catalog merge` is git's merge driver for it, merging entry by entry and stopping
where the two sides can't both be kept, set up once per clone; `check` on the merged result holds what no merge of the
file can see.

**Upgrading:**

- **catalog.json merges entry by entry, once a clone opts in:** add a line per published catalog to the app's
  `.gitattributes` (`src/<App>.Host/catalog.json merge=levee-catalog`), and run
  `git config merge.levee-catalog.driver "dotnet levee catalog merge %O %A %B %P %L"` once per clone, with the tool the
  repository pins at 0.10.1 or later. Without it, git merges the file by lines, as before.

### Levee.Cli
- **`dotnet levee catalog merge <BASE> <OURS> <THEIRS> [PATH [MARKER-SIZE]]`:** git's merge driver for `catalog.json`, so branches that
  each add an operation between the same neighbours no longer conflict: it merges entry by entry (an operation, an
  event, a process, what's tested of each, the refusals every operation shares) and writes what `catalog --write`
  would. An entry both sides changed differently, an operation each side renamed its own way, or a shared type one side
  changed that the other's new entry carries as it was, is named and left unmerged as git merges its lines, with the fix: merge the code, take either side, then
  `catalog --write` ([Changes made in parallel](docs/clients.md#changes-made-in-parallel)).
- **`dotnet levee new` writes `.gitattributes`** with the Host's `src/<App>.Host/catalog.json merge=levee-catalog`,
  added to a repository's own, and its AGENTS.md says the clone's setup line.

### Docs
- **[Changes made in parallel](docs/clients.md#changes-made-in-parallel):** the driver's setup, at a repository's root
  and for an app in a directory of it, and why `check` has to run on the merged result before it lands: what the file
  doesn't show (a vocabulary term changed for a member only the other branch's new type has) merges clean and stale.
- **[Roadmap](docs/roadmap.md):** 0.11.0, what an app driving long-running work outside the platform still writes by
  hand: a running job cancelled by a write, a step that runs for minutes, a credential handed to what isn't HTTP, a
  vendor's answer streamed, a vendor's SDK on a provider's pipeline, a vendor's connection held open, OAuth's
  authorization-code and refresh-token grants; with what a consumer found still open that's small. 0.12.0,
  organizations and identity: membership at the parent level, sessions and keys, registered clients, and the inbound and
  data shapes still missing.
