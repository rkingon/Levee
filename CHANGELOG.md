# Changelog

## 0.0.1-alpha.6.13 (2026-12-05)

A fixture's database on a server the run shares, rather than a container of its own
([decisions](docs/decisions/a-database-per-fixture-on-a-shared-server.md), [guide](docs/testing.md#several-fixtures-one-server)).

**Upgrading:**

- **No schema of Levee's changes, and no fixture's behaviour:** a start without `Shared` has a container of its own, as
  before.

### Levee.Testing
- **`LeveePostgresOptions.Shared`:** a start gets a database of its own (`levee_<n>`, never reused in a process; its
  `Settings` name it) on a container the run's shared starts of the same image share, set up as every start is, and
  dropped when it's disposed. A container takes one setup or drop at a time, and a start that finds none free starts
  another; containers stay up for the run, and one whose setup failed takes no more starts. Roles are the server's,
  and the database is made from `template1`: a fixture that needs its roles or its image's own database to itself
  leaves it off. With `Database` named, refused before any container starts (`SharedNamedDatabase`).

## 0.0.1-alpha.6.12 (2026-12-05)

A sealed credential's open, answered: one that won't open, or whose key is out of reach, is a declared error the app maps,
never `internal`; HTTP Basic from two of its members; and every open told to the app
([decisions](docs/decisions/a-sealed-credentials-open-answered.md), [guide](docs/connections.md#where-its-opened)).

**Upgrading:**

- **No schema of Levee's changes.**
- **A send whose sealed credential doesn't open answers `provider.credential_unreadable`** (`Forbidden`, a 403, never
  retried), where it answered `internal`; one that opens without a member the send needs, or with one the wire can't carry
  (a control character in a header, a path segment of dots), answers it too. **One whose key the ring can't reach answers
  `provider.credential_unavailable`** (`Unavailable`, a 503, transient), where it answered a transient `internal`. Both are
  Levee's codes, declared by every operation: map them where the app maps `provider.credential_refused`. Nothing is
  recorded, exchanged or sent for either, as before.
- **A sealed header value with a control character but a tab is refused** at the send, where it was handed to the wire.
- **An exchange handed back the credential the vendor refused** is handed the one it handed in, sealed if it was, never
  the opened one.

### Levee
- **`LeveeErrors.ProviderCredentialUnreadable`, `LeveeErrors.ProviderCredentialUnavailable`:** a send's sealed credential
  answered, for every form (`Bearer`, `Basic`, `Header`, `Headers`, `Query`, `Path`, a connection's own client, a sealed
  credential an exchange hands back), before anything is recorded, exchanged or sent, and logged as its connection. A
  connection's own client is judged once per call, before any token is looked up; the ring's protector is made inside the
  judgement. The run-time checks `SealedUnreadable`, `SealedKeyUnreachable` and `SealedPartMissing` are gone, now answers.
- **`ICredentialOpenings`, `CredentialOpening`, `CredentialOpened`:** told of every sealed credential Levee opens or tries
  to, at a send and as a delivery is accepted, after it's judged: its root, schema, table, key, column and outcome, the
  send's provider, action, operation, scope and caller, or the delivery's source and caller; never the credential. Off the
  send's path, with none of its context, every hook in turn within `LeveeOptions.CredentialOpeningTimeout` (5 seconds); a
  hook that throws or overruns is logged.
- **A provider authenticated by its own client** refuses an action's credential before a sealed one is opened, and a
  connection's client moved off its registered resource before its credential is opened.

### Levee.Http
- **`ProviderCredential.Basic(sealed, c => c.Username, c => c.Password)` and `ProviderCredential.Basic(connection,
  username, password)`:** HTTP Basic (RFC 7617), encoded as it's sent; a username with a colon, or either with a control
  character, refused; an empty password sent as one.

### Docs
- **[A tenant's vendor connection](docs/connections.md):** Basic, the two codes, [who opened it](docs/connections.md#who-opened-it);
  [providers](docs/providers.md#failures) and [failures](docs/failures.md) list the codes. The example app logs each opening.
- **Decisions:** [answered](docs/decisions/a-sealed-credentials-open-answered.md),
  [judged before its send](docs/decisions/a-sealed-credential-judged-before-its-send.md) (held),
  [HTTP Basic](docs/decisions/http-basic-from-a-sealed-credential.md), [every opening told](docs/decisions/every-credential-opening-told.md).

## 0.0.1-alpha.6.11 (2026-12-05)

Inbound from a connection: a vendor's webhook key is a sealed credential on the connection's own aggregate, and Levee reads
the root, binds its deliveries where the row's isolation puts it, and opens its keys itself
([decision](docs/decisions/inbound-from-a-connection.md), [guide](docs/inbound.md#from-a-connection)).

**Upgrading:**

- **No schema of Levee's changes.** A webhook key moves into a `[Credential]` record on the connection's root, in two
  slots, by the app's own migration and backfill ([as a plaintext credential does](docs/connections.md#coming-from-a-plaintext-column)).
- **Switching a source from `Connect` to `ConnectFrom`** changes its deliveries' namespace and caller: those still
  pending are refused `inbound.binding_changed`, and the window a redelivery is a duplicate in starts again. Let them
  settle first. Each vendor's webhook URL names the root's key.
- **The access policy grants the new callers:** a `ConnectionInScope` or `ConnectionUnderParent` by its `Source`, or the
  system for a root every scope shares, as it granted the principal the app's `Connect` made.
- **LEVEE126** refuses a `Connect` that reaches Data Protection itself.

### Levee
- **`InboundOptions.ConnectFrom<TRoot, TKey>(keys, secret, text, where, account)`:** the connection is the app's aggregate
  root, its key the route's `{connection}`, its webhook keys `Sealed<TKey>` properties of it (two while a rotation
  overlaps), each a selection, its key member `[Secret]`. Levee reads the root in a read-only transaction of its own as the
  platform, one snapshot: the app's `where`, then the owner, the account and the keys' ciphertext straight from the row.
  The binding is proven from the table's policies (forced row-level security, exactly one of Levee's installers' sets of
  policies, their predicates and dependencies on Levee's own functions): `InScope` (a partition's never one of its
  subscopes), `UnderParent`, or `Platform`. The keys open only as a delivery is accepted, each under its own row's slot,
  into the `InboundMaterial` the source verifies with, cleared once it returns; a key the ring can't reach answers 503, one
  that won't open is left out (401 when none is left). Processing reads the root again, opening nothing. `InboundKeyText`
  (`Utf8`, `Base64`, `StandardWebhooks`) reads the key's text as the vendor issued it.
- **`InboundMaterial.Account`:** the root's vendor account, where one key signs several accounts' deliveries, for `Verify`
  to compare with the account the signed envelope names.
- **`ConnectionInScope` (an `IScopedPrincipal`), `ConnectionUnderParent` (an `IParentScopedPrincipal`):** a connection's
  deliveries' caller, sealed, made by Levee alone, its subject `connection/<source>/<schema>.<table>/<key>`, each part
  escaped, recorded as `SubjectKind.System` (no person's), and so is a job one of its writes enqueues, which keeps the kind
  without the system's authority; a root every scope shares runs as a `SystemPrincipal` named the same way.
- **Start:** a source connecting from a root its context doesn't map, a column it names unmapped, or a table not isolated
  as Levee's installers isolate one; or with no store of Levee's composed.
- **The acceptor:** a delivery's payload sealed inside the store's `try`, so a ring that can't seal answers 503.
- **One judgement of a sealed credential's open** (unreachable apart from unreadable, a payload holding a member that isn't
  text unreadable too), shared by a provider's sends and a webhook's keys.
- **LEVEE126, a webhook key the connection keeps is opened by Levee:** Data Protection reached inside the delegate assigned
  to `Connect`.

### Docs
- **[From a connection](docs/inbound.md#from-a-connection):** the key's record and its two slots, the registration, how
  Levee reads the root, what a vendor is answered, the three levels (a tenant's Acme events, an organization's texting
  line, the platform's accounts), a moved root and a key from settings. The example app's texts and scheduler connect from
  their roots; its hand-written texts route is gone, and [Security](docs/security.md#work-handed-from-a-parent-to-one-of-its-partitions)
  shows the inbox's.

## 0.0.1-alpha.6.10 (2026-12-05)

A tenant's vendor connection: the connection stays the app's aggregate, and its credential is Levee's value on it, sealed
where it's kept and opened only as an adapter sends it ([decision](docs/decisions/a-tenants-vendor-connection-kept-sealed.md),
[guide](docs/connections.md)).

**Upgrading:**

- **No schema of Levee's changes.** A connection's table is the app's, in its own migration; a credential kept in a
  plaintext column today moves to a sealed one by the app's own backfill ([the guide](docs/connections.md#coming-from-a-plaintext-column)).
- **The key ring now keeps data, not only jobs:** a Host whose model keeps a sealed credential doesn't start without a Data
  Protection key ring that seals and opens. Persist it, share it across every node under one application name, and keep
  every key it made: a credential whose key is gone doesn't open.

### Levee
- **A credential an entity keeps, sealed:** `Sealed<TCredential>`, set with `Sealed.Of(credential)` on a `[Credential]`
  record. `AddLeveeConventions()` maps it to a `bytea` of its ciphertext; the unit of work seals it as it saves, under the
  app's `IDataProtectionProvider`, bound to its database, the schema its table resolves to, its table, column and row key
  (one UUID the app assigns), each a part of its own, and binds it again as its entity loads, tracked or not, to the unit of work that loaded it. A value set from
  another row or column, or from a column read alone, is refused as it saves; one not yet sealed never reaches the
  database. The audit keeps `[secret]` for its column. Start refuses one in a complex value, on an entity of no table of its
  own or keyed otherwise than by one UUID the app assigns, and a model with one and no key ring, or a ring that doesn't open
  what it seals.
- **LEVEE125, a sealed credential is a record of secrets:** a `[Credential]` type is a sealed partial record of text, no
  member but its parameters, at least one `[Secret]`, no printing of its own, never also `[Settings]`; the build writes how
  it prints, its secrets as `[secret]`, and publishes it (`[assembly: LeveeCredential(typeof(...))]`) so a `Sealed<T>` of a
  record from another assembly is held to having been printed so; a helper generic over what it seals is judged where it's
  called, and `Sealed.Of` itself refuses a record Levee didn't print.

### Levee.Http
- **A sealed credential sent as its row:** `ProviderCredential.Bearer(sealed, c => c.Token)`, `.Header(sealed, name, c => c.Key)`,
  `.Headers(sealed, (name, c => ...), ...)`, `.Query(sealed, name, c => c.Key)`, `.Path(sealed, c => c.Key)`, each member named
  by a selection of one of the record's parameters, read from the opened record by name. Opened at the send, before its
  record, any exchange or the wire: only from a row, only in the operation that loaded it, never in the one that sealed it,
  only to the https origin its provider was registered with, and the same for one an app's exchange hands back. The billed send's record and span name `<schema>.<table>/<key>`. A key the ring can't reach now (its store, its KMS) answers `internal` and transient, so a job tries again; a credential that doesn't open, or opens
  without a member the send needs, answers `internal`, never transient, nothing recorded or sent.
- **A tenant's own OAuth client:** `AddLeveeConnectionClientCredentials<TSettings, TCredential>(s => s.TokenUrl, c => c.ClientId,
  c => c.Secret)`, sent as `ProviderCredential.ClientCredentials(sealed)`: Levee's client-credentials exchange per connection,
  its token kept per connection and per credential (`ClientCredentialsOptions.Connections`, 1000), never its secret; a 401
  had again once and the resend linked, as for the provider's own client. A provider has its own client or each
  connection's, never both.

### Docs
- **A tenant's vendor connection** ([guide](docs/connections.md)): the aggregate, its mapping and migration, intake with a
  `[Secret]` input and the first send as a job, the port and the adapter, a tenant's own OAuth client, where a credential
  opens, the key ring, and coming from a plaintext column. [Security](docs/security.md)'s redaction and trust tables, and
  [Vendor calls](docs/providers.md), point to it.

## 0.0.1-alpha.6.9 (2026-12-05)

A vendor account the platform itself holds (its CMS, its scheduler), its webhook kept and processed through the inbox as
the system ([decision](docs/decisions/a-vendor-account-the-platform-holds.md), [guide](docs/inbound.md#a-vendor-account-the-platform-holds)).

**Upgrading:**

- **The schema first:** as the owner, `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`), then the grants.
  A Host with an inbound source over an inbox from alpha.6.7 or alpha.6.8 doesn't start until it has run: the inbox's
  check that a delivery is bound to a scope or a parent gives way to one that admits the platform's, found by its
  definition whatever it's named, and a write's hold learns the platform's binding.
- **Then the workers:** upgrade every process that works a platform-bound source's queue before its vendor posts to it.
  An alpha.6.8 worker doesn't know the source, or binds it otherwise, and spends the delivery's attempts or refuses it
  `inbound.binding_changed`.

### Levee
- **A vendor account the platform holds:** `InboundBinding.Platform(namespace)`, for a `Connect` whose caller is a
  `SystemPrincipal`. Its deliveries are processed at no tenant's level: the hook's sends, and the jobs and streams their
  handlers enqueue and open, are held to `Platform` or `Unscoped` operations: refused `scope.violation` in a tenant's
  scope whatever the policy grants, and `scope.caller` at a parent's level, since the system is held to no parent; `levee_inbound_hold` holds each write to no scope, no parent,
  and the system. A platform-bound connection whose caller isn't the system throws as it's accepted
  (`Inbound.PlatformNotSystem`); one whose caller stopped being the system by the time it's processed is refused
  `inbound.binding_changed` before its hook runs. Listed and replayed by the platform alone.
- **A stream a delivery's handler opens as another caller is refused**, as a send already was: it would read outside the
  delivery's binding.
- **Start:** a Host with an inbound source refuses an inbox from before this release, naming `LeveeSchema.Upgrade`.

## 0.0.1-alpha.6.8 (2026-12-04)

A consumer's derived values: the three pieces every value computed from an aggregate needs, and a guide to building one
on them ([guide](docs/derived.md)); the value, its fingerprint and when it's stale stay the app's.

**Upgrading:**

- **Workers first:** upgrade every process that works a queue, and every one that may lead Oxbow's maintenance, before a
  producer sets `JobOptions.Timeout`: an alpha.6.7 worker ignores it and holds the job to the node's `JobTimeout`.

### Levee
- **A write held to a root it only read** ([decision](docs/decisions/a-write-held-to-a-root-it-only-reads.md)):
  `IReadVersionedOperation<TId>` (`ReadRootId`, `ReadVersion`), for a write derived from a root it doesn't change (a
  summary, a recompute). The root loaded at another version refuses the call `store.stale` before its handler goes on;
  as it commits, after its last save and before its audit, the root is locked `for share` and its `xmin` compared again:
  moved, gone or not the operation's scope's, the call is `store.stale` and nothing it wrote commits. A root the scope
  may read but not write (shared across scopes, a parent's rows), which Postgres won't lock `for share`, fails the call
  `internal`, not transient, with its fix, rather than `store.stale` every time. LEVEE114 holds it to declaring a write;
  start refuses an id that keys no root, or several, and a scope's operation held to a root on a table Levee's own
  policies share. No schema change.
- **A job's timeout** ([decision](docs/decisions/a-jobs-timeout.md)): `JobOptions.Timeout`, an `init` property, how long
  one run of an operation's job or a process may take before its token is signalled, in place of the node's
  `JobTimeout`; finite, a millisecond up to `JobOptions.MaxTimeout`, refused otherwise as it's asked, and a stored one
  outside that range read as none, logged once per job. Not part of what `Unique` compares. Oxbow's rescuer reads it
  too, so a dead run that never heartbeat is rescued once both it and `RescueStuckJobsAfter` pass.
  `ProcessContext.HeartbeatAsync` tells the queue a step that computes without sending is alive, so the rescuer doesn't
  take it; it doesn't extend the timeout.
- **A backfill a page at a time** ([decision](docs/decisions/a-backfill-a-page-at-a-time.md)):
  `ProcessContext.EachPageAsync(name, start, page, ct)` walks every root, each page a step (`{name}:1`, `{name}:2`, ...)
  sending an operation of the app's that reads the roots past the cursor and enqueues one job per root, answering an
  `IPageQueued<TCursor>` (`Queued`, `Next`, `Done`); it answers the total queued, or a page's failure. A run that ends
  between pages resumes at its next page and queues none twice, so a page's input is the same on every run (a value of
  the clock's or the deploy's is the process's input). A page that isn't done and doesn't move its cursor, compared as
  the contract writes it (a `byte[]` too), is thrown, naming the walk and the page, never the cursor. The rate is the
  queue's: `MaxWorkers` per node, Oxbow's `RateLimit` across them. No schema change.

### Docs
- **A value derived from an aggregate** ([guide](docs/derived.md)): the root that counts its own inputs, the quick value
  appended with the write and the slow one a process with a timeout, published held to the version it read; what a
  stale refusal means, the latest read by fingerprint rather than insertion order, and a new engine backfilled a page at
  a time. A recompute asks for an engine and policy, and records its value with the ones that computed it, so a run
  resumed across a deploy never publishes an old engine's value under a new fingerprint; the read takes the household and
  its forecast in one snapshot; the backfill's system job is granted its pages and each household's read and publish,
  and nothing else. Levee keeping the value itself is [declined](docs/decisions/a-derived-value-kept-by-levee.md).
- **The queue's metrics:** [Telemetry](docs/telemetry.md#the-queues-metrics) lists Oxbow's instruments, their tags and
  what each says, beside Levee's; a run cancelled at its timeout is `discarded` on its last attempt, `errored` before.

## 0.0.1-alpha.6.7 (2026-12-04)

A vendor's webhook kept before it's answered, then processed as its connection, each write once
([decision](docs/decisions/a-webhooks-delivery-kept-before-its-acknowledged.md), [guide](docs/inbound.md)).

**Upgrading:**

- **The schema, as its owner:** `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`), then the grants again.
  Until then a Host with an inbound source doesn't start, its message naming the fix; every other Host runs as before.
- **Workers first:** register every source in every process that works a queue before a Host maps its webhook, so a
  delivery's job is never taken by a worker that doesn't know its kind.
- **A source needs Oxbow's args protector:** `.AddArgsEncryption(...)` on Levee's jobs (the `Oxbow.DataProtection`
  package), over a key ring every Host that accepts or processes deliveries shares.

### Levee
- **`IInboundSource<TRecord>`**: a vendor's source, in a Projection: `EventId` from what the signature covers, `Verify`
  over the raw `InboundEnvelope` with the connection's `InboundMaterial`, and `DeliverAsync`, sending through its
  `InboundSender` as the connection: `WriteAsync(step, write)` kept under the delivery and the step, `DecideAsync(step,
  read, decides)` recorded once it decides, `ReadAsync(read)` sent now.
- **`AddLeveeInbound<TSource, TRecord>(name, o => o.Connect = ...)`**: registered where the app composes; `Connect`
  reads a connection once (`InboundConnection`: its principal, its `InboundBinding`, its material) as a delivery is
  accepted and again as it's processed. `InboundOptions`: `MaxAttempts`, `Retain`, `ReplayFor`, `MaxBytes`, `Queue`,
  `IdentifyByBody`, `Naming`.
- **`InboundBinding.InScope(namespace, scope)` and `UnderParent(namespace, parent)`**: where a delivery is processed,
  required again as it's processed; every operation its hook sends, reads, enqueued jobs and opened streams included, is
  held to it, and a send from a delivery's handler as anyone but its caller is refused.
- **`InboundSignatures`**: `StandardWebhooks` (checked against the specification's own vector), `HmacSha256`,
  `Equal` in constant time, `Fresh` for a signed timestamp's skew.
- **`IInboundDeliveries`**, from an operation's handler, in its own scope: `ListAsync(source, since, take)` reads what a
  source received and how each ended (`InboundDeliveryView`, never a payload); `ReplayAsync(delivery)`, from a write's
  handler, processes one that failed, was refused or was rejected again (`InboundReplay`), with a new budget of attempts
  and what its writes committed kept. Application may take it, as it takes `IBilledSends`.
- **Codes:** `inbound.undecided`, `inbound.unreadable`, `inbound.binding_changed`, `inbound.attempts_spent`.

### Levee.AspNetCore
- **`MapLeveeWebhook<TSource>("/webhooks/<vendor>/{connection}")`**: the body read once under its cap, the connection
  read, the delivery verified and kept with its processing, then 2xx; a duplicate 2xx, an unknown connection or a
  signature that doesn't verify 401, a body over the cap 413, a store unavailable 503, never 4xx for the payload's shape.

### Levee.Oxbow
- **A delivery's processing** (`levee_inbound`) runs as its connection, its writes held to its attempt and its binding,
  retried while it may pass and its attempts last, then settled once; `levee_inbound_settle` gives a stranded delivery a
  job again and sweeps settled ones, wherever a source is registered. What a delivery keeps is sealed by Oxbow's args
  protector (`AddArgsEncryption`); a Host with a source and none doesn't start.
- **`levee.inbound.deliveries`**: each delivery as it was answered or settled, tagged by source and outcome alone.

### Levee.Testing
- **`LeveeStandardWebhook.Delivery(path, key, body, eventId)`**: a delivery signed as a Standard Webhooks vendor signs it,
  posted through the Host's own route.

### Levee.EntityFrameworkCore
- **The inbox** (`levee_inbound`, `levee_inbound_decision`): Levee's tables, reached through `levee_inbound_*` alone.

### Levee.Analyzers
- **LEVEE004** refuses the inbox's functions and its mark (`levee.inbound`) to the app's SQL.

## 0.0.1-alpha.6.6 (2026-12-03)

A consumer's SMS gaps: a vendor credential in several headers and a key wherever the vendor reads it, a job's deadline and
its end recorded once with its discard, a feed that never skips a row, a webhook's caller verified from its raw body, and
work handed from an organization to one of its projects.

**Upgrading:**

- **The schema, as its owner:** `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`), then, with jobs,
  `LeveeJobsSchema.Upgrade` (`dotnet levee db jobs-guard`), then the grants again (`dotnet levee db grants <app_role>
  --jobs-role <jobs_role>`). Until then a Host whose jobs' operations declare a discard, or whose catalog reads at a
  parent's level, doesn't start, its message naming the fix, and a caller held to a parent is refused at its first
  operation; every other Host runs as before. The upgrade keeps alpha.6.5's billed-send writer, so an instance still
  running records through it.
- **Workers first:** upgrade every process that works a queue before a producer enqueues a job whose operation declares
  a discard or sets `JobOptions.Deadline`: an alpha.6.5 worker ignores both, so it would finish or cancel such a job
  without recording its end or sending its discard, or run it past its deadline. A job enqueued before the upgrade has
  no discard. Levee's jobs add the periodic job `levee_job_ends` on the first queue a process works.
- **A feed:** a Host whose model declares `HasFeed()` refuses to start until its migration has run `EnableFeed` on that
  table; Levee's own schema doesn't change for it.
- **A webhook moving its routing to claims** dual-writes them first, backfills what came before
  (`LeveeOwner.BackfillClaimAsync`, in a Tool), then switches routing to read them.
- **Refused now:** a per-call credential named for a header the trace is written into (`traceparent`, `tracestate`,
  `baggage`), which Levee already took off every request, where it's made, and one in the action's key or send id
  header before anything is sent; a `KeyHeader` naming such a header, as the app composes. The `Key header unkeyed`
  startup check now reads "names where a key goes".
- **A caller delegate that throws `BadHttpRequestException`** (a body over a limit, one the server couldn't read) is no
  longer answered `caller.unconfirmed` (503): in `MapLeveeApi`'s group a 413 is a problem and a 400 is `input.invalid`;
  on `/ops` the server answers it.
- **`OperationDescriptor.Create`** gained a trailing `level` parameter: rebuild what calls it (generated code does).

### Levee
- **`FeedCursor`**: where a reader of a feed is, a contract value written as opaque text (`FeedCursor.Start`, `""`, before
  every row), so a Contracts record carries it back to the client. **`FeedPage<T>(Rows, Next)`**: a page and the cursor
  after it, what a port answers.
- **A job's deadline** ([decision](docs/decisions/a-jobs-deadline.md)): `JobOptions.Deadline`, an `init` property beside
  the positional ones, is the latest time Levee hands a send of the job's to a vendor. `OperationContext.Deadline` carries
  it to the handler and what it sends. `job.deadline_passed` (`LeveeErrors.JobDeadlinePassed`, a conflict, never
  transient). Not part of what `Unique` compares: an equal job still to run keeps its own.
- **A job's end, recorded once, and its discard** ([decision](docs/decisions/a-jobs-end-recorded-once-with-its-discard.md)):
  `IDiscardedAs<TDiscard>` on a job's operation, `TDiscard Discarded(JobDiscarded discarded)` making the write that
  records the end from the input and `JobDiscarded` (`JobEnd`, the last failure's code and kind, the attempts, whether a
  billed send of the job's may have reached its vendor). Refused as the catalog is made (LEVEE123's rule again): a
  discard on a read, one not in the catalog, several, or one that isn't an internal `Effects.Write` of the job's scope
  kind that may run again and declares none of its own. A discard sends no write.
- **A caller held to a parent** ([decision](docs/decisions/work-handed-from-a-parent-to-one-of-its-partitions.md)):
  `IParentScopedPrincipal { ParentKey }`, made where the Host authenticates (an organization's webhook). It runs a
  partition's operation only where the database finds the partition under its parent as the unit of work opens, refused
  `scope.parent` (a new code of Levee's) otherwise, before anything is read. It never enqueues, opens a stream or runs
  across every scope, refused as it's asked.
- **A read at the parent's level:** `[Operation(..., Level = ScopeLevel.Parent)]`, its one scope declaration, run by such
  a caller: `WorkScope.Parent` names the parent, and its transaction is read-only with no partition. It sees the
  parent's own tables and every scope's shared ones, no partition's and no billed send.
- **`IPartitionClaims`:** `ClaimAsync(ClaimKind.Dedup | ClaimKind.Route, key)` answers `PartitionClaim(Acquired,
  Partition)`, claimed in the write's own transaction by such a caller; `FindAsync(key)` finds a route from a parent-level
  read. An event's claim is the parent's and stays as its partition moves; a route's is the partition's and goes with it.

### Levee.Http
- **A credential in several headers** ([decision](docs/decisions/a-vendor-credential-in-several-headers.md)):
  `ProviderCredential.Headers(connection, (name, value), ...)`, sent `WithCredential` as any other: one connection on
  the billed send's record and the span, every header sent on every attempt and held at the last handler before the wire
  (a handler that rewrites any one is refused, naming that header), none logged, traced or thrown.
  `reply.CredentialRefused()` refuses it whole and a `ProviderCredentialExchange` has it again whole; one handed back the
  same, its headers in another order or case, is sent nothing more. Refused where it's made: no headers, one named twice
  in any case, one the trace is written into; before anything is sent or recorded: a part set by `WithHeader` beside it,
  or one in the action's key or send id header.
- **Where an action's key goes** ([decision](docs/decisions/where-an-actions-key-goes.md)): `[ProviderAction(...,
  Acts.ByKey)]` names `KeyQuery`, a query parameter `WithIdempotencyKey(key)` adds, or `KeyMember`, a top-level member of
  the body as the wire names it, which the body carries equal to the key, beside `KeyHeader` (still the default,
  `Idempotency-Key`). One place only: more than one, a blank one or one on an unkeyed action stops the app as it composes.
  Held as the header is: the key's parameter set by `WithQuery` or written into the path, or a body that doesn't carry
  the key or carries another, is thrown before anything is sent or recorded; at the last handler before the wire, every
  attempt, the query holds the parameter once, equal to the key, and a body that carries it leaves byte for byte as
  written.
- **A job's deadline holds a send that changes the vendor**: checked before its billed record is opened (past it, nothing
  is recorded or sent) and again at the transport's edge before every attempt, after any backoff and on the resend after
  a refused credential (a record already committed is kept as never reaching the wire). A read is sent whatever the time.
- **A discard sends nothing billed and nothing that changes a vendor**: refused before anything is recorded or sent.
- **A billed send from a read at a parent's level is refused** before anything is recorded or sent: its record is kept
  under a partition's scope, and the read has none.

### Levee.Testing
- **`VendorSend` and a credential in several headers:** `Carries(credential)` compares every header, in any order and
  case, and `Header(name)` refuses each of them. `Key` is the key wherever the action sends it.
- **`AccessRequests.For`** makes a parent-level request from `new WorkScope(null, ReadOnly: true) { Parent = "..." }`.

### Levee.Oxbow
- **A job past its deadline** isn't run: cancelled with `job.deadline_passed`, or ended with its discard. `IJobs.StartAsync`
  with a deadline is refused: a process's steps each commit on their own.
- **A job whose operation declares a discard** is enqueued with it, the app's attempts and the scope it was authorized in;
  Oxbow keeps 3 attempts past the app's, for runs that crash. Its run takes the attempt's lock as its unit opens, before
  anything billed is sent, and records its success as it commits; a rerun that finds it completes and runs nothing. The
  run that ends it (its attempts spent, a refusal, its deadline, a crash past its attempts) records the end once under
  the same lock, and delivers the discard once, as the job's caller in its scope, sealed where jobs seal until then. A
  discard refused (the access policy, an admission, its handler, a bug, another scope) is recorded refused and logged at
  error; one that fails for now snoozes, using no attempt. A caller `IJobPrincipals` rejects, or restores as someone
  else, is refused with no app code run, by a run whose attempt is still the one running: a superseded run's refusal
  loses to its rescuer's end. The periodic `levee_job_ends` delivers a pending end whose job was cancelled or pruned,
  and sweeps settled ends once their job's row is gone, wherever the schema keeps ends, whatever the catalog declares
  now. A job enqueued with a discard its operation no longer declares (removed, or another in its place) keeps its
  recorded end and never runs past it; a pending one is refused `job.discard_undeclared`, logged at error, nothing sent. An end Oxbow decides with no run of Levee's (a cancel
  through its client, a unique key's conflict, the crash margin spent) is logged and discarded through Oxbow's hook,
  best-effort. An enqueue whose discard carries a `[Secret]` is refused unless jobs seal.
- **The attempt guard holds an operation's job** (`levee_oxbow_runs_as`, by the grants), plain or sealed, as its caller
  where it may act. Refused at start: a Host whose jobs declare a discard on a guard that holds processes alone.
- **`IJobs.StartAsync` by a caller held to a parent is refused:** its steps would run later, held to no parent.

### Levee.EntityFrameworkCore
- **A feed that never skips a row** ([decision](docs/decisions/a-feed-that-never-skips-a-row.md)): `e.HasFeed()` in the
  model, after a one-column key (a uuid, an integer or text, or a typed id converted to one), maps a `levee_txid xid8`
  column and an index on it and the key, which the migration EF writes adds (the rows already there get the migration's
  transaction). `EnableFeed(table, key)` in that migration (`LeveeSchema.Feed`) sets each insert's `levee_txid` to its own
  transaction, whatever the insert says, and refuses an update of it or of the key. `query.AfterAsync(cursor, take, ct)`
  reads the entity's set and its filters past the cursor in `(levee_txid, key)` order, below the oldest transaction still
  running, as a drain reads the audit: a row whose transaction took a lower key and commits later is read once it has. No
  order of commit is promised. A row is covered if it matches the filters from its insert through paging; one that comes
  to match later can be behind the cursor.
- **Refused:** at run, `AfterAsync` on an entity that isn't a feed, on a query that isn't its set with only `Where`
  (`AsNoTracking`, `AsTracking` and `TagWith` aside; a `FromSql` root is no set), and a cursor whose key isn't the
  feed's; at the Host's start, a feed's table without `EnableFeed`'s triggers, or with one disabled or firing on a
  replica alone.
- **`levee_job_end`** (`LeveeSchema.Create`, `Upgrade`): each such job's end by its job alone, reached through Levee's
  functions only (the runtime role reads none of it), held to the attempt's lock or to a transaction Levee's jobs mark
  their own (`levee.job_end`): its bookkeeping, which runs no app code, or one job's discard's unit. An operation's SQL,
  a platform one's included, reads and writes no end. Refused at start: a Host whose jobs declare a discard on an
  installation without it, or a runtime role not granted its functions.
- **A billed send made in such a job names the job** (`levee_billed_send.job_table`, `job_id`, through a writer of this
  release's beside alpha.6.5's), so the end says whether one may have reached its vendor: one with no outcome, or one
  handed to the wire, its credential not refused.
- **The hold:** a partition's write sent by a caller held to a parent holds the partition's row of the parent mapping
  for share from its pin to its commit, claims or not, so a move waits for it. Its read, and a read at the parent's
  level, runs at repeatable read, so it sees nothing a move and a write under the new parent commit after its hold. The mapping's sync keeps rows by upsert,
  taking them for update, and drops a moved or removed partition's route claims.
- **The schema:** `levee_scope_parent_hold`, `levee_scope_parent_pin_level`, `levee_partition_claim`,
  `levee_partition_route` and the claims' table, in `Create` and `Upgrade`; the runtime role reaches the claims through
  the functions alone. A parent-level read sees no billed send, including an unscoped operation's.
- **`LeveeOwner.BackfillClaimAsync(transaction, kind, key, partition)`:** a Tool's claim, across scopes as the owner,
  under the partition's mapped parent; a claim made live already is kept.

### Levee.AspNetCore
- **`Request.LeveeRawBodyAsync(maxBytes, ct)`** reads a request's body once and keeps it for the request, so a caller
  delegate verifies a vendor's signature over the bytes the route's `LeveeBody<T>` then binds. The cap is held as the
  body's read: by its `Content-Length`, or as a chunked body arrives. Over it throws `BadHttpRequestException` 413, which
  `MapLeveeApi`'s group answers as a problem (`input.invalid`, status 413) before anything is sent; a later call holds
  the kept bytes to its own cap. A hand-written route answers the 413 itself.
- **A webhook's shape**, documented with its compiled example: the delegate looks up the connection's secret where the
  app composes, verifies the signature in constant time and makes a principal for that connection; the access policy
  grants it what the webhook sends.

### Levee.Analyzers
- **LEVEE023** refuses a keyed action that names its key in more than one place (`KeyHeader`, `KeyQuery`, `KeyMember`).
- **LEVEE123, a job's discard is an internal write of its job's scope:** `IDiscardedAs<TDiscard>` on an operation that
  doesn't write, or a `TDiscard` that isn't an operation, isn't `Internal`, declares more than `Effects.Write`, declares
  `Idempotency.None`, declares a discard of its own, or is of another scope kind than its job.
- **LEVEE124, a parent's level only reads:** `Level = ScopeLevel.Parent` on a write, a subscription or a `[Cached]` read
  fails the build, and the catalog refuses it alike.
- **LEVEE106** counts `Level = ScopeLevel.Parent` as a scope's one declaration. **LEVEE113** credits a grant in a branch
  that holds only for an `IParentScopedPrincipal` (a switch arm, a condition, an `if`). **LEVEE004** refuses SQL that
  pins, holds or claims for a parent, that calls a job end's functions (`levee_job_end_*`), or that sets
  `levee.job_end`.

### Levee.Cli
- **The catalog shows a parent-level operation's scope as `parent`**, and `levee diff` breaks on an operation moved to
  or from it.

## 0.0.1-alpha.6.5 (2026-12-03)

A public API's REST routes and their OpenAPI document, held to the same contract `/ops` shows
([decision](docs/decisions/a-public-apis-routes-answered-and-documented-from-the-contract.md)).

**Upgrading:** nothing to call. `GET /ops` now shows a `[Secret]` member of a result as it's sent, once, rather than
write-only, as an answer is where a secret is handed over. `Levee.AspNetCore` now depends on
`Microsoft.AspNetCore.OpenApi`.

### Levee.AspNetCore
- **`MapLeveeApi(prefix, caller, document)`** groups a Projection's public routes. A route whose handler returns an
  operation is sent through the dispatcher as the caller, with the request's `Idempotency-Key`, and answered with what it
  answered as the wire wrote it (a null answer is `null`): 200, or 201 with `.Created((result, request) => location)`. A
  failure is a problem, as on `/ops`; `.Translates(code, to)` keeps a code for clients built before it changed. A GET is
  answered `Cache-Control: private`. Any other route in the group is the app's own.
- **`LeveeBody<T>`** reads a route's JSON body as `/ops` reads an input, whatever the Host's JSON options. A route value,
  query or body the route can't read is `input.invalid`, whether or not the Host throws on a bad request, and nothing is
  sent.
- **Refused as the routes are built:** a handler returning an operation the catalog doesn't serve or a subscription, a
  write mapped on GET or HEAD, a body read by ASP.NET Core's own binding rather than `LeveeBody<T>`, and `.Created` or
  `.Translates` on a route the dispatcher doesn't answer. A filter of the app's own may answer instead of the route.
- **`AddLeveeOpenApi(document, configure)`**: ASP.NET Core's OpenAPI document of the group alone, never `/ops`. Each
  route is shown as its operation: its body and answer by the wire's schemas, described by the contract's vocabulary; its
  failures as `application/problem+json` with the codes it's known to answer under `x-levee-codes` (a translated one in
  place of what it translates); an optional `Idempotency-Key` on a write; and `x-levee-operation`, `x-levee-access` and
  `x-levee-effects`. The operation records handlers return aren't left in its components. Made without the dispatcher
  or the access policy. How a caller signs in is the app's, added in `configure`.

### Levee.EntityFrameworkCore
- **`LeveeSchema.Create` by a schema's own owner after `LeveeSchema.Roles`.** Registering Oxbow's job table looked
  `public.oxbow_job` up whether or not the role could reach `public`, so once `Roles` had taken PUBLIC's usage of it, a
  schema's owner holding none of its own was refused (`permission denied for schema public`). It's looked up only where
  the role may; a job table it can't reach is named with `ProcessJobTable` by a role that can.

## 0.0.1-alpha.6.4 (2026-12-03)

A consumer's gap: a web whose pages begin with route parameters, under `[Authorize]`, lost its own scripts and styles.

**Upgrading:** nothing to call. Middleware moved after `MapLeveeWeb` to keep it from reading an asset as a page can go
back where it was. `/dist/` is Levee's in production: a route of the app's own under it now answers 404. A websocket
endpoint of the app's own calls `app.UseWebSockets()` itself; it worked without in Development alone. Levee's assets no
longer pass through the app's response compression: compress them at the proxy or CDN in front of the web.

### Levee.Web
- **A web's assets are served ahead of its routes** ([decision](docs/decisions/a-webs-assets-ahead-of-its-routes.md)):
  `/_vite/` in Development, its HMR websocket included, and `/dist/` everywhere else answer before the app's routing,
  sign-in and middleware, so a page at `/{org}/{project}/{mode}` no longer matches `/_vite/src/main.css` or
  `/dist/assets/main-x.js`. Signed out, `[Authorize]` challenged every asset, so a signed-out page rendered without its
  CSS or JS. Signed in, production answered a built asset with the page itself, and the app's middleware read each asset
  as a page (`org=_vite`). Under `/dist/`, only the build answers, `ui/public/`'s copies included (cached for good only
  under `assets/`); its `.vite/` manifest and anything else is a 404.

## 0.0.1-alpha.6.3 (2026-12-02)

A consumer's two gaps. Organizations above projects: a parent's rows (its members, its vendor connections) read by its
own projects alone, held by row-level security rather than a filter each handler remembers. And `dotnet levee dev`
with a Host it didn't scaffold: a Worker that doesn't listen, its own environment, and a run that would put Hosts on two
databases refused.

**Upgrading:** parents need the schema's owner to run `LeveeSchema.Upgrade` (`UpgradeLeveeSchema`) and the runtime role's
grants again; an installation that declares none runs as before. Declared, finish rolling every Host and Worker onto
this release before moving a partition to another parent: one from before pins nothing, so its transaction reads each
statement's parent as it then is. A Host asks once, as it starts, whether parents are declared: restart Hosts and Workers after the
migration that first declares them, or they look each statement's parent up, unpinned, until they do.

### Levee.EntityFrameworkCore
- **A parent above the partition** ([decision](docs/decisions/a-parent-above-the-partition.md)):
  - `EnableScopeParents(table, partitionColumn, parentColumn)` names the table where each partition's parent is (a
    project's organization). Levee keeps a mapping in step with it, statement by statement, so moving a partition is an
    update of its row.
  - `EnableScopeParentIsolation(table, column)` holds a parent's own tables: every partition of that parent reads them,
    in each of its subscopes, no other partition does, and only a platform operation writes them.
  - Each transaction's parent is pinned as its unit of work opens, a kept read is kept under the parent it read as, and a
    kept answer isn't replayed to a retry under another parent (`idempotency.replayed`).
  - Run on a shared table, the parent policy takes its place, and the shared table's kept reads go. A policy of the
    app's own beside it is refused, since Postgres admits a row any one policy admits.
  - The table naming the parents is held by a parent or shared policy (no partition chooses its own parent), its
    partition column unique by itself, both columns not null, one per schema; a parent's table has its parent column's
    type. A Host doesn't start while the table naming the parents lacks Levee's triggers or policies.
  - `dotnet levee db parents` and `db isolate --parent` print each. A policy over the parent was written by hand over
    `levee_scope()`; a table every scope read let every project read every organization's rows.
  - A scope at the parent level, for an organization's own writes, is [open](docs/decisions/a-scope-at-the-parent-level.md).

### Levee.Analyzers
- LEVEE004 refuses SQL that sets `levee.parent`, as it does the scope's other settings.

### Levee.Cli
- **`dotnet levee dev` runs a Host that doesn't listen.** A Host listens when it's on `Microsoft.NET.Sdk.Web`, unless
  its project says `<LeveeDevListens>false</LeveeDevListens>`; one that doesn't (a Worker) gets no port, no `--urls` and
  nothing in `.levee/dev-ports.json`, is up once its host logs `Application started.`, is reported as failing before it
  started when it exits sooner, and is listed as `running (no HTTP)`. A web's `Levee:Platform` is the one Host that
  listens. Dev waited for every process's "Now listening on:", which a Worker never logs, so the list never came.
- `dotnet levee dev` sets each process's environment on its own: a Host that doesn't listen reads `DOTNET_ENVIRONMENT`
  alone, and where that's unset dev sets it (to the `ASPNETCORE_ENVIRONMENT` given, else `Development`); one that
  listens is given `ASPNETCORE_ENVIRONMENT=Development` where neither is set. A Host is provisioned a database only
  when every environment value set for it says Development, so values that disagree provision nothing. A Worker ran as
  Production.
- `dotnet levee dev` refuses a run that would give some Hosts its database while others name a `Postgres:Host` of their
  own (read for the environment each runs in), with the fix: the same settings in each project directory, where
  `dotnet watch` reads them (a file linked only into `bin/` isn't), or `--no-database`. A migration failing on
  `role "X" does not exist` is told that dev makes `app` and `jobs` alone.
- `dotnet levee db parents` and `db isolate --parent`; dev names a table under a parent policy as held.

### Repository
- `src/Levee.Cli` in folders by command: `Catalog/`, `Dev/`, `Generate/`, `New/`.
- `Brief.cs` and `PackageManager.cs`, each compiled into more than one package, live in `src/Shared/` with the rest.
- CI and Publish run the same suites from one workflow (`test.yml`): a suite added there gates both. Publish now tests
  against Postgres 16 and 17, as CI does.
- `RELEASING.md` has the steps that cut a release, not only its gate.
- The largest sources split by concern: `Dispatcher`, `OperationGenerator`, `CodeRules` and `GenerateAdapter` into
  partials; `Aggregates`, `LeveeSchema` and `PostgresUnitOfWork` into partials and a file per type.
- The tests are named for what they test, not the audit, review or trial that found them: every test of a rule or an
  area is in its class, and the largest classes are partials by concern.

## 0.0.1-alpha.6.2 (2026-12-02)

What a trial's two apps, built on alpha.6.1 from its packages and its site, had to find out the hard way: sealed jobs'
unique key, a test's failure behind `internal`, a web's request spans, production sign-in, the development token, a
set's adapters a deployment doesn't offer, firsts, flushing, a Tool under test, what a keyed answer keeps, and how to
prove a billed send was recorded. The brief is now an agent's one read, each need's depth a `dotnet levee docs` section,
and `llms-full.txt`, too large for any agent's context, is gone.

**Upgrading:** a Host with `AddLeveeJobs(sealSecrets: true)` doesn't start without `AddArgsEncryption` and its
`UniqueKeySecret`: set it (`AddArgsEncryption(o => o.UniqueKeySecret = Convert.FromBase64String(settings.UniqueKeySecret))`,
32 random bytes or more, the same on every node). An internal read (`[Operation(..., Internal = true)]` that only reads)
is no product event unless it's marked `[ProductEvent]`: a catalog published before lists it as an event, and `levee
diff` holds its going as breaking no report; `dotnet levee catalog --write` records it, and writes `"event"` for an
internal read that's marked. A drain filtered `On<T>()` to
one is refused at start until it's marked. A keyed write whose input carries a `[Secret]` is hashed with the secret as
its marker: a retry across the upgrade of one sent before it is refused `idempotency.mismatch`. A step's write carrying
one is keyed by the seal's keyed hash: sent before the upgrade, in a process resumed after it, it's sent again; and an
unsealed process sending one from a step is refused (seal jobs: `AddLeveeJobs(sealSecrets: true)`). A `[Cached]` read
whose input holds a `[Secret]` fails the build (LEVEE121) and the start: take `[Cached]` off.
A Host with a billed vendor action doesn't start until the schema's owner
runs `LeveeSchema.Upgrade` and the runtime role's grants (`levee_billed_send.retry_of` and the writer that keeps it); an
instance of alpha.6.1 or alpha.6 still running through the upgrade keeps recording. A vendor refusing a client-credentials
client (`invalid_client`, `unauthorized_client`), or a 401 to a token had afresh, is now `provider.credential_refused`
(Forbidden, 403), no longer `provider.unexpected_response` (Conflict, 409), and the second 401 isn't handed to the
action's read.

### Levee
- `[Port(Many = true, OfferedBy = "Texting:Offered")]`: the setting listing the adapters of a set a deployment offers
  (`sandbox, acme`, or an array). One it doesn't list isn't registered, `IAdapters<TPort>` doesn't name it, and its
  `[Settings(Adapter = ...)]` record isn't bound or checked, so a deployment that never offers a vendor sets nothing of
  it, and a deployment that does is held to its settings at start. Unset, it offers none; a name the set doesn't have
  refuses the start. Without `OfferedBy` every adapter is offered, as before. A set's adapter settings were required in
  every deployment.
- An internal read is no product event unless it's marked `[ProductEvent]`: the platform sends it itself (a credential
  checked before there's a caller, a lookup on every request), so each request added one to the warehouse. An internal
  write is an event as any write is. What a handler tracks (`context.Track`) is still sent from an operation that's no
  event of its own, an internal read's or one `[ProductEvent(Ignore = true)]`; it was dropped with the operation's.
- A `[ProductEvent]` record's brief and the events page say a first (a subject's first invoice sent) is derived, never
  tracked: the warehouse reads it as the earliest event of its kind, so no first is tracked and no table of milestones
  kept. The brief's example was "First Invoice Sent".
- `IFlush`'s brief: taken by a handler too, which flushes when its answer carries what the save writes (a versioned
  edit's new `Version`), or it answers the version the edit started from and its caller's next edit is refused
  `store.stale`. It read "taken by the adapter".
- **No kept hash is an unkeyed digest of a `[Secret]` input.** A key's comparison (`levee_idempotency.input_hash`) and a
  process step's write's key were a plain SHA-256 of the input, so a secret of few values (a nine-digit tax id) was found
  from the kept digest by trying each, the input's other members read from the audit. A key's now hashes the wire as
  received with each secret as its marker, so a repeat under the key that differs only in a secret is the same request.
  A step's write carrying one is keyed by the seal's keyed hash (Oxbow's `UniqueKeySecret`), so two writes that differ
  only in it stay two; an unsealed process sending one from a step is refused before its handler runs. A `[Cached]` read
  whose input holds one is refused as the catalog is made, and one whose value's own type declares one at run time isn't
  kept.
- `[Secret]`'s brief and summary: on an input of any type, a value object written by its own converter included, it's
  the shape for an identifier only the handler reads (a tax id for a credit pull): read as sent, write-only in every
  schema, `[secret]` in the audit, outcomes and events, sealed in a job, no unkeyed digest of it kept, never answered.
  The value object needn't refuse to be written, which kept the operation out of `LeveeClient` and the queue
  ([held](docs/decisions/an-input-only-the-handler-reads.md)).
- `LeveeErrors.ProviderCredentialRefused`, `provider.credential_refused`: a vendor refused the credential a call was sent
  with. `Forbidden` (403), never transient, so no client's or job's retry sends it again, and its own code apart from
  `provider.unexpected_response`, which a refused key had to be answered as, a 409 to the tenant.
- `BilledSend.RetryOf`: the send a billed send was sent again after, its credential refused and had afresh.
- `[assembly: Vocabulary(typeof(Terms))]` on a Contracts project: a static class of `const string`s, each named as the
  member it describes (its name camel cased, or its `[JsonPropertyName]`), describes every member of that project's
  contract written under its wire name, with no `[Description]` on each. The schemas `/ops` and MCP show read the terms
  from the assembly as the generator reads them for `catalog.json`. `Required = true` refuses a member with no term.
- `IAccessPolicy.ListsAsync(principal, operation)`: whether a listing shows the caller an operation, asked by the
  principal and the operation alone, since a listing has no input or scope for `AuthorizeAsync` to judge. A default
  member answering true, so a policy that doesn't answer it lists every operation, as before. It only hides: every call
  is still `AuthorizeAsync`'s, and an operation hidden and called anyway is refused exactly as it would be listed.

### Levee.Http
- `ProviderCredential.Path(connection, key)`: a key the vendor reads from the URL's path alone, put where the action's
  path names `ProviderCredential.InPath` (`{credential}`), escaped as one segment's data, put in only at the last
  handler before the wire (every handler above, and .NET's own `System.Net.Http` events, see `{credential}`), its connection
  on the billed record and the span; a test's `VendorSend.Path` shows `{credential}`. Such a key was interpolated into the
  path by hand, so its billed sends named no connection. A path naming the segment with nothing to fill it, or a path
  credential with no segment, is refused before anything is sent.
- `reply.CredentialRefused(why)` in an action's read: `provider.credential_refused`, the span tagged
  `levee.provider.credential_refused`, the billed record's `Failure` beside the vendor's status. Levee's client
  credentials answer it for a client the token endpoint refuses and a 401 to a token had afresh.
- `ProviderRequest.WithCredential(ProviderCredentialExchange)`: the app's own exchange for a call's credential (a token
  per connection, its connections in its own database). Levee has the credential before the send and, when the read
  answers it refused, has another and sends once more, the second recorded as a retry of the first (`RetryOf`, the span's
  `levee.provider.retry_of`); an exchange that hands back the refused credential is sent nothing more. Levee's own
  client-credentials 401 resend links its pair the same way. An adapter wrote the loop itself, two billed rows nothing
  linked.

### Levee.EntityFrameworkCore
- `levee_billed_send.retry_of` and the writer that keeps it, `levee_billed_send_begin(..., p_retry_of uuid)`; alpha.6.1's
  and alpha.6's writers are kept, forwarding none, and granted where they're there, so a rolling deploy records
  throughout. The start check names an installation from before 0.0.1-alpha.6.2.
- `LeveeSchema.Roles` revokes each of PUBLIC's grants of `create` and `usage` on `public` and `temporary` on the database
  as the role that made it (the owner's as the owner), so a managed database's master that makes the roles but doesn't
  own `public` (RDS's, the app's owner owning it) runs it: as that role, a member inheriting it, or one that can `set
  role` to it (`grant <owner> to <master> with inherit false, set true`), for that revoke alone. Run by the master, it was
  refused outright once PUBLIC's `usage` on `public` was gone, and before that only warned and revoked nothing. Where
  PUBLIC holds nothing it revokes nothing; what PUBLIC still holds after is refused, naming who granted it. A role that
  owns `public` or the database is refused as one of the app's, as the role running it was
  ([built](docs/decisions/app-roles-made-by-a-master-that-isnt-the-owner.md)).

### Levee.Oxbow
- **Sealed jobs are checked as the Host starts:** with `AddLeveeJobs(sealSecrets: true)`, nothing registered to seal
  them, or sealing with no `ArgsEncryptionOptions.UniqueKeySecret`, refuses the start, its fix the shape. Oxbow asks for
  the secret only as the first unique sealed job is inserted, and every process is sealed under `sealSecrets`, so the
  first process started `Unique` threw, long after the start. A secret under 32 bytes is Oxbow's own refusal, at the
  start too. The jobs and security pages name it.

### Levee.Mcp
- `tools/list` shows each caller the tools the access policy's `ListsAsync` lists to them: an agent holding one narrow
  grant was handed every public operation as a tool it could never call, spending its tool budget and context, and
  seeing the platform's whole surface. The `Principal` delegate is asked on each listing (with no tool's parameters)
  only where the policy answers `ListsAsync`; a caller it answers null for is shown none of the catalog's tools, and a
  lookup or policy that fails answers an error, never every tool. The listing answers `cacheScope: private`, and the
  server's tools stay the same for every session, so no listing is kept for, or notifies, another caller. A server with
  no dispatcher (`Send`) lists as before.

### Levee.AspNetCore
- `GET /ops` lists what the access policy's `ListsAsync` lists to the caller, the same as MCP's `tools/list`, and answers
  `Cache-Control: private`, keeping what the host already set against caching (`no-store`) and dropping `public` and
  `s-maxage`. The catalog a developer reads whole is the published `catalog.json`.

### Levee.Cli
- The Cli tests: Levee's packages are packed once per run, and the scaffold tests that restore from them run side by
  side. Each packed the whole solution, one after another, which with their builds was most of the suite's time.
- `dotnet levee token sub=ada tenant=acme`: a Development token for curl, an MCP client or anything with no web to sign
  in through, each claim in order, honored only by a Host's `AddLeveeDevelopment()`.
- `dotnet levee new`'s `PipelineFixture` adds `TestOutputLogs` to the Host.
- `dotnet levee catalog --write` names each change it records over the catalog there that strands a client or a queued
  job, as `diff` would: a required member added to an operation's or a queued job's input was recorded unseen.
- `levee diff` holds an internal read that was an event only by default, and is none now, as breaking no report; one
  marked `[ProductEvent]`, by its own name or another, is held as any event's removal, and the catalog writes the mark
  (`"event"`) for an internal read even under its own name.
- `catalog.json` carries each member's term as its `description`; `levee diff` lists a term added, changed or gone as it
  lists a description's, never breaking. A catalog of an app with no vocabulary is unchanged.
- `dotnet levee docs`: every guide and reference page, as markdown, from the tool itself. With no page it lists each page
  and its sections; `dotnet levee docs jobs#steps` prints one section and what's under it. A link in a page
  (`../web.md#failures-and-422`) and a URL of the site, any version's, read the same way, and a rule's is `explain`'s.
- `dotnet levee brief` carries what every need sits in (the shape of an app, an operation's path through the pipeline,
  every kind of failure and Levee's error codes) after its index, and each need's entry names its section as
  `dotnet levee docs <page>#<heading>` rather than a page of the site
  ([the decision](docs/decisions/brief-is-the-agents-one-read.md)). The scaffold's `AGENTS.md` says the same.
- `dotnet levee db roles` says who runs it: a role that makes roles, the owner or a managed database's master, and the
  grant a master that isn't the owner of `public` needs.

### Levee.Web
- A web's request spans are held to the Host's allowlist: `AddLeveeWeb` makes the listener `AddLevee` makes, so a
  Web project's ASP.NET Core spans no longer export the client's address, its user agent or a query.
- The web tests: a build they run leaves no MSBuild node or compiler server behind. A node the sample web's build
  started held its output open, so the fixture's read waited out the node's 15-minute idle timeout: on a 4-core runner
  the suite took 15 minutes instead of under one.

### Levee.Analyzers
- A Host or Tool that composes the app and grants `InternalsVisibleTo` (to the tests that reach its owner work) keeps its
  generated `LeveeComposition` in a namespace of its own (`Levee.Generated.Own_<Assembly>`), imported only in that
  assembly. A test project referencing it no longer sees two compositions (CS0433 beside a Composition project's,
  CS0436 beside its own). The assembly's own code is unchanged unless it names `Levee.Generated.LeveeComposition` fully
  qualified.
- LEVEE108: `OfferedBy` on a port that isn't a set, empty, or on a set whose adapters aren't named.
- LEVEE121: a `[Cached]` read whose input holds a `[Secret]`, whose kept key would hold the secret's digest or, hashed
  as its marker, answer one secret's read to another's.
- LEVEE023's fix for an `Error.Unavailable` in a read names `reply.CredentialRefused(...)` for a credential the vendor
  refused, apart from `reply.Unexpected(...)`. No rule refuses a key interpolated into a path by hand: it's a string like
  any segment, and the rules page says to send it as `ProviderCredential.Path`.
- LEVEE122: a contract member whose own `[Description]` says otherwise than its wire name's term, a member with no term
  under a `Required` vocabulary (every member an operation's input or result reaches, and each product event), and a
  vocabulary that isn't a static class of `const string`s, each saying something, one per wire name.
- The generator writes a member's term into the build's contract as its `description` when it has no `[Description]`
  of its own.

### Levee.Testing
- `TestOutputLogs`, an `ILoggerProvider` writing a Host's logs, exceptions and stacks included, to the running test's
  output, so a pipeline test whose handler throws shows what threw, not only `internal` and a trace to quote. A line
  written after its test has ended is dropped, never failing the Host's work.
- `LeveeDevelopmentToken.For(("sub", "ada"), ("tenant", "acme"))`: a Development token, as a web's Development sign-in
  makes one, for a test that calls the Host over HTTP or MCP as a signed-in caller. Its format was internal.
- `VendorSend.Path` shows a path credential as `{credential}`, and `Carries(credential)` compares one;
  `AddLeveeBilledSendRecorder()`'s sends carry `RetryOf`.

### Documentation
- [Sign-in](docs/sign-in.md), a new guide: production sign-in end to end, compiled from `docs/Examples`: the web's
  cookie over OpenID Connect, the Host validating the token and making the principal from its claims, and the app's own
  provider (ASP.NET Core Identity's users and OpenIddict's server, each library's tables a separate context). The web's
  sign-in no longer slides its cookie past its tokens (`SlidingExpiration = false`, `UseTokenLifetime = true`). The
  brief names "Signing people in, in production" as a need of its own.
- The testing page: a pipeline test's failure in its output; a vendor a job or process calls faked in the fixture's own
  Host, the one that works the queue; and an interrupted process's test, compiled (`process-resume-test`): a vendor down
  for one step, the run resumed there under the key it first sent.
- How a test proves a billed send was recorded: over the vendor's adapter and `AddLeveeVendorWire`, reading
  `IBilledSends`, or alone over `AddLeveeBilledSendRecorder()`, never through a development stand-in, which never
  reaches `Levee.Http` (the vendor-calls and testing pages, and the billed brief).
- The security page's table of where values go lists `levee_idempotency`: a keyed write's answer kept as answered,
  `[Personal]` values included, for the key's lifetime and until the owner's `SweepExpiredKeys`.
- The aggregates page: when a handler flushes, compiled (`versioned-edit-flush`). The examples' `TeamId` is in Kernel,
  so a versioned contract names its root by it.
- `llms-full.txt` and `llms-small.txt` are gone: at about 400,000 and 150,000 tokens, neither fit in an agent's context.
  An agent reads the brief, then `dotnet levee docs`; `llms.txt` still indexes every page. A release's archived docs
  keep the files it shipped.
- The API reference has `Levee.Web`: its components, fragments, live events and form refusals were on no page but the
  web guide's examples.
- The Postgres page: a master that isn't the owner, the managed database's shape, who runs `Roles` and the grant it
  takes.
- The security page: an input only the handler reads, compiled (`secret-input`, a `TaxId` value object in Kernel); its
  table lists the hashes kept and a cached read's key. The value-objects page points a secret value there.
- The vendor-calls page: a key in the path (`provider-path-credential`), a refused credential in the read and the
  failures table, and "A token the app exchanges itself" (`provider-credential-exchange`), compiled; the failures page
  and the error codes reference name `provider.credential_refused`. The brief has needs for a per-call credential and an
  app's own token exchange.
- The security page's [What a caller is shown](docs/security.md#what-a-caller-is-shown): a listing by the caller's
  grants, what it hides and what it never grants; the examples' access policy answers `ListsAsync`, and the brief names
  it as a need of its own.

### Decisions
- Held: [production sign-in the app writes itself](docs/decisions/production-sign-in-through-an-identity-provider.md):
  an identity provider's, external or the app's own in the Host, never a credential table, tokens hashed by hand, or an
  operation that verifies them.
- Held: [a keyed write's answer kept in the clear](docs/decisions/a-keyed-answer-kept-as-answered.md), `[Personal]`
  values included: a replay is the first answer, and sealing it would need a key ring every node shares, which a Host
  isn't required to have; a write whose answer needn't carry a personal value answers its id.
- Built: [the brief is an agent's one read](docs/decisions/brief-is-the-agents-one-read.md), its depth
  `dotnet levee docs`, superseding `llms-full.txt`.
- Built: [the app's roles made by a managed database's master](docs/decisions/app-roles-made-by-a-master-that-isnt-the-owner.md),
  which doesn't own `public`: each of PUBLIC's grants revoked as the role that made it, what's left refused.
- Held: [an input the handler reads but nothing may keep](docs/decisions/an-input-only-the-handler-reads.md) is
  `[property: Secret]` on the member, no input-only marker; built with it, no kept hash is an unkeyed digest of a secret; declined, a rule
  refusing a value object whose converter refuses to write.
- Built: [a vendor's key in the URL's path](docs/decisions/a-vendor-key-in-the-urls-path.md), held in alpha.6.1:
  .NET's own HTTP spans, which would carry the address, aren't made for a provider.
- Built: [a refused vendor credential has its own code](docs/decisions/a-refused-vendor-credential-has-its-own-code.md),
  `Forbidden`, no new kind.
- Built: [a resend after a refused credential names the send it follows](docs/decisions/a-resend-after-a-refused-credential-names-the-send-it-follows.md),
  Levee resending within one action call; a `RetryOf` the adapter sets itself declined.
- Built: [field descriptions kept in one vocabulary](docs/decisions/vocabulary-describes-members-by-wire-name.md), read by
  wire name, superseding alpha.6.1's held decision; a term's synonyms in the catalog and the schemas declined, since no
  schema has a keyword a client reads for them.
- Held: [an error code an operation stops declaring, recorded as replaced by another](docs/decisions/removed-error-code-replaced-by.md):
  the change stays breaking for every client built on the old code, and a `Projection` that keeps it maps the new one
  back in its own code.
- Built: [MCP's tools/list shows every operation, whatever the caller's grants](docs/decisions/tools-listed-by-the-callers-grants.md):
  the policy's `ListsAsync`, asked by principal and operation, which hides and never grants; `GET /ops` follows it.

## 0.0.1-alpha.6.1 (2026-12-01)

What a consumer's migration onto alpha.6 had to write by hand, each a decision in [the decisions](docs/decisions/), the
app's settings declared as a schema and checked whole at start, a vendor's OAuth 2.0 client-credentials token made Levee's,
the database reached over verified TLS from settings, a read's result cached by declaring it, and dev's fixes.

**Upgrading:** an installation from alpha.6 or earlier runs `LeveeSchema.Upgrade` as the owner
(`migrationBuilder.UpgradeLeveeSchema()`), then Levee's grants again. It adds `levee_billed_send.connection` (`text`)
by its definition alone, so every send from before keeps it null, and a seven-argument `levee_billed_send_begin` that
keeps it; alpha.6's six-argument writer stays, granted, forwarding no connection, so an instance of alpha.6 still running
through a rolling deploy records its sends and passes its start check. Until it's run, a Host of this release that
registers a `[ProviderAction(..., Billed = true)]` action doesn't start, its message naming the upgrade and the grants.
`catalog.json` now carries each member's own `[Description]`: a catalog published before lists each as a change
`levee diff` doesn't break on, recorded with `dotnet levee catalog --write`. An action's read that answered a vendor's
refusal as `Error.Unavailable(code, message)` no longer builds (LEVEE023, below).

**Upgrading, cached reads:** `LeveeSchema.Upgrade` also adds `levee_read_generation`, the trigger on the audit that adds
to it as each write commits, and `levee_read_generations()`, which Levee's grants give the runtime role. Until both have
run, a `[Cached]` read runs its handler every time and the Host logs once that nothing is kept; once they have, every
write counts in its partition's generation, whichever release audits it.

**Upgrading, the database's settings and TLS:** a data source is made by `LeveeDataSource.Create(configuration,
environment, "<login>")`, from `Postgres:Host`, `Postgres:Port`, `Postgres:Database`, `Postgres:RootCertificate` and
`Postgres:Logins:<login>:Username`/`Password`, where `ConnectionStrings:Postgres` and `ConnectionStrings:Jobs` were read;
a data source from a connection string no longer builds where the app composes (LEVEE040). Outside Development, a Host
whose data sources aren't `SSL Mode=VerifyFull` (Npgsql's default is `Prefer`, which never checks who answered) doesn't
start, naming each; on RDS, set `Postgres:RootCertificate` to the global bundle's path. A Composition's registration takes
the host's environment (`AddApp(configuration, environment)`), and a Tool composes on a host
(`Host.CreateApplicationBuilder(args)`) to have one. A test's Host is given `LeveePostgres.Settings`, where it was given
`LeveePostgres.App` and `Jobs` as connection strings.

### Levee
- `WorkScope.Partition` and `WorkScope.Subscope` read a scope key of two parts, `partition:subscope` (a tenant and its
  mode), split at the first `:` as the database's partition policy splits it;
  `WorkScope.Partitioned(partition, subscope)` makes one, refusing a partition that holds the separator. An app reads
  its scope's parts from these, never by parsing the key.
- `BilledSend.Connection`: the connection a billed send was made with, as its `ProviderCredential` named it; null for
  the provider's own credentials.
- **Settings declared as a schema, and a start refused naming everything missing:** `[Settings("Acme")]` on a sealed
  record makes its parameters the app's settings, each read from `Acme:Parameter` (`Acme__Parameter` in the
  environment), required unless it's nullable or has a default, converted to its type (text, a number, a `bool`, a
  `TimeSpan`, a `Guid`, an absolute `Uri`, an enum). The project's generated registration binds it and registers it as
  itself, so a handler or an adapter takes the record by constructor. A Host's start checks every record with every
  port's setting, before anything listens, and refuses with one message naming each key that's unset or doesn't convert,
  in both its forms, then `Fix:`; a Host built but never started checks them before its first operation; a Tool checks
  its own as it composes and the rest as it resolves them; a hosted service that takes a record before the start's check
  is refused with the same whole message. `[property: Secret]` on a parameter (or on the interface member it implements):
  the record's printing is generated with the secret left out (`Key = [secret]`), and no message shows its value.
  `Adapter = typeof(...)` names the adapter a record is for, which is then bound and checked only where its port's
  setting names that adapter (`PortSelection.Chooses`): unset, it names none. Text is bound as written, an enum only by
  one of its names. A record registered by hand as well as bound is refused: before its binding as the app composes, after it as the app starts.

- **A read's result cached by declaring it:** `[Cached(Seconds = n)]` on a read's `[Operation]` record. The dispatcher
  answers a kept result after the access policy and admissions allow the call, without running the handler, and keeps a
  result once its read-only transaction ends, keyed by its input (canonically), its caller as the whole principal (unless
  `Shared = true`, one result for every caller in the scope), its scope, the database its transaction read (server,
  database, role, search path), the build that answered it (the app's assemblies the process runs, `LeveeOptions.AppVersion`)
  and its partition's generation with the one every scope shares, read before the admissions; hashed, so no input or
  subject is in a key. A read that sends another beyond its partition keeps nothing. A result holding
  `[Personal]` data is kept in the process alone. A store that fails is logged and answered as a miss; the read stands.
  The span says `levee.read_cache` (`hit`, `miss`). The catalog refuses `[Cached]` on a write, a subscription, a platform
  read, or for under a second or over a day, as LEVEE121 does.

### Levee.Http
- `ProviderRequest.PostForm(path, record)`: a form-encoded body (`application/x-www-form-urlencoded`), an OAuth token
  endpoint's. Each member of the vendor's record is a field, named as the provider's wire names it and written as one
  value, a null one left out; a member that isn't one value is refused before anything is sent, as LEVEE023 refuses it
  at the build. Never logged, traced or recorded, as no body is.
- `ProviderCredential` and `ProviderRequest.WithCredential(credential)`: a credential chosen per call (a tenant's own
  key), made at the adapter's edge as `Bearer(connection, token)`, `Header(connection, name, value)` or
  `Query(connection, name, value)`. Sent where the vendor reads it, on every attempt, and nowhere else; it prints as its
  connection alone. A billed send's record keeps the connection, and the call's span tags it
  `levee.provider.connection`. The last handler before the wire holds the credential as it was taken: a handler of the
  provider's that rewrites it (its own authentication, on any attempt) is refused there, since the vendor would
  authenticate another connection than the record names. A credential named by itself is refused where it's made; a
  header set by hand where it goes, or a second credential on one request, before anything is sent.
- **A vendor is sent no trace context.** .NET's own handler wrote the current trace into every provider request
  (`traceparent`, `tracestate` and each baggage item, a caller's among them, as ASP.NET Core read them from its
  request), with no OpenTelemetry SDK in the process; OpenTelemetry's HttpClient instrumentation wrote them again
  through the same handler, and ASP.NET Core's header propagation copied a caller's onto each request. The transport a
  provider's call goes out on is now held as the call first goes out on it, whatever a factory filter put there: a
  `SocketsHttpHandler` has no such handler (`ActivityHeadersPropagator = null`), and the headers are taken off every
  attempt just before it. The call is told by Levee's span, in the caller's trace; .NET's own span of each attempt isn't
  made for it (its metrics are). A primary `HttpClientHandler`, whose propagation is the process's alone, is refused
  before anything is sent: configure a `SocketsHttpHandler`. A transport of the app's own making (a test's fake) is
  handed the request without the headers.
- `AddLeveeProvider<TClient, TSettings>(settings => settings.Url, options)`: a typed provider client whose base address
  is read from the app's settings record as the client is first made, so a missing address stops the Host's start, not
  the first call. Its authentication takes the record too (a `DelegatingHandler` registered with `AddTransient` and
  `.AddHttpMessageHandler<T>()`).
- **A vendor's OAuth 2.0 client-credentials token is Levee's:**
  `AddLeveeClientCredentials<TSettings>(settings => new ClientCredentials(settings.TokenUrl, settings.ClientId,
  settings.ClientSecret), options => ...)` on a provider's registration, in place of an authentication handler. The app's
  client (its token endpoint, https, its id and its `[Secret]` secret) is read from the adapter's settings record and
  checked as the Host starts; `ClientCredentialsOptions` hold the scope, how the client authenticates at the token
  endpoint (`TokenEndpointAuthentication.Basic` or `.Body`) and `ExpirySkew`. Levee exchanges the token (RFC 6749 §4.4)
  through a typed client of its own, `<provider>_client_credentials`, on RFC 6749's wire whatever the provider's
  `Naming`; keeps it in the process per registration, had again a skew before it expires, by one exchange however many
  sends wait, a caller that stops waiting failing it for none of the others, counted in elapsed time and a day at most,
  a token answered empty or already expired handed to no one; and sends it as the request's one `Authorization`, over
  https alone, the provider's client and its token endpoint's each held to the origin registered. A 401 the wire saw lets
  the token go, so no other send takes it, and has another for one more send of the same bytes: two sends, each recorded
  where the action is billed, the first tagged `levee.provider.token_refused`. A Host whose provider's registration makes
  no https base address doesn't start. A request carrying a credential of its own is refused before anything is sent; a handler that changes the token, at the wire. No token or client secret is in a log,
  a span or an exception, and `ClientCredentials` prints neither its secret nor its address's credentials. No refresh
  tokens and no authorization-code or consent flow: those grants are [open](docs/decisions/oauth-authorization-code-and-refresh-token-grants.md).
- What leaves is held directly before the transport, past every handler of the provider's and any wrapper of its
  primary handler: its origin, by its address and by an explicit `Host` read raw, one value or none (a shared ingress
  routes by it), its key, its
  send id, its credential and a billed attempt's one hand-off. A wrapper that rerouted a request, or sent one attempt
  twice, did so after Levee's checks.
- A provider's name is one registration's: a second typed client of one name, or one named as a provider's token
  endpoint (`<provider>_client_credentials`), stops the app as it composes, so no log, ledger or token takes one's for
  the other's.

### Levee.Oxbow
- `LeveeEventOptions.DataSource` (`Func<IServiceProvider, NpgsqlDataSource>`): a drain's data source, built
  (`LeveeDataSource.Create(configuration, environment, "drain")`) rather than given as a connection string; made once per
  process and disposed with it. Exactly one of it and `ConnectionString` is set, or the drain's registration is refused.
- The jobs role's data source and each drain's are held to verified TLS by the Host's start, outside Development, with
  the app's; a jobs role whose server certificate the root doesn't sign is refused naming the root, not as a failed connection.
- A failed job's text never reaches Oxbow's span: what Levee hands Oxbow of an operation that failed is its code and
  trace alone, never its message, which Oxbow writes into its span's status while the span runs. An exception of Oxbow's
  own has its message taken off the status as the span stops, by a listener made as `AddLeveeOxbow` registers Oxbow,
  before any exporter it builds (open where an exporter's listener was made first).

### Levee.EntityFrameworkCore
- `EnableScopePartitionIsolation(table, column)` (`LeveeSchema.PartitionIsolation`): a table every subscope of one
  partition shares, its column held to the partition of the operation's scope key; another partition reaches none, a
  platform operation every row. Its policy is Levee's, so the grants and the Host's isolation check hold it as any other.
- `LeveeSchema.Roles(app, jobs)`: the app's login roles, made where they aren't (a login with no password) and held
  where they are to what the grants accept (no superuser, `bypassrls`, `createrole`, `createdb` or `replication`),
  refusing the owner itself; PUBLIC's `create` and `usage` on `public` and `temporary` on the database revoked, so a
  login Levee's grants don't name can't use `public` through PUBLIC. `dotnet levee dev` and `Levee.Testing` make their roles by
  it. Passwords stay the Tool's. Levee's grants check what PUBLIC reaches after Oxbow's, so with Levee in a schema of its
  own, a `security definer` function in `public` that Oxbow's grants make reachable is refused too.
- `levee_billed_send` keeps each send's `connection`, written by a seven-argument `levee_billed_send_begin`; alpha.6's
  six-argument one forwards no connection, and is granted beside it.
- A Host's start checks the app's settings records with its ports' settings, as one refusal
  (`OptionsValidationException`), before any hosted service starts.
- **`LeveeDataSource.Create(configuration, environment, login, o => ...)`**, the one way a data source is made: the
  server, database, root certificate and SSL Mode every login shares under `Postgres`, the login's own username and
  password under `Postgres:Logins:<login>`, every setting missing or not converting named at once (never a password's
  value). `SSL Mode=VerifyFull` outside Development, Prefer in it unless `Postgres:SslMode` says, and
  `GssEncryptionMode=Disable` (Kerberos loads `libgssapi_krb5`, which a chiseled image lacks). `o.Builder` adds what a
  connection string can't carry (a root certificate callback, a client certificate, a password provider, a type mapping);
  `o.VerifiedElsewhere = "<why>"` lets a data source something else verifies (a proxy beside the process) connect
  unverified, said with its reason at every start; the exemption is held by that data source, never by its settings.
- **Verified TLS at a Host's start, outside Development:** every data source Levee is handed (the app's context, each
  separate context, Oxbow's jobs role, each drain) is `SSL Mode=VerifyFull`, with a root certificate that can be read
  where one is named, or the Host doesn't start, one message naming each, before any of its checks connects (start checks
  may now gate the rest). A context whose connection the start didn't reach (one chosen per call) is held the same way
  before its first operation connects. VerifyCA is refused
  too: a cloud's bundle (RDS's) signs every instance in the region. A Unix socket passes. A server certificate the root
  doesn't sign is refused by the start's first connection, naming what it was verified against (a Root Certificate, or
  the OS's trust store) and the setting to set. Development alone connects unverified; the environment is the host's.
  A Tool, which has no start, is refused as its data source is made.
- `LeveeOwner.AcrossScopesAsync` refuses an owner's transaction that isn't verified TLS and that `LeveeDataSource` didn't make.
- **What a cached read is kept under:** `levee_read_generation`, the writes committed in each partition (what's before a
  scope key's first `:`, `''` for a write of no tenant's), a row added by a trigger on `levee_audit` in each write's own
  transaction, so it counts exactly when a write commits and never when one rolls back, and no write waits on another's;
  every sixteenth transaction folds the rows no other holds into one (`for update skip locked`). A billed send's record
  and its outcome count too, as `IBilledSends` reads them. The generation is
  their sum, as the reading transaction sees them. The runtime role reads only its own transaction's, through
  `levee_read_generations()`, and reaches the table not at all. `LeveeOwner.AcrossScopesAsync` counts in the shared
  generation, so the owner's work drops every kept read as it commits. `AddLeveePostgres` stores kept results in .NET's
  `HybridCache` (`AddHybridCache()`), in each process and the app's `IDistributedCache` where it registers one. Where the
  generations aren't installed or granted, nothing is kept, logged once.
- `AddLeveeSeparateContext<T>((provider, options) => ...)`: a separate context configured with the container's services,
  so its role's data source is registered once rather than made for each context.
- **The connection beside an operation's verifies the server as the operation's does.** A billed send's record is
  written on a pool of its own; it was a clone of the operation's connection, which keeps the data source's SSL options
  and client certificate callbacks but not a root certificate callback (`UseRootCertificateCallback`), so with one and no
  Root Certificate in the connection string its TLS handshake failed. For a data source `LeveeDataSource` made, it's now a
  twin built the same way.

### Levee.Analyzers
- LEVEE023 holds `ProviderRequest.PostForm`'s record as a vendor's body, and each member the wire writes to one value:
  text, a number, a boolean, an enum, a `Guid` or a date (`VendorBodies.FormValue`, shared with the client's check). The
  members are the wire's: a public property, any property or field marked `[JsonInclude]`, and one `[JsonIgnore]` skips
  only when it says always.
- LEVEE023 refuses `Error.Unavailable(code, message)` (or `Error.Of(ErrorKind.Unavailable, ...)`) made in a read,
  whatever takes the `ProviderReply` (the lambda handed to `SendAsync`, one kept in a local, a method or local function
  handed as a method group): what the read is handed came after Levee answered what's transient, so a vendor's refusal is `Validation` or
  `reply.Unexpected(...)`, and only a wait the vendor names is `Unavailable`, with it. An adapter that answered a key
  refused, or input the vendor can't serve, as `Unavailable` no longer builds: its callers retried the same refusal, and
  a billed action was billed for each.
- The generator writes each contract member's own `[Description]` into the build's contract, as its `description`.
- LEVEE120: a `[Settings]` record is a sealed record class of its own (top-level, internal or public, not generic,
  deriving nothing), each parameter one setting and each key once whatever its case or its environment spelling (no `__`), `partial` with no printing of its
  own when it holds a `[Secret]`, no default on a secret but a nullable one's `null`, one per section across what the root composes, and declared
  where a composition binds it (Application, Adapter, Infrastructure, Composition, or a Host or Tool that composes an
  application itself); its `Adapter` an adapter of its own project. A port chosen by a key that's a record's secret is
  refused. Binding one by hand (`SettingsBinding.Add`, `new SettingsRecord`, `[assembly: LeveeSettings]`) is LEVEE020,
  with a fix of its own.
- LEVEE039: a setting read by name (`IConfiguration`'s indexer, a section's `Value`, `GetValue`, `GetSection(...).Bind`
  or `Get<T>`, `GetConnectionString`, `Environment.GetEnvironmentVariable`) outside where the app composes (an
  `[AdapterSetup]`, and in a Composition, Host or Tool its `Program` and the methods that take a builder or the service
  collection, never a request's callback; a provider's `TryGet` and method groups included)
  fails the build, its fix the `[Settings]` record the key would be a parameter of. A Web, a Client, a Projection and
  tests aren't held to it.
- LEVEE040: Npgsql handed a connection string by hand (`NpgsqlDataSource.Create`, a data source builder,
  `AddNpgsqlDataSource`, `UseNpgsql(connectionString)`, and in a Tool `new NpgsqlConnection`) in an Adapter,
  Infrastructure, Composition, Host or Tool fails the build, its fix `LeveeDataSource.Create`, shaped for a Tool's host
  where it's a Tool. EF's design-time factory is left out.
- LEVEE037: a `[Secret]` setting with a value in one of the project's `appsettings*.json`, Development's and a test's too, fails
  the build at that value, its message naming the environment variable and `dotnet user-secrets` instead. An empty
  value or `null` sets nothing. `Levee`'s build gives the analyzers each `appsettings*.json` in a roled project's
  directory.

- LEVEE038: a cache keyed by a string alone (`IMemoryCache`, `IDistributedCache`, `HybridCache`, `ObjectCache`)
  declared, made or reached in Kernel, Contracts, Domain, Application or an Adapter fails the build, its fix `[Cached]`
  on the read.
- LEVEE041: `context.Principal` or `context.PrincipalAs<T>()` read in the method handling a `[Cached(Shared = true)]`
  read, its lambdas and local functions included, fails the build: the first caller's result would be every caller's.
- LEVEE121: `[Cached]` on a write, a subscription or a platform read, or for under a second or over a day (86400).

### Levee.Cli
- **`dotnet levee dev` starts each watch once the one before it has built:** its watch started the app (`Waiting for
  changes`) or said the build failed, the app listened, or the watch ended. dev sets
  `Logging__LogLevel__Microsoft.Hosting.Lifetime=Information` for each, so an app whose settings quiet that log still
  says it listens: SDK 10.0.100's watch says `Waiting for changes` only when verbose.
  Every `dotnet watch` builds everything its project references before it starts the app, so three started together
  built the projects they share at once, and one failed on a file another held (`The process cannot access the file
  ... Acme.Web/bin/Debug/net10.0/...`), then waited for a save; dev never said its processes listen. Its own build of
  the solution first didn't prevent it: whenever the watches' builds do real work (an SDK other than the one dev's build
  ran on, a file saved meanwhile) they collide. Seen as `ScaffoldDevTests` hanging on Linux CI, whose runner has SDK 11
  beside the repo's SDK 10, so every watch restored and rebuilt.
- **`dotnet levee dev` makes the app's container again when only its volume is left** (the container deleted, as Docker
  Desktop's delete does). It asked `docker inspect` by name, which answers with the volume of the same name, and failed
  with a `KeyNotFoundException`; it asks for a container (`docker container inspect`).
- The Cli tests: a dev that never says its processes listen fails with what it said, the step it was in and every
  process with the pipes it holds; a killed process is waited for until it's gone or a zombie, since a grandchild's new
  parent reaps it when it gets to it.
- `dotnet levee dev` gives each Host it provisions for the Postgres settings `LeveeDataSource.Create` reads
  (`Postgres__Host`, `Port`, `Database`, `SslMode=Disable`, and `Postgres__Logins__app__*` and, with jobs, `__jobs__*`),
  and its Tool the owner's (`Postgres__Logins__owner__*`), where it gave `ConnectionStrings__*`. A Host with a
  `Postgres:Host` of its own keeps its database; a login its appsettings.json names that dev doesn't make is named for
  the developer to set.
- `dotnet levee new` composes with `LeveeDataSource.Create(configuration, environment, "app")` (and `"jobs"`), its
  Composition's registration taking the host's environment; its Tool composes on `Host.CreateApplicationBuilder(args)` and
  migrates on the owner's data source; its appsettings.json names the `Postgres` settings; its pipeline fixture gives the
  Host `LeveePostgres.Settings`.
- `dotnet levee db roles <role> [--jobs-role JOBS]` prints `LeveeSchema.Roles`; `dotnet levee db isolate ... --partition`
  prints `LeveeSchema.PartitionIsolation`.
- `catalog.json` carries each member's `description`; `levee diff` lists a description new, changed or gone as never
  breaking.
- `dotnet levee generate adapter`'s test fakes the vendor's wire with `Levee.Testing`'s `VendorWire`, for its provider
  alone, composes in its constructor, and asserts its send's method, path and bearer key through the wire; the Test
  project gets `Levee.Testing` whether or not the vendor bills. It wrote a handler of its own into every test, wired with
  `ConfigureHttpClientDefaults`, which faked every client the app composes. A package version it adds to
  `Directory.Packages.props` goes in order among the Levee packages listed after `Levee`.
- `dotnet levee generate adapter` writes the vendor's address and key as a settings record
  (`[Settings("Acme", Adapter = typeof(AcmeHomePrices))] internal sealed partial record AcmeSettings(Uri Url,
  [property: Secret] string Key)`), the client's address from it (`AddLeveeProvider<AcmeApi, AcmeSettings>`) and its
  key handler taking it, where it read `configuration["Acme:Key"] ?? throw` in the handler's lambda, one key at a time
  at the first call.

### Levee.Testing
- `LeveePostgres` serves verified TLS: a CA of the container's own (`LeveePostgres.RootCertificate`) signs the server's
  certificate, and every connection string it gives is `SSL Mode=VerifyFull` against it, so a test's Host connects as
  production's does, in any environment. `LeveePostgres.Settings` are the Postgres settings `LeveeDataSource.Create`
  reads, for each of its logins (`owner`, `app`, and `jobs` and `drain` where there are those roles), `SslMode` VerifyFull.
- `BilledSendRecorder` keeps each send's `Connection`.
- `services.AddLeveeVendorWire("provider")` fakes one provider's wire, by its typed client's `[Provider]` name, and
  returns the `VendorWire`: that provider's primary handler alone, under Levee's pipeline (its timeouts, retries,
  handlers, billed record and key) as in production. Each send takes the next answer queued, in order: `Answers(status,
  record)` written as the provider's wire writes it, `AnswersJson(status, json)` and `Answers(status)` with a
  `retryAfter` and other headers, `Unreachable()`, `TimesOut()`. A send with no answer left is thrown, naming the send;
  an answer repeats only when it says so, `.EveryTime()` on the last one queued, so a vendor down for the whole call is
  tested without counting its retries. `Sent` keeps each attempt (`VendorSend`: its action, attempt, method, path, query, headers, body, `Read<T>()`,
  key, connection and operation), its path and query as they arrived; a header or query value a handler added, changed or
  appended to (its authentication, a per-call credential) is compared with `Carries(...)`, never read, so nothing the
  wire prints holds a credential. The wire is set after every configuration of its provider's client, so an app's
  `ConfigurePrimaryHttpMessageHandler` never displaces it. An `Authorization` is only compared, whoever set it, and a
  token exchange's `Body` has its client secret written `[secret]`, its field's name read as a form decodes it. A provider no typed client names, or a wire faked
  twice, is refused before anything is sent, each a run-time check of its own.

### Decisions
- Built: [a read's result cached, and dropped when a write commits](docs/decisions/reads-cached-by-the-dispatcher.md),
  [a vendor's OAuth 2.0 client credentials](docs/decisions/provider-client-credentials.md), superseding the
  adapter's token cache of [an OAuth refresh is two sends](docs/decisions/oauth-refresh-is-two-sends.md),
  [a form-encoded vendor body](docs/decisions/form-encoded-vendor-body.md),
  [isolation by the scope's partition](docs/decisions/scope-isolated-by-partition.md),
  [the app's roles made by Levee](docs/decisions/app-roles-made-by-levee.md),
  [a credential chosen per call, its connection on the billed send](docs/decisions/per-call-credentials.md),
  [a vendor's refusal never transient](docs/decisions/vendor-refusal-is-not-transient.md),
  [no exception text on the spans Levee enlists](docs/decisions/telemetry-beyond-levees-spans.md),
  [a vendor's wire faked in `Levee.Testing`](docs/decisions/vendor-wire-faked-in-levee-testing.md),
  [settings declared as a schema, and a start refused naming everything missing](docs/decisions/settings-declared-and-checked-at-start.md),
  [the database reached over verified TLS outside Development, from settings](docs/decisions/database-reached-over-verified-tls.md),
  declined earlier in this release as the connection string's.
- Held: [a client-credentials token endpoint](docs/decisions/client-credentials-token-endpoint.md), in the Host, through
  one internal operation that answers every refusal alike and in the same time;
  [an OAuth refresh is two sends](docs/decisions/oauth-refresh-is-two-sends.md), Levee's for client credentials;
  [an adapter chosen per call](docs/decisions/adapter-chosen-per-call.md), a router of the app's over `IAdapters<TPort>`;
  [a scope's parts as the app's own types](docs/decisions/scope-read-in-parts.md);
  [descriptions from a data dictionary](docs/decisions/vocabulary-describes-contract-members.md), each member's
  `[Description]` naming its term.
- Open, with a consumer now: [a list's items shown taking null](docs/decisions/nullability-inside-result-collections.md),
  what the wire accepts today.
- Open: [OAuth's authorization-code and refresh-token grants](docs/decisions/oauth-authorization-code-and-refresh-token-grants.md),
  with what three reviews found a grant kept between nodes must hold.

### Levee.Web
- The web tests: where `LEVEE_BROWSERS=required` (CI), a sample web that couldn't be built (no Node.js or pnpm) fails
  the browser tests rather than skipping them. CI's web job runs in Playwright's image, which ships the browsers but no
  Node, and passed with every browser test skipped. Its `playwright install --with-deps` had taken up to 18 minutes.

## 0.0.1-alpha.6 (2026-11-30)

The web: a `Web` role and `Levee.Web` ([the roadmap](docs/roadmap.md#001-alpha6)).

**Upgrading:** an installation from alpha.5 runs `LeveeSchema.Upgrade` as the owner (`migrationBuilder.UpgradeLeveeSchema()`),
then Levee's grants again, as before. It adds the audit's `ui` column (`jsonb`) by its definition alone, so no record from
before is rewritten and each keeps `ui` null, and makes `levee_audit_write` keep it. Until it's run, alpha.6 audits through
the writer the installation has, which keeps no `ui`, and a drain reads every record's `ui` as null.

### Levee
- Product events' `ui` (`ProductEventUi`, which `ProductEvent.Ui` was reserved for as `JsonElement?`): the web, page and
  element an operation a web sent came from, as the web says: the web's application name (`web`,
  `IHostEnvironment.ApplicationName`, so an app's webs are told apart), the page's route template (`route`, never its
  path or query) and the htmx trigger's `trigger_id` and `trigger_name` (`HX-Trigger`, `HX-Trigger-Name`). On a
  committed write's event, read from its audit record's `ui`, on an observed call's, and on a stream's opening; null for
  a call no web sent. Asserted by the client, so analytics alone: nothing authorizes, scopes or decides by it. A reader
  ignores a member it doesn't know, so a web newer than its platform is read without its `web`, never refused.
- `LeveeErrors.AntiforgeryInvalid` (`antiforgery.invalid`, Validation): what `Levee.Web` refuses a request that isn't a
  GET with, without its page's antiforgery token or with one no longer valid; listed in
  [the error codes](docs/reference/errors.md) as a web's own. It's not in `LeveeErrors.All`: no operation answers it, so
  none counts as declaring it.

### Levee.Client
- A web's calls carry the web, page and element they came from as one header, `Levee-Ui`, set for each request by
  `Levee.Web`; internal, since no app sets it. Each fact is bounded and checked before it's sent.

### Levee.AspNetCore
- `MapLeveeOperations` reads `Levee-Ui` on a call and a stream's opening: kept when well-formed (a route template of 256
  characters at most, with no `%`, `#` or `?` outside a parameter; a trigger of 128 at most, letters, digits and `-_.:[]`;
  a web's name of 128 at most, letters, digits and `-_.`; 1024 characters in all), dropped otherwise, never the call's
  failure.

### Levee.Web (new)
- The plumbing every app's web rewrote, for a project that references it: `AddLeveeWeb()` and `app.MapLeveeWeb<App>()`.
  Razor components rendered on the server, statically; Vite's build linked from its manifest by `<ViteAssets />` (styles
  in the head, the build's hashed assets served `immutable`, an element's chunk never preloaded), and in Development the
  dev server's URLs on the host's own origin, Vite and its HMR websocket proxied by the host. The host runs the web's Vite
  in Development only (installed when the web's `node_modules` has no Vite; its output the host's log; its tree killed on
  stop; Vite exits when the host's pid does), never under a test server; Node missing or too old refuses the start with
  its `Fix:`, and so does pnpm missing with no corepack to provide it. Outside Development, a web starts only with Vite's
  manifest, its entries and every file they link (startup checks, area Webs).
- pnpm is the package manager Levee defaults to. The lockfile that says how a web's packages install is the nearest from
  its `ui/` up to the app's root (the directory with its solution), so a workspace's at the root is every web's, and
  installs run where it is, with the manager it names: `pnpm-lock.yaml` pnpm (or `corepack pnpm` when pnpm itself isn't
  on the PATH), `package-lock.json` npm, `yarn.lock` yarn; with none, pnpm. Development installs as one would by hand
  (`pnpm install`), a publish exactly the lockfile (`pnpm install --frozen-lockfile`, `npm ci`). Vite runs as the web's
  own, from its `ui/`'s `node_modules` (or one a workspace hoisted)
  ([the decision](docs/decisions/web-packages-are-one-pnpm-workspace.md)).
- `dotnet publish` builds the web's assets: the package's `LeveeWebBuildUi` target installs from the lockfile, once per
  workspace for every web a build publishes, and runs `vite build` into `wwwroot/dist`, published with its manifest
  (`LeveeWebSkipUi=true` where a Node stage builds them). No lockfile fails it with its `Fix:`, as does pnpm missing.
  Every build copies Levee's runtime, Vite plugin and theme into the web's `ui/.levee` (ignored by its own `.gitignore`);
  nothing ships to npm. Levee.Web's sample and the docs' web are pnpm's (`pnpm-lock.yaml`), built so by its tests, which
  say why they skip without pnpm or corepack.
- htmx: `HtmxRequestExtensions` (`IsHtmx`, `IsHtmxBoosted`, `IsHtmxHistoryRestore`, `WantsFragment`, `HtmxTarget`,
  `HtmxTrigger`, `HtmxTriggerName`, `HtmxCurrentUrl`), `HtmxResponseExtensions` (`Trigger`, typed below, adding up
  into one `HX-Trigger`; `HxRetarget`, `HxReswap`, `HxLocation`, `HxRedirect`, `HxRefresh`, `HxPushUrl`,
  `HxReplaceUrl`), `LeveeResults.Fragment<T>()`, `LeveeResults.Invalid<TForm>()` (the form again, 422, swapped where it
  is), `LeveeResults.Failure(error)` (to htmx the problem at its kind's status, a sign-out reloading the page; to a page,
  its status for the app's status pages) and `LeveeResults.Answer(result, ok, invalid)`. Antiforgery on every request
  that isn't a GET (htmx's header from `<ViteAssets />`'s meta; an endpoint that takes a post from elsewhere says
  `DisableAntiforgery()`), and `HttpContext.RotateAntiforgery(user)` after a sign-in mid-page. Each request's calls
  through `LeveeClient` carry the web's application name, its page's route template and htmx trigger (`Levee-Ui`). A
  request refused for its antiforgery token is `LeveeErrors.AntiforgeryInvalid`.
- The theme: `LeveeTheme`, the roles every page is styled by (colors, light and dark; radii; fonts; a card's shadow),
  each required, emitted by `<ThemeVariables Theme="..." />` as `--theme-*` variables; Levee's `theme.css` maps
  Tailwind v4's theme onto them with Tailwind's defaults removed, so one stylesheet serves every brand.
- Live pages: `LeveeClient.Live(subscription, ...)` opens a subscription as the page's caller and streams it to the
  browser as server-sent events for htmx's SSE extension (what it sends, below). Ended for a reason
  that may pass, the browser opens it again; refused (a recheck, a sign-out), its last event is `levee:closed` with the
  problem and the browser doesn't. `LeveeWebOptions.LiveKeepAlive`, `LiveRetry`.
- The script runtime, TypeScript in the package: `LeveeElement` (one `AbortController` per connection: `signal`,
  `on`, `every`, `later`, `observe`), the loader (a file in `ui/src/elements` is its tag, loaded the first time a page
  shows it; nothing else defines elements), htmx configured once (eval and script tags off, 422 swapped with error false,
  history from the server, settle delay 0, attribute inheritance off), Levee's own morph extension (idiomorph's
  evaluates its config) with one policy, `data-client-owned` (attributes, or `children`, a morph leaves), and a morph
  with no extension in scope loud in development; the page-wide elements a layout shows: `<levee-toasts>`,
  `<levee-focus>`, `<levee-failure>`.
- `dotnet levee brief` lists a web's needs: pages a browser shows (`AddLeveeWeb`, `MapLeveeWeb<App>`, endpoints sending
  through `LeveeClient`), a form whose input may be refused (`LeveeResults.Invalid`), a live screen in a web
  (`LeveeClient.Live`), script a page runs (an element), and a brand's look (`LeveeTheme`)
  ([needs](docs/reference/needs.md)).

### Generator and analyzers
- A rule's `Fix:` names the developer's own code where the diagnostic knows it, so it pastes and builds: LEVEE025's
  stream rendering names the component; LEVEE035 the fragment a hand-written URL reaches, its route and the values the
  markup filled it with (`<HxRegion Get="@TicketList.For(Team)">`), and the fragment `FromRoute` was handed; LEVEE036 the
  component, the data it loads and the send it awaited (`@inherits Fragment<IReadOnlyList<TicketRow>>` with
  `LoadAsync(ct) => Platform.SendAsync(new ListTickets(Team), ct)`); LEVEE101 the handler class to write
  (`internal sealed class CloseTicketHandler : IOperationHandler<CloseTicket, int>`); LEVEE119 the record an anonymous
  type declares, with its members and the values tracked, and the type a hand-written event name is (`e.Is<CreateOrder>()`);
  LEVEE023 the action's name, client and key; LEVEE006 the suppressed ids; LEVEE108 the port's setting
  (`Providers:HomePrices`); LEVEE110 and LEVEE111 the code to declare; LEVEE118 the setup method. The Vite rules name the
  element's tag, the listener and event written (LEVEE033: `this.on(document, 'keydown', onKey)`), the path main.css
  imports a stylesheet by (LEVEE026) and the budget the page needs (LEVEE034). What a diagnostic can't know is a
  placeholder in one form, `<YourFragment>`, `<your-tag>`, never a name from Levee's docs (`ProductList`, `NoteView`,
  `Team`) or `...` for code ([writing a message](docs/contributing.md#a-rules-message)).
- A `Web` role (`<LeveeRole>Web</LeveeRole>`): a process serving pages, or the plumbing an app's webs share. It
  references Kernel, Contracts, Client and Web, and only a test or another web references it (LEVEE002). It reaches the
  platform only through `Levee.Client`: `Levee.Http` fails its build (LEVEE002), and so do `Levee.AspNetCore` and
  `Levee.Mcp`, which project the catalog through an in-process `Dispatcher`, so a process that references them is a Host
  (LEVEE002). Its packages are an allowlist, as the core's are (LEVEE008): the BCL, ASP.NET Core's shared framework and
  what it brings (`Microsoft.AspNetCore.*`, `Microsoft.Extensions.*`, `Microsoft.JSInterop`, `Microsoft.Net.Http.Headers`,
  `Microsoft.IdentityModel.*`), `Levee`, `Levee.Client`, `Levee.Web`, `OpenTelemetry*`, and the pure libraries its
  `<LeveeAllowedReferences>` names, which may not admit EF Core, Npgsql, `Microsoft.Data.*`, Dapper, Oxbow, Polly or a Levee
  package a web may not reference. EF Core, Npgsql, `Microsoft.Data.*`, `System.Data.SqlClient`, Dapper, Oxbow,
  `Levee.EntityFrameworkCore` and `Levee.Oxbow` are told they reach the database or the queue. It does no I/O of its own
  (LEVEE012): what sends HTTP is held by its type however it's come by, but the `HttpClient` the `LeveeClient`'s
  registration configures and a `DelegatingHandler` added to it; sockets, files, databases and processes are refused by
  name, as in the core; its console and environment are its own, and so is data protection's key ring (the
  `DirectoryInfo` and the certificate made in the arguments of `IDataProtectionBuilder`'s `PersistKeysTo*` and
  `ProtectKeysWith*`). It composes its own process, so it may take `TimeProvider.System` (LEVEE003) and locate services
  (LEVEE005); it drives no application (LEVEE013) and makes no principal the platform would run as, so LEVEE021 doesn't
  hold it, as it doesn't a Client. No existing role changes.
- The web's rules, held only in a project that references `Levee.Web`. In the build: LEVEE025 (an interactive render
  mode, Blazor's script, Razor Pages or MVC views), LEVEE026 (scoped CSS), LEVEE027 (a tag with the web's elements'
  prefix and no element file, an element file no markup shows; `<LeveeElementPrefix>`). In Levee's Vite plugin, from
  rolldown's parse: LEVEE026 (CSS imported from a script), LEVEE028 (a module's top-level side effect), LEVEE029
  (`customElements.define` by hand), LEVEE030 (an element file's shape: its tag, its default class extending
  `LeveeElement` named for it, its lifecycle left to the base), LEVEE031 (an element that renders: `innerHTML`, a shadow
  root...), LEVEE032 (one that fetches), LEVEE033 (a document or window listener without the connection's signal),
  LEVEE034 (a page's script over its budget, `levee({ scriptBudget })`). The plugin's messages are the descriptors',
  written to the package's `ui/rules.json` by `tests/Levee.Docs.Tests`, and print as MSBuild reads an error, so
  `dotnet publish` fails with the LEVEE id.
- LEVEE012's title is now "The core and a web do no I/O of their own", and LEVEE008's "The core and a web reference only
  the packages they may". LEVEE002's messages and LEVEE003's name what a Client or a Web does instead.
- A web's key ring may also name the certificates rotated out that still read its keys: the certificate made in
  `UnprotectKeysWithAnyCertificate`'s arguments is the key ring's, as `ProtectKeysWith*`'s is (LEVEE012).
- LEVEE027 holds an element across the app's shared Web project: a web's tag resolves against its own elements and those
  of each project with `Levee.Web` it references, and a shared project's element counts as shown when its own markup or a
  web's beside it shows it, refused where it's defined when none does. Its messages name the shared project.
  ([The decision](docs/decisions/web-markup-checked-in-the-webs-own-razor.md), held until now.)

### Levee.Cli
- `dotnet levee generate web <Name> [--public]`: a web, `src/<App>.<Name>` (role `Web`, `Microsoft.NET.Sdk.Web`), added
  to the `.slnx`, referencing Contracts, the shared Web project, `Levee.Client` and `Levee.Web`: `AddLeveeClient` with
  the Contracts catalog and the shared `ForwardCredentials` handler (`--public`: none, and no idempotency keys, for a
  site no one signs in to); a layout with `<ThemeVariables>`, `<ViteAssets />` and `<PageWide />`; its Vite project
  (`levee()` and Tailwind, `src/main.ts`, `src/main.css`, an element, `ui/src/elements/<prefix>-count.ts`); a page
  fetching `health.ping` through the typed client as a fragment, and a form answered 422 by `LeveeResults.Invalid`; its
  own port in `launchSettings.json`; and a test of its pages in the app's test project, through `WebApplicationFactory` against a
  stubbed platform. The first web also writes `src/<App>.Web`, a Razor library of the `Web` role: the theme
  (`Brand.Theme`), the handler, the page-wide elements (`<PageWide />`) and a shared element
  (`ui/src/elements/<prefix>-time.ts`). It refuses a name that's taken, `Web`, or a directory outside an app, with its
  `Fix:`, writing nothing. It builds clean, its test passing; Node.js and pnpm (or corepack) are needed to run it, not to
  build it. Each web's `ui/` joins the app's pnpm workspace: `pnpm-workspace.yaml` at the app's root, written with the
  first web and extended by the next (the shared project's `ui/` too, once it has a `package.json`), and a root
  `package.json` pinning pnpm (`"packageManager": "pnpm@10.34.9"`) for corepack. Its "Next:" says to commit
  `pnpm-lock.yaml`, at the app's root.
- **`dotnet levee generate live <Page> --from <Subscription> [--web NAME] [--list OPERATION]`:** a live page in a web
  (the app's only one, or `--web`'s) following a subscription in Contracts, its positional members the page's route
  (text, a `Guid`, an `int`, a `long`; any other refused with its `Fix:`): a list fragment, `<Page>List`
  (`Fragment<IReadOnlyList<TItem>>`, each item's members shown plainly), loading the list operation that takes what the
  subscription takes (`--list` names one; none is refused with the `generate operation` command that writes it, rather
  than a fragment reading the subscription's opening, a stream per render); the page's stream, `<Page>Live` (its
  `SseEvent` and `Map<Page>Live()`, mapped in `Program.cs` before the pages), pushing the list on each change; the page,
  the list its first paint inside `<HxRegion Push>` inside `<HxLive>`; and a test in the app's tests of the first paint
  and a push, against the stubbed platform, whose `StubPlatform` now streams a subscription (`Stream(subscription,
  events)`). It refuses a page, component or class name that's taken, writing nothing. `generate web` no longer writes a
  live page of its own (it was a feed of the subscription's items, a second shape): its "Next:" names `generate live`,
  as `generate operation --subscription`'s does beside a web
  ([the decision](docs/decisions/web-live-page-generated.md)).
- **`generate live`'s test has a value of every member type the contract language allows.** A trial's item with a
  `uint` version was written `null`, which the strict wire refuses, so the test failed until fixed by hand. Every integer
  width (unsigned too), `decimal`, `double`, `bool`, `char`, `Guid`, the dates and times, `Uri`, `Version`, `byte[]`,
  an enum (its first member), a nullable (a value), a list (one item), a dictionary, a nested record, a choice (its
  first case, with its `$type`) and a value object (its primitive, by its `Format` where it names one) is sampled as the
  wire writes it, held by a test that reads each back and writes it again. What it can't make one of (a value object
  held to a `Pattern`, a type Contracts and the projects it references don't declare) is a method the fixture calls,
  named for the member and throwing until it's written, which the command's output names with its `Fix:`. Contracts'
  types are read with those of the projects it references (a Kernel's typed ids), and an array member is read as one.
- **`dotnet levee generate action <Name> --on <Page> --operation <Op> [--set MEMBER=VALUE]... [--confirm Q]`:** a button
  on each row of a live page `generate live` wrote, which a trial named its hardest part to write by hand. A post
  fragment, `<Name>` (`Fragment<TResult>`), sending the operation as the page's caller, its input filled from the page's
  route, the row (each member it has by name; for an `IVersionedOperation` the version the reader saw) and `--set`, or
  left to its default; answering the list read again, which is what the stream pushes too. A stale version
  (`store.stale`) answers that list with the row as it is now and why nothing was done, and a refusal that list and the
  platform's message, each 422. The `<HxButton>` goes at the end of each row of the list, its URL the row's, so each
  push renders it at the row's version. A test of the send, the push and a stale version runs against the stubbed
  platform, whose `StubPlatform` (as `generate web` writes it now) refuses an operation (`Refuse(operation, error)`)
  and keeps each input (`Inputs`); one written before is refused with its `Fix:`. A member the row can't fill, a row
  value no URL carries, a versioned operation whose row has no version and a taken name are refused with their `Fix:`,
  writing nothing ([Webs](docs/web.md#actions-on-a-live-lists-rows), [the decision](docs/decisions/a-row-action-is-generated.md)).
- **`dotnet levee generate form <Name> --operation <Op> [--on <Page>] [--set MEMBER=VALUE]... [--web NAME]`:** a form
  sending one operation, which a trial assembled from seven pieces by hand. A post fragment, `<Name>`
  (`Fragment<TResult>`), sending the operation as the page's caller, its input the page's route (the operation's scope
  is never a field), `--set` and a field per member the reader types, each read as text and then as its member's type,
  one that doesn't read refused beside it before anything is sent: text, a number, a date, a time or an instant (read as
  UTC) by its input's type, a `bool` a checkbox, an enum a select, a value object that parses text (an `email` or `uri`
  `Format` its input's type), and a `Guid Id` the form's own, hidden, fresh each time and kept across a 422. Its form,
  `<Name>Form`, an `HxForm` whose fields are named by the keys the platform names the members by, so the platform's
  validation failure answers it again, 422, each error beside its field (`aria-invalid`, `aria-describedby`, so
  `<levee-focus>` moves to the first), what was typed kept, a refusal naming no field it shows above it. Done, it raises
  `<Name>Events.Sent`, an `HxEvent<<Name>Sent>` carrying what was sent, and a toast, and answers the form fresh. `--on`
  places it after an existing page's heading, or on a new page whose route carries the operation's scope. A test runs
  against the stubbed platform: a valid submit sends the operation, each field by its key, and raises the event; a
  refused one answers 422 beside its field with what was typed kept; each key the platform may refuse a member by marks
  its field. An operation held to a version (a row's action's), a member it can't fill, the scope where no route carries
  it, and a taken name are refused with their `Fix:`, writing nothing; a value object held to a pattern is a method the
  test calls, which the command names ([Webs](docs/web.md#failures-and-422),
  [the decision](docs/decisions/a-form-is-generated.md)).
- `dotnet levee new --web Site --web Admin` writes each web through the same generator after the backend; the wizard
  asks (`--web`). The scaffold's `AGENTS.md` names the webs and `dev`, and its "Next:" names `dev` (or `generate web`).
- `dotnet levee dev [NAME...] [--no-build]`: every Host and web of the app (or those named) under `dotnet watch` at once,
  after one build of the solution, each line prefixed with its project, each web's host running its own Vite on a port
  it picks; Node.js checked first when a web runs, with its `Fix:`; what any web's packages are missing installed once
  per workspace before the hosts start, so no two install it together (pnpm, or corepack, checked with its `Fix:`);
  Ctrl+C (or a terminal closing, or SIGTERM) stops every process with everything it started.
- **A web's Host URL is `Levee:Platform`** (the environment variable `Levee__Platform`), read by the web `generate web`
  writes, refused at its start without it (its `Fix:` names both), set by its page tests and by `dev`. `dev` gave each
  web `Platform`, and every environment variable a build runs with is an MSBuild property: `Platform` is MSBuild's CPU
  platform, so both webs of a trial built into `bin/http:/localhost:5100/` and the runtime refused them with an HRESULT.
  No variable `dev` sets is named as a property MSBuild or the SDK reads, held by a test against MSBuild's evaluation
  that also builds a web under them into its usual `bin/Debug`. A web written by an earlier alpha.6 build reads
  `Platform`: read `"Levee:Platform"` instead, in its `Program.cs` and its page tests' `UseSetting`
  ([the decision](docs/decisions/a-webs-host-url-is-levee-platform.md)).
- **`dev` reports what fails before it listens**, at once and apart from the other processes' lines: the project, its
  exit code (an HRESULT in hex too) and its last 20 lines but an exception's frames, with its `Fix:`. An app under its
  watch that exits before it listened, or whose build fails, leaves the rest running, since the watch starts it again
  on the save that fixes it; a `dotnet watch` that itself ends before its process listened stops the rest, and `dev`
  exits with its code
  ([the decision](docs/decisions/dev-reports-what-fails-before-it-listens.md)).
- **`check` runs beside `dev`**: its builds go to `bin/levee-check` and `obj/levee-check` (restored there too, its
  catalogs read from there), so they never race the watches' builds of the same projects, which held a web's static
  web assets' files when a trial checked while `dev` ran ([the decision](docs/decisions/check-builds-apart-from-dev.md)).
- A tool error that found no app at or above the directory says `Fix:` (run it inside a Levee app, where its `.slnx` is).

### Levee.Web, shared Web projects
- A web's build lists the projects with `Levee.Web` it references (each answers `LeveeWebProjectDirectory`) in
  `ui/.levee/shared.json` and `ui/.levee/shared.css`. `levee()` loads their `ui/src/elements` by tag (a virtual module,
  `virtual:levee/shared-elements`, the loader imports after Levee's and the web's own), holds their scripts to its
  rules, and lets the dev server serve them; `theme.css` imports `shared.css`, so Tailwind scans their markup, C# and
  scripts. A shared project's build copies the markup of the webs beside it into `obj/levee-webs.markup` for LEVEE027.
- Levee.Web's sample swaps its live list inside the element that fetches it (`hx-swap="morph:innerHTML"`): an outer
  morph replaced that element with the fragment, which has no `hx-get`, so the list stopped following the stream.

### Levee.Web, what the browser does itself
- View transitions, on by default: every swap htmx makes (a morph, a boosted navigation, a fragment) runs as one where
  the browser has `document.startViewTransition` (`htmx.config.globalViewTransitions`; one swap opts out with
  `transition:false`), and a navigation between pages by `@view-transition { navigation: auto; }`, which `<ViteAssets />`
  writes inline as the head's first rule ([from the trial](#from-the-alpha6-trial)). Neither for a reader who asked for
  less motion (`prefers-reduced-motion`: the swap's `htmx:beforeTransition` is cancelled, the opt-in is inside
  `@media (prefers-reduced-motion: no-preference)`). `LeveeWebOptions.ViewTransitions = false` turns both off:
  `<ViteAssets />` writes no opt-in, and `<meta name="levee-view-transitions" content="off">`, which the runtime reads.
- Speculation rules, on by default: `<ViteAssets />` writes a `<script type="speculationrules">` prefetching same-origin
  links as the pointer rests on them (`moderate`), never a link marked `data-no-prefetch` (or inside one), one htmx sends
  with another verb (`hx-post`, `hx-put`, `hx-patch`, `hx-delete`) or one it boosts. `LeveeWebOptions.Prefetch`
  (`Prefetch.None`, `Conservative`, `Moderate`, `Eager`).
- Menus, tooltips and disclosures are HTML's: `theme.css`'s `anchored` utility places a `popover` against the control that
  opens it (`popovertarget`), the control naming itself (`anchor-name`) and the popover it (`position-anchor`), flipped
  where it doesn't fit; where CSS anchor positioning isn't supported, the popover stays where the browser puts one. The
  scaffold's layout has a menu so, with no script.
- `LeveeElement.connectedMoveCallback`: an element a morph moves with `moveBefore` (idiomorph uses it where the browser
  has it) keeps its connection, and what a library built in it; without `moveBefore` a move is still a disconnect and a
  connect, the connection ended and `connected` run again.
- `static owns` on a `LeveeElement` (`static override readonly owns = 'children'`, or the attributes it sets): what the
  element, or a library it hosts, owns, written into its `data-client-owned` as it connects and kept there by every
  morph, though the server never renders it. In development, a morph about to put back what a script changed in an
  element that doesn't own it (an attribute, a node it added, text it wrote) is said in the console, once per element,
  naming the element, what changed and the `Fix:`; a swap's own changes, htmx's classes and an attribute the element
  owns aren't. A Chart.js canvas blanked by every live morph, with no word, was the trial's case. The docs' `x-ago` and
  the scaffold's shared time element declare `owns = 'children'`.
- LEVEE025 refuses streaming rendering in a web (`[StreamRendering]`, a `.razor` file's `@attribute` or a component's
  class; `[StreamRendering(false)]` builds): its updates come after `</html>` for Blazor's script to apply, which a Levee
  web doesn't load, so the page showed its placeholder for good, a boosted navigation too. What waits on the platform is
  a region that asks for itself (an `HxRegion`), as the scaffold's home page does
  ([the decision](docs/decisions/web-stream-rendering.md)).
- The runtime's own tests run its modules as a web's dev server serves them, in happy-dom (`src/Levee.Web/ui/test/runtime.test.js`):
  a move with and without `moveBefore`, a morph over what an element owns, the development warnings, view transitions.
- [Webs](docs/web.md): "Libraries in an element" (Chart.js and SortableJS, compiled in the docs' web: a library's setup in
  `connected`, what it owns, the warning, its weight against the budget), "Menus, tooltips and disclosures", "Moving
  between pages" and "A page that waits on the platform". Held: [a page streamed as it
  renders](docs/decisions/web-stream-rendering.md); open: [a tooltip shown on hover, with no
  script](docs/decisions/web-hover-tooltips.md).

### Levee.Web, htmx typed
- Fragments: a Razor component marked `[Fragment("/{tenant}/notes/list")]` (`Method = FragmentMethod.Post` for a form's
  or a button's) is mapped by `MapLeveeWeb`, in the web and each shared Web project it references, and rendered alone,
  whole, as `LeveeResults.Fragment<T>()` renders one. Its route's values bind to the `[Parameter]`s of their names, read
  back as their types (`string`, or `IParsable<T>`: a number, a `Guid`, a date, a value object), a value that doesn't
  read a 404; a post's other `[Parameter]`s bind to its form's fields by name (a repeated field to `T[]` or
  `IReadOnlyList<T>`), one that doesn't read refused as `input.invalid`. A post fragment wins over a page's own post at
  the same route. A route value no `[Parameter]` takes refuses the start (startup check, area Webs).
- `FragmentUrl` (its `Path` and `Method`; its text the path): what the build writes for each fragment, a static
  `For(...)` on the component taking its route's values, typed as the parameters (`NoteList.For(string tenant)`), escaped,
  dates and times as they read back. `FragmentUrl.FromRoute` is the generated code's, refused by hand.
- `.OrFail()` on a `Result<T>` (or its `Task`): the value, or the render ended with the failure, answered as
  `LeveeResults.Failure(error)` would be (the problem to htmx, the status to a whole page) by `MapLeveeWeb`'s pipeline,
  nothing the render wrote kept. A fragment gets its data through the `LeveeClient` before it renders
  (`Fragment<TData>`, [from the trial](#from-the-alpha6-trial)).
- `HxRegion` (`Get`, `Live`, its content the first paint), `HxForm` (`Post`, `On` for an element's event in place of its
  submit) and `HxButton` (`Post`, `Confirm`): each takes a `FragmentUrl` and writes htmx's request, target, trigger and
  swap itself. A region morphs its children (`morph:innerHTML`), so it stays the element that fetches, its trigger with
  it; a live one fetches again on its `SseEvent` (`sse:<name>`), and on load only without content. A form targets itself
  (`outerHTML`), a 422 swapped as a success; a button morphs the region it's in. Given an attribute of htmx's they write,
  or a URL of the other method, they refuse to render. `SseEvent`: a stream's event, named once for the stream and the
  regions that follow it, checked as a trigger can name it. The speculation rules' exclusion of `hx-post` holds for
  what the components write: they write the attributes plain.
- `<levee-focus>` reads the element htmx settled, not the swap's target: a form that replaced itself (`outerHTML`)
  focuses the first `aria-invalid="true"` field of the new form, where it looked in the old one, detached, and focus
  fell to the body; once per swap. Tested in Node (`src/Levee.Web/ui/test/focus.test.js`).
- LEVEE035, in a project that references `Levee.Web`: `hx-get`, `hx-post`, `hx-put`, `hx-patch`, `hx-delete`,
  `hx-target`, `hx-trigger`, `hx-select` and `hx-swap` (and `data-hx-`) written in a `.razor` file, given to a component,
  or named in a string (C# or `@code`) are refused, but `hx-target="this"`, `hx-target="closest x-tag"` naming an
  element of the web's, and, on an element with `sse-swap`, a swap that keeps it (`innerHTML`, `beforeend`,
  `afterbegin`, `beforebegin`, `afterend`, `morph:innerHTML`). A fragment whose route its URL can't be written for, a
  route value with no `[Parameter]` of a type a route carries, a fragment that isn't a component or is generic, and one
  whose parameters the build couldn't read are refused, each with its `Fix:`. `FragmentGenerator` writes the URLs: from
  a `.razor` file's `@attribute`, `@code` block, usings and namespace as Razor makes them, or a code-behind's symbols.
- Levee.Web's sample, the docs' web and `generate web`'s scaffold are on fragments and the components, building clean
  under LEVEE035; LEVEE025's, LEVEE031's and LEVEE032's fixes name them
  ([the decision](docs/decisions/web-htmx-is-typed.md)).

### Levee.Web, typed events and pushed fragments
- `HxEvent<TDetail>` (and `HxEvent`, with no detail): an event a response raises in the browser, declared once as a
  static field of the web or its shared Web project, raised typed with `Http.Response.Trigger(NoteEvents.Saved, new
  NoteSaved(...))`; `HxTrigger(string, object?)` is gone. Levee's own are `LeveeEvents`: a toast is
  `Trigger(LeveeEvents.Toast, new ToastDetail("Saved."))`, which `HxToast` was. The build writes each event the web and
  its shared Web projects declare into `ui/.levee/events.d.ts` (`EventGenerator`; a shared project's through its
  assembly metadata), augmenting `HTMLElementEventMap` and `DocumentEventMap`, its detail's members camelCase as
  `Trigger` sends them, so an element's `this.on(document, 'note-saved', e => e.detail.text)` type-checks;
  `tsconfig.base.json` includes it. A detail is a record of text, numbers, booleans, `Guid`s and dates (as text), lists
  and records of the same, any nullable; LEVEE035 refuses anything else (an enum, a dictionary, an `object`), a member
  sent as `target` or `elt`, a detail that isn't a record (htmx hands one as `{ value }`), a record that holds itself,
  and a name that isn't a constant ([the decision](docs/decisions/web-events-typed-once.md)).
- Fragments pushed over a live page's stream: `LeveeClient.Live(subscription, LiveEvent.Push(NoteEvents.Changed,
  NoteList.For(tenant)))` renders the fragment on the server, as the page's caller (the stream's request, its
  `HttpContext` cascaded), each time the subscription says something changed, and sends it as the event's HTML;
  `<HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed">` morphs it in (`sse-swap`, `morph:innerHTML`), no
  fetch of its own. `LiveEvent.Changed(event)` and `Live="@event"` stay for a region whose fragment depends on what the
  reader changes after the page loaded, which fetches itself again; `LiveEvent.Html(event, html)` and `<HxFeed
  Html="@event">` for HTML made as it goes, added to the end. `LiveEvent` and `LeveeLive` take an `SseEvent`, never a
  string. `FragmentUrl` keeps its component and route values for the stream to render it (`FromRoute` takes the
  component's type, as the generator writes it).
- A live page's stream sends nothing for what its subscription yields as it opens (the page rendered it), up to the
  platform's `following`; changes within `LeveeWebOptions.LiveCoalesce` (20 ms) of each other are one push or one
  signal; opened again after a failure that may pass (`Last-Event-ID`, or the runtime's `levee-reopened` on a stream
  htmx opens anew), the page is brought up to date once. A push whose fragment is refused closes the stream for good
  with its problem, as a recheck's refusal does ([the decision](docs/decisions/web-fragments-pushed-over-the-stream.md)).
- `<HxLive Stream="...">` opens a page's one stream (`hx-ext="sse"`, `sse-connect`); LEVEE035 refuses `sse-connect`
  and `sse-swap` written by hand, and no longer leaves an `hx-swap` beside `sse-swap` to the markup.
- A post fragment's refusal: `Http.Refuse(error)` answers 422 with a validation failure's errors by field (any other
  failure fails the render, as `.OrFail()` does), `Http.Refuse("text", "Write something first.")` the web's own; the
  form reads the `FormRefusal` it returns, `Refused.For("text")` beside its field and `Message` of the whole
  ([the decision](docs/decisions/web-form-refusal.md)).
- Levee.Web's sample, the docs' web and `generate web`'s scaffold raise typed events and refuse with `Http.Refuse`, and
  write no `sse-*` by hand: the sample's and the docs' live lists are pushed, the scaffold's live page a feed.
- The build declares every element a web shows, its own and its shared Web projects', in `ui/.levee/elements.d.ts`
  (`'acme-count': InstanceType<typeof import('../src/elements/acme-count').default>;`), written on every build beside
  `events.d.ts` and included by `tsconfig.base.json`, so `document.querySelector('acme-time')` is an `AcmeTime` in any
  of the web's scripts and the build's `tsc` holds it. An element file's own
  `declare global { interface HTMLElementTagNameMap { ... } }`, which could name another class or a stale tag and
  compile, is LEVEE030's now (`WebElementTypes`: delete the map, and the block once it's empty); LEVEE030's shape Fix no
  longer tells an element to write one. The scaffold's elements, the sample's and the docs' declare none.

### Levee (subscriptions)
- A subscription's stream over HTTP says where its handler has sent what is and follows what changes: one `following`
  event, once the handler first reads the signals it watches (`IChangeSignals.WatchAsync`), or before its first item
  when it watches none. `LeveeClient` skips it, as it does a keepalive, and tells `Levee.Web` (internal) which items
  came after it. In process, a subscription's items are its items alone.

### Documentation
- [Webs](docs/web.md): a guide in the template. The stack and why, several webs and the shared Web project, the dev
  loop, scripts as elements, styles and the theme, htmx's defaults, live pages, failures and 422, antiforgery, and what
  holds it, the `Web` role apart from `Levee.Web`'s rules. Its code is `docs/Examples/Examples.Web`, a web as an app
  writes it (a theme, a layout, a page, a fragment sending an operation, a form answered 422, a live page over
  `WatchNotes`, an element), built in the solution with Levee's analyzers; `Levee.Web.Tests` runs its Vite build, so its
  scripts are held to the plugin's rules, and typechecks them. A page's snippets are Razor and TypeScript too
  (`@* begin-snippet: name *@`, `// begin-snippet: name`), each fenced in its language.
- [What a web is, beside the platform](docs/decisions/a-web-is-a-driving-adapter.md): a driving adapter, which owns no
  data, calls no vendor from the server and hosts no dispatcher; why the role's allowlist, key ring and references are
  what they are, and why Polly isn't on it.

### From the alpha.6 trial
- **A web's `dotnet build` holds its scripts to the rules** (LEVEE026, LEVEE028 to LEVEE033), not only Vite: Levee.Web's
  `LeveeWebCheckScripts` target runs the plugin's checks (`ui/.levee/check.js`, no bundle) over the web's `ui/src` and its
  shared Web projects', each problem an MSBuild error with its LEVEE id at the file and line, again only when a script
  changed (`obj/levee-web-scripts.checked`). A script's error leaves the build going, so the compiler's rules are
  reported beside it. Without Node.js, or before the packages are installed (Vite's parser is what it reads with), a
  `LeveeWebScripts` warning says the rules didn't run and how to fix it, and `dotnet levee check` names the web as
  incomplete until they have; `<LeveeWebCheckScripts>false</LeveeWebCheckScripts>` turns them off. LEVEE034, a page's
  budget, needs the bundle, so it stays `vite build`'s and `dotnet publish`'s, as its docs say.
- **A web's build typechecks its scripts.** `e.detail.titel` (for a record's `Title`) passed `dotnet build`,
  `dotnet levee check` and `dotnet publish`, and the toast showed "undefined": only a separate `tsc --noEmit` caught it,
  though Levee writes the `.d.ts` it failed against. Levee.Web's `LeveeWebCheckTypes` target runs
  `tsc --noEmit -p ui/tsconfig.json` with the web's own TypeScript (`ui/types.js`, run from the package), after the
  compile has written `ui/.levee/events.d.ts`, so a listener is held to the server's record as it is now; again only when
  what it reads changed (`obj/levee-web-types.checked`). Each error is TypeScript's, an MSBuild error at its file, line and
  column with its `TS` code, no LEVEE id. `dotnet levee check` lists them as findings (`TS2551 (1), a web's TypeScript`)
  and its verdict says the web's TypeScript has errors; `dotnet publish`'s `LeveeWebBuildUi` runs it before `vite build`
  and stops there. Off with the script rules (`LeveeWebCheckScripts=false`) and quiet when they are (no Node.js, no
  packages); a web with packages but no `typescript`, or no `ui/tsconfig.json`, is warned (`LeveeWebScripts`), so check
  isn't green. The scaffold's and samples' `tsconfig.json` extend `.levee/tsconfig.base.json`, `strict`, and an event's
  detail is typed member by member, so a misspelled member is an error; the scaffold's web test misspells one and sees
  the build and the publish fail.
- **Each web's cookies are its own.** Signing into Admin signed Portal out in the same browser: both on localhost, where a
  browser sends a host's cookies to every port, with one cookie name. The Development sign-in's cookie is
  `.Levee.DevelopmentSignIn.<ApplicationName>` and `AddLeveeWeb`'s antiforgery cookie `.Levee.Antiforgery.<ApplicationName>`
  (`IHostEnvironment.ApplicationName`, anything a cookie name can't hold made `-`), where they were one name for every
  web, and ASP.NET's, named for the key ring. A name the app sets itself stays; they're the only cookies Levee.Web sets.
- **A navigation's view transition opts in first.** In Chromium the page a navigation left started its transition and the
  page it arrived at skipped it; the trial's fix was an opt-in early in the head. `<ViteAssets />` writes
  `<style>@media (prefers-reduced-motion:no-preference){@view-transition{navigation:auto}}</style>` before anything
  else, when `LeveeWebOptions.ViewTransitions` is on, and `theme.css`'s copy (with the rule that undid it) is gone. A
  browser test holds a navigation's and a boosted one's transitions finishing, not skipped, in Chromium and WebKit.
- **The script rules hold however a global is reached:** LEVEE033 a listener on `const d = document`, `document.body`'s
  name or `this.ownerDocument`; LEVEE032 `fetch` by another name (`const get = globalThis.fetch`,
  `const { fetch: get } = window`, an alias of an alias) or passed on (`run(window.fetch)`, `window.fetch.bind(...)`);
  LEVEE031 DOM an element builds (`document.createElement`, put in with `append`, `appendChild`, `replaceChildren`,
  `insertBefore` and the like), said once per element made, where moving what the server rendered and setting text
  stay allowed. A package's code, under `node_modules`, is never held.
- **A web is a project whose `ui/` has a Vite config** (`vite.config.ts`), no longer any with a `ui/package.json`: a
  shared Web project's own `ui/package.json`, where a shared element's npm dependency goes as a member of the app's pnpm
  workspace, made every shared element read as unused (LEVEE027) and copied Levee's runtime into it. `generate web`
  adds it to `pnpm-workspace.yaml` when it's there ([Webs](docs/web.md#several-webs-and-the-shared-web-project)).
- **Messages:** LEVEE028 names a library's setup (`Chart.register(...)`, `dayjs.extend(...)`) at a module's top level and
  where it goes (the element's connected hook, where registering again is a no-op); LEVEE008 in a web refuses Polly
  however it came (`Microsoft.Extensions.Http.Resilience` brings it) with the real cost: the `LeveeClient` already
  retries under one idempotency key, and a retry wrapped around it sends a write again under another; LEVEE003 in a web
  gives a web's fix (`Guid.CreateVersion7(TimeProvider.System.GetUtcNow())` or an injected `TimeProvider`, a form's id
  rendered by the server so a resubmit conflicts); LEVEE031's fix names `document.createElement`.
- **A Development sign-in for webs and Hosts.** A scaffolded web forwarded the browser's `Authorization` header, which
  browsers never send, so it could reach only `anyone` operations. Now the web holds its user's session and
  `ForwardCredentials` forwards the access token the sign-in saved as a bearer token (`GetTokenAsync("access_token")`),
  as the app's own sign-in (OpenID Connect with `SaveTokens`) will. In Development, `Levee.Web`'s
  `AddAuthentication().AddLeveeDevelopmentSignIn(fields)` and `MapLeveeDevelopmentSignIn()` (`/_levee/sign-in`, no
  password; `/_levee/sign-out`) save a Development token carrying the fields the app names (`DevelopmentSignInField`: a
  claim's name, a label, what the form holds first), and `Levee.AspNetCore`'s `AddAuthentication().AddLeveeDevelopment()`
  makes each a claim of its name, which the Host's own delegate to `MapLeveeOperations` turns into its principal, as it
  does the identity provider's token. The mechanism is Levee's and the shape the app's: Levee names no field, so an app
  of orgs and workspaces, or with no tenants, signs in as itself. A sign-in naming none is the form again; with no field,
  a field twice, or `returnUrl` as a name, registering it is refused with its `Fix:`, and so is mapping its endpoints
  with none registered. Each refuses to start outside Development (startup check, area Security). `new` writes the
  Host's (`UseAuthentication`, a `Member` principal (with `--composition`, Composition's, internal and visible to the
  Host), `Authentication.Principal` reading the claims `sub` and `tenant`, an `AccessPolicy` granting `member` in the
  caller's own tenant), `generate web` the web's, asking for `sub` and `tenant`: all of it the app's code, to change or
  delete. A `--public` web, and every web `new` writes for a Host that serves no HTTP, has no sign-in. The web's page
  tests sign in and see the token forwarded; `Levee.Tests` runs a member's operation from a signed-in web through a Host
  in the scaffold's shape, an org's workspace and a subject alone
  ([Webs](docs/web.md#signing-in), [the decision](docs/decisions/web-development-sign-in.md)).
- **A caller who didn't sign in is sent as no one.** A trial's published web, with no identity provider configured yet,
  threw on an anonymous `anyone` operation: the scaffold's `ForwardCredentials` asked for the saved token, and with no
  authentication scheme registered, asking throws. It asks only of a caller who signed in now, so an anonymous call goes
  through carrying no credential, in Development and published, with or without an identity provider. The scaffold's
  page tests hold it, the trial's case included; so does `Levee.Tests`, against a Host.
- **No fixed port.** The scaffold's launch settings bind `http://127.0.0.1:0` (the Host's, now written too), so a project
  run alone takes a free port and logs it, and a web has no `Levee:Platform` of its own: run alone without it, it refuses to
  start, saying to set it or run `dotnet levee dev`. `dotnet levee dev` gives each process its port, `--port Name=NNNN`'s,
  else its `launchSettings.json`'s `applicationUrl`, else the one it had last time (the app's `.levee/dev-ports.json`,
  which ignores itself) while it's free, else a free one from 5100 up (macOS's AirPlay holds 5000 on every address);
  `--urls` over the launch profile, each web given the Host's URL as `Levee:Platform`, and a list of where each listens once
  they all do. A port named on purpose that's taken refuses the run, naming what holds it; a remembered one moves, saying
  so ([the decision](docs/decisions/dev-ports-are-chosen-and-remembered.md)).
- **A page's budget counts what it loads, not only what it writes** (LEVEE034): a page's tags are its own markup's, its
  layouts', and those of every component it renders (by name, across the web and its shared Web projects) and every
  fragment it loads (`Name.For(...)`: an `HxRegion`'s `Get`, an `HxForm`'s or `HxButton`'s `Post`, a URL its markup or
  code-behind makes), and every one its stream sends a region or a feed that follows an event (`Push="@E"`,
  `<HxFeed Html="@E">`, matched to the web's `LiveEvent.Push(E, Name.For(...))` or the component its
  `LiveEvent.Html(E, ...)` renders), and theirs in turn, each read once, so a cycle ends. A shared project's tags are
  no longer added to every page; they count where its components are rendered. The message names the page, its total,
  the budget and the three heaviest tags with what brings each in (`<x-chart> 46.5 KB (fragment NoteActivity)`), and its
  `Fix:` raises the budget for a web that has to run it, or moves the element to a page of its own, or a lighter
  library. The docs' web's activity page, whose region loads its chart, now carries Chart.js against the budget, which
  it raises to 80.
- **`LeveeTheme` is a record**, so a web derives its brand from the app's: `Brand.Theme with { Primary = ... }`. Its
  `Css` is rendered from what it holds each time, never cached across a `with`.
- **`dotnet levee generate operation`** takes a generic result (`--result IReadOnlyList<NoteView>`, nested ones too),
  declaring as a record each type of it the app hasn't, and naming the namespace of each it has; `--subscription` writes
  an `ISubscription<TItem>` and its handler in the watch, read, follow shape (refusing until its reads are written), and
  refuses `--writes` or a list for an item. Every command's `--help` (and `-h`) prints its usage and runs nothing;
  `generate --help` lists each `generate` command; `--summary --help` is still a summary.
- **Docs:** an EF Core migrations how-to ([Postgres](docs/postgres.md#migrations): the `dotnet-ef` tool, the Design
  package, a design-time context factory, `migrations add`, applying as the owner); `Error.Validation`'s fields typed
  (`IReadOnlyDictionary<string, IReadOnlyList<string>>`, read back as `Error.Fields`); `generate web` writes a live page
  only when Contracts has a subscription, as [Webs](docs/web.md) now says. A scaffolded web's layout links no icon
  (`<link rel="icon" href="data:," />`), so a fresh web's console has no 404.
- **A focused button takes the label and URL a morph brings.** The morph left the focused element's children alone so
  typing would survive (idiomorph's `ignoreActiveValue`), so a focused "Close ticket" button got the reopen URL and kept
  its label. Now only the control the reader is typing in keeps its value (an input whose value they type, a textarea's
  text, what a select has picked, an editable element's content); everything else on it is the server's, and so is all
  of a focused button, link or submit input. What the client owns (`data-client-owned`) and focus after a swap are as
  before.
- **A view transition cut short is no page error.** htmx starts a swap's transition and drops it, so one skipped by a
  newer swap or a navigation rejected its promises with nothing to hear them, an unhandled rejection in every engine.
  The runtime hears a skip (`AbortError`, `InvalidStateError`) and drops it; a swap's own failure still reaches the page,
  once.
- **The runtime is tested in a browser.** `Levee.Web.Tests` drives the sample web over HTTP (Kestrel on a free port, a
  stub platform holding the page's stream open) in Chromium, Firefox and WebKit with Playwright (`Microsoft.Playwright`):
  the focused button after a click and a push, a slow fragment shown whole, a push with no fetch, a 422 that keeps what
  was typed and focuses the field, a navigation cutting a transition short, a popover menu and a `closedby="any"`
  dialog. An engine that isn't installed skips its tests, saying how to install it; CI installs all three on one leg
  (`playwright.ps1 install --with-deps`) and on publish, where `LEVEE_BROWSERS=required` fails a missing one
  ([the decision](docs/decisions/web-browser-scenarios.md)). A dialog is `<dialog closedby="any">` opened by
  `command="show-modal"`, with no script, WebKit included ([the decision](docs/decisions/web-dialog-light-dismiss.md)).
- **A fragment loads what it shows before it renders.** The scaffold's `/ping` fragment answered 500 against a real Host.
  Static rendering renders a component that awaits in `OnInitializedAsync` once before the await ends, so its markup
  (`Pong!.At`) read what hadn't loaded. Its test passed because the stub answered at once. `Levee.Web`'s
  `Fragment<TData>` is the shape now. `@inherits Fragment<IReadOnlyList<NoteView>>` with
  `protected override Task<Result<IReadOnlyList<NoteView>>> LoadAsync(CancellationToken ct)`, and the markup renders
  once, after the load, reading `Data`, typed and never null. A failed load ends the render as `.OrFail()` does. In a post
  fragment a validation failure, the platform's or the web's own (`return Refuse("text", "...")`), is the form's
  `Refused`, answered 422, as `Http.Refuse` answers it. `Http` is the request, cascaded. A load runs once per component,
  so a parameter set again waits for it. What a live page's stream pushes renders through the same load. The async
  lifecycle is sealed on it. A fragment that sends nothing stays a plain component. A post fragment that renders its
  region's list after its write (the sample's `Pin`, `Archive`) now answers with what the write did, however slow: its
  list loads only once the write has answered, which a browser test holds on all three engines.
- **LEVEE036** (new), in a project that references `Levee.Web`: an override of `OnInitializedAsync` or
  `OnParametersSetAsync` on any component is refused, at the `.razor` line. Its `Fix:` is `Fragment<TData>` and its
  `LoadAsync`, and `OnInitialized` for a component that sends nothing. Levee.Web's sample, the docs' web and
  `generate web`'s scaffold load first. The scaffold's `StubPlatform` and `Levee.Web.Tests`' platform answer late, so
  a fragment that renders before its answer fails its test as it would fail a browser. `FragmentAttribute`'s, the web's
  and a form's briefs name the new shape ([the decision](docs/decisions/web-fragments-load-first.md)).
- **Every `Fix:` obeys every rule.** LEVEE025's fix for `[StreamRendering]` showed a hand-written
  `hx-get`/`hx-trigger` region, which LEVEE035 refuses. It's now the typed shape, `<HxRegion Get="@SalesReport.For(Team)">`
  around a fragment that loads first, and so is LEVEE025's right shape in [the rules](docs/rules.md). `MessageTests`
  fails on a refused shape in a rule's `Fix:`, the Vite plugin's `rules.json`, a `Levee.Web` brief or a right shape
  in `docs/rules.md`, naming the rule that refuses it: htmx and SSE attributes by hand, a hand-made `FragmentUrl`,
  `fetch(` and its kin, `innerHTML` and its kin, `createElement(`, a document or window listener without its signal,
  `customElements.define(`, scoped CSS or a stylesheet imported from a script, `[StreamRendering]`, an interactive render
  mode, and an async lifecycle override ([the decision](docs/decisions/every-fix-obeys-every-rule.md)).
- **When not to use Levee.Web** ([Webs](docs/web.md#when-not-to-use-leveeweb)): an editor-heavy screen, whose every
  keystroke changes a large model the browser holds, is an island. A library renders it into the children of an element
  that owns them, mounted in `connected(signal)` and unmounted as the signal aborts, starting from a field the server
  rendered and saved by the form it's in. Or it's a separate frontend under the `Web` role, which `Levee.Web`'s rules
  don't hold. Forms, lists, dashboards and live status stay server-rendered. LEVEE031 allows an island as it stands: it
  holds a web's own code, and what a library renders into children the element owns is the library's. The docs' web
  shows one, `<x-editor>` over Preact (about 6 KB gzipped), compiled and built with the rest
  ([the decision](docs/decisions/web-editor-heavy-screens.md)).
- **`dotnet levee dev` provisions a development database.** A fresh two-web scaffold started under `dev` died with
  `ArgumentNullException (Host)` on its empty connection strings, and reaching a first page meant the owner's SQL, two
  logins, the schema, migrations and grants by hand. Now a Host `dev` runs in Development with no
  `ConnectionStrings:Postgres` of its own gets a Postgres in Docker named for the app (`levee-<app>-dev`, its data in a
  volume of that name, on `127.0.0.1` at a port from 5433 up remembered in `.levee/dev-ports.json`), set up every run as
  its owner sets one up, by the steps `Levee.Testing` runs (now one definition): the roles `app` and `jobs`, Levee's
  schema made or upgraded and Oxbow's tables installed or migrated (unless the app's migrations make them), the app's
  migrations by its Tool or else `dotnet ef database update` (only those pending), then the job table and the grants.
  Each Host is given `ConnectionStrings__Postgres` and, with jobs, `ConnectionStrings__Jobs` as those roles; one line
  says what was done. A table no policy holds is listed with `db isolate`'s and `db share`'s commands, never isolated
  by guess. Docker missing or not running fails the run with its `Fix:`; a connection string a Host has is its own;
  `--no-database` opts out and `--reset-database` removes the container and its volume first
  ([Postgres](docs/postgres.md#in-development), [the decision](docs/decisions/dev-provisions-a-database.md)).
- **The app's first migration applies after `dev`.** On a database a fresh `dotnet levee dev` had made Levee's schema
  and Oxbow's tables in, the documented first migration (`migrationBuilder.AddLeveeSchema()`) failed with `function
  levee_scope already exists`. `LeveeSchema.Create` (`AddLeveeSchema`, `db schema`) and `LeveeJobsSchema.Create`
  (`db schema --jobs`) are now safe to run where their objects are: functions `create or replace`, tables and indexes
  `if not exists`, then `Upgrade` as before, and each of Oxbow's migrations only past the version Oxbow records. Run
  twice they leave the catalog once left, keep every row and rewrite no table, and over an earlier release's
  installation `Create` upgrades it as `Upgrade` does. dev and `Levee.Testing` run the same definitions every time;
  dev's refusal of such a migration (`--reset-database`) is gone. A Tool runs `LeveeJobsSchema.Create()` every deploy
  rather than checking Oxbow's version first ([Postgres](docs/postgres.md#setup-as-the-owner),
  [the decision](docs/decisions/levee-schema-made-again.md)).
- **A Host with no connection string refuses to start with a `Fix:`** naming `ConnectionStrings:Postgres` or
  `ConnectionStrings:Jobs`, pointing at `dotnet levee dev` in Development and the `db` commands elsewhere, rather than
  Npgsql's `ArgumentNullException`: the context's connection is checked with the rest at start
  (Levee.EntityFrameworkCore's `NoConnection`), and Oxbow's data source as it's made, before any start check, since its
  worker is made first (Levee.Oxbow's). The scaffold reads an unset connection string as empty rather than throwing as
  it composes, so the start's refusal is the one message.
- **`dotnet levee check` beside two webs.** A web's analyzed build writes its shared Web project's static web assets
  cache (`rpswa.dswa.cache.json`, in `obj/levee-check`), even with `--no-dependencies`, so two webs analyzed at once
  raced on it and one came back incomplete. Projects that reference one with static web assets are analyzed one at a
  time; the rest still run side by side. Its test holds every project's usual `bin` and `obj` untouched, the shared
  library's included.
- **A live page is current from the moment its stream opens.** A write that committed after the page's first paint but
  before its stream opened stayed invisible until another write, in Chromium and WebKit, and the generated tests passed
  over it. Now a pushed region's first paint tells `<HxLive>` a digest of the data its fragment loaded, which it writes
  on the stream's URL (`levee-seen`); once the subscription follows (the platform's `following`, now heard as it comes,
  not with the next item), the stream renders each pushed fragment as the page's caller and pushes it only if its data
  changed: one render per open, no push when nothing did, coalesced with a change that comes with it. A pushed region
  with no content is filled by that push rather than fetched on load, whose answer could be older; a signal is sent
  once as the stream follows; a stream opened again brings the page up to date once it follows, not before it watches.
  `generate live`'s test opens the stream as the page wrote it and covers a write between the two; Levee.Web's sample
  paints its list first (and `/later` is filled by its stream), and a browser test holds the stream's opening, writes,
  and sees the write appear in Chromium, Firefox and WebKit
  ([the decision](docs/decisions/web-fragments-pushed-over-the-stream.md)).
- `dotnet levee dev` runs from the app's real path, as `check` does: through a link (macOS's `/tmp` and `/var`) Razor
  named a web's components by a path the build didn't share, and its webs didn't compile.
- **A rule's `Fix:` fits the code it fixes, not only the compiler.** A trial pasted LEVEE035's `<HxForm Post="@PingAnswer.For()">`
  for a GET fragment: it built, and the request was answered 405. LEVEE035 now shows the one component that sends what
  the fragment answers, never a list: a GET fragment's `<HxRegion Get=...>`; a POST one's `<HxForm Post=...>` in place
  of a `<form>`, `<HxButton Post=...>` of a `<button>`, either elsewhere; a target, trigger or swap read beside the
  request its element sends; where no fragment answers the URL, the request written chooses and the fragment is a
  placeholder. `sse-connect` is told `<HxLive Stream=...>` with the path it wrote, `sse-swap` a region's `Push` or a feed's
  `Html` and the `SseEvent` of the name it wrote, and htmx written on an `Hx` component to remove it. The Vite rules'
  code declares what it uses where it's pasted: LEVEE031 clones `this.querySelector('template')`; LEVEE032 imports
  `htmx` from `'levee'`, reads `this.dataset.url` and targets `this`, and follows what the element did (a fetch that
  sends, or `sendBeacon`, posts to a `Method = FragmentMethod.Post` fragment; an `EventSource` or `WebSocket` follows the
  page's stream); LEVEE033 passes `this.signal` in an element and, outside one, takes the calling connection's signal as
  a parameter; LEVEE028's library calls (`Chart.register`) are `docs/rules.md`'s, not the message's; LEVEE025's form
  posts to a POST fragment. `MessageTests` pastes LEVEE035's Fix, builds it and renders the component with the URL it
  pasted, asserting the request's method is the fragment's; `checks.test.js` pastes each Vite rule's code into an
  element and type-checks it with `tsc` against the runtime's types.
- **`generate action` binds the version its caller saw to the row's `Version`, however the operation declares it.** An
  operation declaring `uint ExpectedVersion` as a positional member (implementing `IVersionedOperation` as it's
  declared) compiled, but `generate action` looked for a member named `Version`: it suggested
  `--set ExpectedVersion=<YourValue>`, and once given one said the row had no `Version`, which it had. The member is now
  the one `ExpectedVersion` reads, however it's implemented (`uint IVersionedOperation.ExpectedVersion => Seen;`, a
  getter returning it, an implicit property), or the positional `ExpectedVersion` itself, and on an operation that isn't
  versioned a member named `ExpectedVersion`; each is filled from the row's `Version`. A `--set` of it is refused as no
  reader's, a refusal suggests `--set` only for a member `--set` writes, a row whose `Version` is of another type says
  so, and a versioned operation whose version is no parameter is refused with its `Fix:`.
- **`FormRefusal.For("text")` matches the platform's `$.text`,** the path an input it couldn't read is named by, as
  well as the handler's `text` or `Text`, so a form's field is marked whichever the platform said.

### From the alpha.6 trial's final run
- **Removing a version precondition from a published operation is a breaking contract change.** Dropping
  `IVersionedOperation` left the input's shape as it was, so `dotnet levee diff` and `check` passed it, and a stale edit
  then won over the one it never saw. The catalog records whether an operation is versioned (`"versioned": true`, written
  only where it is, so a catalog with none reads as it did), and the diff refuses its removal as breaking, naming the
  client it strands and the Fix (keep it an `IVersionedOperation<<YourRootId>>`; an edit not held to one is an operation
  of its own); becoming versioned is a change that strands no one. **Upgrading:** an app with a versioned operation
  records its catalog again (`dotnet levee catalog --write`) before any other change, its one change each versioned
  operation becoming so: a catalog from before says nothing of it, so a removal made with the upgrade isn't seen.
  ([the decision](docs/decisions/a-dropped-version-precondition-strands-clients.md))
- **The scaffold tests its default access policy.** No rule can know an app's tenancy, so deleting the tenant comparison
  from `AccessPolicy` compiled and passed `check`. `dotnet levee new` writes `tests/<App>.Tests/AccessPolicyTests.cs`: a
  member is granted their own tenant's scope and refused another tenant's and the platform's, and an anonymous caller is
  refused all but no one's scope; deleting the comparison fails the app's tests. The Host's `AccessPolicy` is public, as
  its `Member` is; the Composition project's stays internal, seen by the tests (`InternalsVisibleTo`). `Levee.Testing`'s `AccessRequests.For(access, principal, scope)` makes the
  request the dispatcher asks, for each grant an app adds. ([the decision](docs/decisions/the-policy-is-the-apps-the-scaffold-tests-its-default.md))
- **A pushed list's rows have stable ids.** Inserting a row above a focused row's button moved the focus to the new row's
  button in Chromium and WebKit: with no ids, the morph matched rows by position. `generate live` writes each row's id
  from its identity (`id="@($"notes-{item.Id}")"`), `generate action` its button's from the row's and its own, and
  `generate form` its submit's; their generated tests check a push keeps them, and a browser test on the sample holds
  focus on the same row's button across an insertion above it, in Chromium, Firefox and WebKit.
  ([the decision](docs/decisions/a-pushed-lists-rows-have-stable-ids.md))
- **A web's live stream is held to the browser's caller, not only its credential.** An old tab kept receiving the
  previous member's newly committed tickets after the browser signed in as another: the platform rechecks the credential
  the web's stream opened with, which stayed valid. `<HxLive>` now says on the stream's URL whom the page was rendered
  for (`levee-caller`), the stream refuses to open as anyone else, and every `LeveeWebOptions.LiveRecheck` (30 s) it asks
  the browser who's signed in there now (`levee:recheck`, answered by the runtime at `/_levee/live/recheck`). Someone
  else, or no one: its last event is `levee:closed` with `LeveeErrors.CallerChanged` (`live.caller_changed`,
  Unauthenticated, a web's own code), and the page loads again as whoever is signed in. A browser that doesn't answer
  before the next recheck has its stream ended, to open again and be checked as it opens.
  ([the decision](docs/decisions/a-live-stream-held-to-the-browsers-caller.md))
- **`generate action` imports an enum `--set` names from another namespace** (a Kernel's): the fragment wrote
  `TicketStatus.Closed` without its `@using`, and the web failed CS0103.
- **A web takes ASP.NET Core's OpenID Connect sign-in.** `Microsoft.AspNetCore.Authentication.OpenIdConnect` brings
  `Microsoft.Bcl.Cryptography`, which LEVEE008 refused in a Web. The BCL's out-of-band packages (`Microsoft.Bcl.*`) are
  admitted with the framework that brings them, and the docs' web builds the production sign-in `docs/web.md` documents
  (its cookie with OpenID Connect; the Host's `JwtBearer`).
- **`dotnet levee dev`'s build starts no build server** (`-nodeReuse:false --disable-build-servers`, as every other build
  the tool runs): on Linux one it started kept the build's output open, so dev waited on it and never reached its Hosts.
- **The site's llms check reads a code span that wraps onto the next line as code,** not as prose holding HTML.
- **The runtime's tests are named** (`node --test test/*.test.js`): a Node whose default pattern takes every file under
  `test/`, TypeScript included, ran the fixtures' scripts as tests.

## 0.0.1-alpha.5.1 (2026-11-30)

**Upgrading:** an installation from alpha.5 or earlier runs `LeveeSchema.Upgrade` as the owner
(`migrationBuilder.UpgradeLeveeSchema()`), then Levee's grants again. It adds `levee_billed_send` and its two writers.
Until then, a Host that registers a `[ProviderAction(..., Billed = true)]` action doesn't start, its message naming
`LeveeSchema.Upgrade` and the grants; one built but never started refuses its first operation the same way, answered
`internal`, before anything is sent. A billed send from outside any operation's handler (an access policy, an admission,
a hosted loop, a Tool) is now refused: send it from the handler of the operation that needs it. A test of an adapter
alone that sends one registers `services.AddLeveeBilledSendRecorder()` (`Levee.Testing`). A drain's predicate that
compares `ProductEvent.SubjectKind` to text (`e.SubjectKind == "operator"`) now fails the build (LEVEE119): ask
`e.By(SubjectKind.Operator)`, or leave the kind out with `o.Filter.WithoutSubjects(...)`. An app that recorded its billed
sends itself (an internal operation sent from Composition before the call) can drop that record: Levee's is written at
the same point and read back with `IBilledSends`.

### Levee
- `DrainFilter.WithoutSubjects(SubjectKind.Operator)` leaves the platform's own operators (the company's staff) out of a
  drain, as their principal declares them; an event no principal ran is kept. `ProductEvent.By(SubjectKind.Operator)`
  asks it of one event, either way. LEVEE119 refuses `ProductEvent.SubjectKind` compared to a kind's text, with those as
  its fix, as it refuses an operation's name compared by hand. The events guide
  and the brief lead with what's already there: every operation is its event, `Track` only for a milestone, staff left
  out by their kind. In the alpha.5 trial one agent tracked events restating its operations, filtered its warehouse to
  them alone (so no operation reached it) and kept a flag of its own to leave staff out; the other compared the kind's
  text by hand.
- `IBilledSends.ListAsync(from, to, ct)`, a port a handler takes: every billed vendor send Levee.Http recorded in the
  range, oldest first, read in the operation's own transaction and scope, from its handler or an `IAdmission` (`BilledSend`: its send id, when, the provider,
  action, operation and subject, its `BilledOutcome` (`Unknown`, `Answered`, `Failed`), the vendor's status or Levee's
  failure code, and whether it may have reached the vendor). LEVEE012 holds it to Application, as Levee's other ports.

### Levee.Http
- A billed send records itself. A send of a `[ProviderAction(..., Billed = true)]` action from an operation's handler
  commits a record (provider, action, operation, subject, scope, a send id, when) in a unit of work of its own, opened
  under the operation's scope and principal, before anything leaves, and its outcome after: answered with the vendor's
  status, unsent (a handler of the app's answered it before the wire, from its cache), or failed with Levee's code (a
  cancellation included), and whether it may have reached the vendor. One record is one send: the last handler before
  the wire refuses a handler of the provider's handing one attempt to it twice, and holds the send id as it holds the key.
  What's held is one record per logical call (its attempts before the wire included), its send id on every physical
  request of it, which a vendor sees where the action names a `SendIdHeader`: .NET's own handler, beneath
  every handler Levee counts, resends a bodyless request on a new connection after a pooled one closed before answering,
  and a test with a server that does so holds both requests to the one id. The docs say to reconcile a vendor's bill by
  send id, and name a vendor billing that resend twice under one id as the one case the record can't prevent.
  The outcome is what the wire saw, read there as the vendor's headers arrive: the vendor's own status, or the exchange's
  failure, whatever an outer handler answers the caller (a cache's fallback, a status rewritten). Both are
  written on a connection beside the operation's: a clone of its own (its database, credentials and search path, and the
  schema of its model), cloned asynchronously (an app's password provider may be async alone), from a pool of its own, so a database chosen per call is the operation's and a pool the
  operations have filled never holds the record up. Before it writes, the clone must resolve the operation's own target
  (server, database, role, search path): one that doesn't (a connection string listing several hosts, a role or search
  path a physical connection initializer of the app's sets) refuses the send, unsent, naming the field that differs and
  the fix. The server's start is compared as an instant, so a session's own time zone or date style changes nothing; through Npgsql itself, past the app's command interceptors, and
  acknowledged by the writer before anything leaves: it answers the id of the row its insert made, none where a trigger
  skipped it, and the send is refused then. A send whose record can't commit isn't sent, and answers the
  store's failure; an outcome that can't be written leaves the
  send `Unknown`, logged at Warning, a log sink that throws never turning the vendor's answer into a failure. Neither the operation's rollback nor a crash mid-send loses the record. The send id
  is the call's id in its logs and span, and goes to the vendor in `SendIdHeader` where the action names one
  (`[ProviderAction(..., Billed = true, SendIdHeader = "X-Request-Id")]`); a send id header on an action that isn't
  billed, or the same as its key's, stops the app as it composes, and one set by `WithHeader` is thrown before anything
  is sent. A billed send outside any operation's handler (an access policy, an admission, a hosted loop, a Tool) is
  refused before anything is sent, a run-time check with its fix, since there's no operation or scope to hold its record
  to. A Host that registers a billed action doesn't start until the database has the record's table and writers, granted
  to the runtime role (a startup check). Each billed send costs two commits, on a connection apart from the operation's. In the
  alpha.5 trial, one agent recorded each billed lookup only once the vendor answered, so a crash between the charge and
  the record lost it, and leaving the record out compiled. An operation that only reads (`Effects.Read`, read-only in
  Postgres) makes a billed `Acts.Reads` send and its record commits: a lookup stays a read in the catalog, where the
  alpha.5 trial's agent declared its price lookup a write for its own ledger's sake.

### Levee.EntityFrameworkCore
- `LeveeOwner.AcrossScopesAsync(transaction, ct)` (or `(transaction, schema, ct)`) holds a Tool's own transaction across
  scopes until it ends, as a platform operation's is, and refuses one of any role but the owner of Levee's schema, by
  name (a member of the owner's role is no owner): Levee forces row-level security, so it binds the tables' owner too, and a bootstrap write
  (the first operator, before any exists to add one through the platform) is refused without it. LEVEE018 holds every
  member of `LeveeOwner` to a Tool, as it held `Run`. Postgres's guide and LEVEE017's and LEVEE018's sections say so, and
  the docs' Tool seeds its first operator with it, only into an empty table, and the docs' Host admits an operator
  only while that table names them. In the alpha.5 trial both agents set `levee.platform` by hand in
  their Tool, which nothing in the docs pointed at.
- A child of a root that is its scope (a firm whose id is the tenant's) is isolated on its key to the root, with no copy
  of the scope on either table and no `HoldChildToRoot`: the key EF writes holds it, and the start check takes it. A
  two-tenant test holds each firm's reads and writes to its own staff, through the pipeline and past it.
  The check now also requires each column a child's policy reads to be one of its key's to the root: a child isolated on
  a column of its own that only shares the root's scope column's name (its own `id`, where the root is scoped by its
  `id`) passed before. In the alpha.5 trial an agent added a redundant scope column to its tenant's table and its
  staff's to fit the shape `ChildOf` takes.
- `LeveeSchema.Create`/`Upgrade` add `levee_billed_send`, forced row-level security held to the scope, which the runtime
  role reads and adds to only through `levee_billed_send_begin` (stamped with the transaction's time) and
  `levee_billed_send_end` (an outcome set once, answering whether it closed one). A tenant's sends are kept under its
  key, an unscoped operation's under `''`, a platform operation's under null, which only the platform reads or writes;
  each writer holds itself to its transaction's scope whoever owns it, so an owner above row-level security (a
  superuser) writes or closes no other scope's send. Its policies are named its own, so an earlier release's grants,
  which read a `levee_scope` policy as an app table's and grant it every write, no longer reach it: `Grants` grants its
  read by name, and a Host with a billed action doesn't start while the role can't read it or may write it past the
  writers, a column's grant included. A tenant's read names its scope beside row-level security, so `(scope, at)`
  serves its range rather than every scope's rows filtered, and `(at, id)` serves the platform's; `Grants` grants them, and `AddLeveePostgres` registers the recorder and
  `IBilledSends`. `dotnet levee db schema` and `Levee.Testing`'s database include it.
- A stale edit refused as its versioned root loads (`store.stale`) is no longer logged by EF Core as a failed query
  (`fail: Microsoft.EntityFrameworkCore.Query[10100]`, with its stack) before Levee's own line: `AddLeveePostgres` gives
  the context an `IExceptionDetector` that takes that refusal, alone, for what EF logs a cancelled query as. Any other
  exception a query throws is logged as before, judged by its type as EF's own detector judges it, one thrown as its
  caller cancels included. Every app logged an error on an ordinary conflict, as the alpha.5 trial's
  two did.

### Levee.Oxbow
- `LeveeJobsSchema.Create`, `Upgrade` and `Grants(app, jobs)` give a Tool, or a migration, Oxbow's side of the schema as
  `LeveeSchema` gives Levee's: Oxbow's tables, Levee's guard on them and the job table named for processes' keys, and the
  two roles' grants on the queue, run after Levee's in one transaction. `dotnet levee db schema --jobs`, `db jobs-guard`
  and `db grants --jobs-role` print from the same definitions. In the alpha.5 trial both agents embedded what the tool
  printed as SQL resources in their Tool, which a Levee upgrade wouldn't refresh, since the definition was internal.
  `db jobs-guard` now names the job table for processes' keys too, where Levee's schema is there. The docs' Tool makes
  Oxbow's side the first time and upgrades it after (Oxbow's own pending migrations first, then Levee's guard), and a test runs it against a fresh database, twice, as deploys do. `Grants` refuses a
  role Postgres reads as someone else (`public`, which is every login, `current_user`, `session_user`, a `pg_` role),
  and checks as it runs that both roles are logins of their own before granting anything; `db grants --jobs-role public`
  says so instead of printing grants to every login.

### Levee.Testing
- `AdapterOperation.Enter()` runs what follows as an External operation's handler, so a test of an adapter alone sends
  its keyed (`Acts.ByKey`) and billed actions over a faked wire as production sends them, the key held as there; the
  testing guide shows it, compiled. Only a test may reference `Levee.Testing`: LEVEE002 now refuses it in any other
  role, so nothing that ships runs code this way. In the alpha.5 trial neither agent could test its texting adapter
  alone, since a keyed action is refused outside an External operation's handler.
- `services.AddLeveeBilledSendRecorder()` records billed vendor sends in memory, in place of the database's record, and
  returns the `BilledSendRecorder` whose `Sends` a test of an adapter alone asserts: outside any operation, a billed send
  is otherwise refused.

### Levee.Cli
- The brief, its Needs page and the scaffold's `AGENTS.md` say a need the brief doesn't list is Levee's gap, not the
  app's: build every feature, a feature the index doesn't name in its words (an email, a text message) is most often a
  need it does (a vendor's API over HTTP), and one with no shape is built from the shapes there are and named as a gap.
  They used to say "name it as a gap rather than build one", which an agent in the alpha.5 trial read as leaving the
  app's emails unsent.
- `dotnet levee generate adapter --billed` writes a test that registers the recorder and asserts each send was recorded
  as answered, and adds `Levee.Testing` to the Test project where it isn't referenced.
- `dotnet levee brief`, its Needs page and the scaffold's `AGENTS.md` ask for the shape as Levee writes it: each need's
  types, names, project and wiring, never an equivalent of the agent's own, since the build refuses many wrong shapes and
  not all. Where a page shows too little, they point at the code it's compiled from, `docs/Examples` and `tests/Sample`
  at the tool's own tag (`main` for a local build). In the alpha.5 trial, one agent cloned Levee at its tag to read
  those examples before writing, with nothing pointing it there.

### Documentation
- Where an admission lives: one that reads through a port is Application's, internal, registered by Composition
  (Application's `InternalsVisibleTo` naming it), since LEVEE015 keeps Composition from calling a port; the guide and the
  `IAdmission` brief used to put every admission in Composition.
- An API reference: [API](docs/reference/api.md) lists every public type and member of each package, its signature as
  its `PublicAPI.*.txt` tracks it and its summary from its XML docs, generated and held to the code by
  `tests/Levee.Docs.Tests`, in the site's Reference and in `llms-full.txt`. A generic type is its own entry beside its
  namesake (`IOperation` and `IOperation<TResult>`). The brief, its Needs page and the scaffold's
  `AGENTS.md` point at it. Every library package now ships its XML docs. In the alpha.5 trial both agents read Levee's
  source for signatures, and one wrote a reflection dumper since the docs listed none.
- A vendor's send id is made by the operation that decides to send and carried through, never built in the handler that
  calls the port: the vendor calls guide shows the wrong shape, compiled, and the brief's keyed-send entry says so. The
  docs' own `NotifyFollowers` built its key of the note's id in its handler, and now takes it from its job's input. In the
  alpha.5 trial, an agent keyed a message by its entity alone, built in the handler that sent it through its own port.
  No rule: LEVEE023 can't see a handler's code from the adapter's compilation
  ([open](docs/decisions/key-made-where-its-sent.md)).
- A route reached by a link carrying its own token (a note's share link) has a brief entry, and LEVEE021's page
  says the shape holds in a Host's own route too: the token is made a principal scoped to what it opens, where the app
  authenticates, never a `SystemPrincipal` sending the token in the input for the handler to check. In the alpha.5 trial
  an agent mapped such a page in its Host that way, where no rule fires since a Host makes principals; why it isn't
  a rule yet (a sign-in route is the same shape in the code) is [an open decision](docs/decisions/link-route-in-the-host.md).
- A record that outlives its operation's rollback has a compiled example and a section of its own
  ([Operations](docs/operations.md#a-record-that-outlives-its-operations-rollback)): a restore of notes records its
  attempt first, through an interface of Application's that a Composition class implements by sending an internal
  operation through the `Dispatcher` as a `SystemPrincipal` it makes, who tried the restore a field of the record's
  input, and the restore's own refusal after rolls back its notes and none of the attempt (`docs/Examples`, now with a Composition project, holds it with a test). LEVEE021's text, LEVEE018's
  message and the `Dispatcher`'s brief point there. In the alpha.5 trial, an agent searched Levee's source for this
  shape and found no code of it.
- The site deploys again after alpha.5. Its check that every link a release published still lands now reads a tag with
  `docs/sidebar.json` from that tag's own manifest: its pages and headings, its generated pages, and its old URLs. The
  check used to count every markdown file in the tag, which put alpha.5's `docs/contributing.md` and its README's
  headings, neither ever on the site, down as published. Tags from before the sidebar are read as before.

## 0.0.1-alpha.5 (2026-11-29)

**Upgrading:** an installation from any earlier release runs `LeveeSchema.Upgrade` as the owner
(`migrationBuilder.UpgradeLeveeSchema()`), then Levee's grants again. It makes the audit's select and insert policies
again (an installation from before alpha.2 gets them too), and adds `levee_audit_aggregate`, `levee_audit_part` and the `levee_audit_write`
that fills them. Until then, a write that names no aggregate (it saved none, or only roots keyed otherwise than by one uuid
or integer) is audited as before, and so is one that names an aggregate, through the writer the installation has, naming
none. History is complete from when the installation is upgraded and every process writing to it runs
alpha.5: records from before name no aggregate, and an earlier Levee keeps writing records that name none. It also adds
the functions a process's step's keys need: until then, a write a process's step sends is refused before its handler
runs, answered `internal`, its log naming what to run. A Domain,
Kernel or Contracts type that takes one of Levee's ports now fails LEVEE012: take it in the Application handler.
The same upgrade adds what product events read: the audit's `result`, `subject_kind`, `entry`, `credential`, `trace_id`,
`app_version`, `events`, `http` and `txid` columns (`txid` by definition alone, so no record from before is rewritten and
those keep none), the aggregates' `version_from` and `version_to`, `levee_event_cursor`, `levee_event_rejected`, and the
seven-argument `levee_audit_write`; until it's run, alpha.5 audits through the writer the installation has. Principals
have `Kind` and `Credential` now, virtual, so a principal's `ToString` lists them. A drain's own role is granted
`dotnet levee db drain <role>`. A Host now checks its database as it starts, so it starts only once the database is reachable
and migrated: migrate, then start it (a test's fixture included). A principal made with a blank subject is refused as
it's made.

**Breaking, for an app on jobs:** Oxbow works the queue as a role of its own, and the app's role only enqueues. To
migrate: create a login for the jobs role (no superuser, no `bypassrls`, owning nothing); as the owner, run what
`dotnet levee db jobs-guard` prints, then `dotnet levee db grants <app_role> --jobs-role <jobs_role>` (an app whose own
migrations install Oxbow's tables adds the guard to them); give every process that works a queue the jobs role's
connection string (`ConnectionStrings:Jobs`) and pass it, `AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs), o => ...)`,
and one that only enqueues `AddLeveeOxbow(jobs: null)`; replace app code that holds `IOxbowClient` with `IJobs`
(LEVEE018), SQL that notifies Oxbow's channels with `IJobs` (LEVEE022), and an app job kind enqueued from a handler
with an operation enqueued as a job. Jobs queued before the upgrade run as they were, and a unique one still blocks its
equal twin.

### Levee
- **Breaking:** a principal's subject is never blank. `Principal`'s constructor, and `with { Subject = ... }`, refuse a
  null, empty or whitespace subject with the fix (an opaque id that names no one, a token's `sub`; no subject is no one,
  `null`, 401), so the audit never records an operation as no one's, and no two callers without one share a subject. The
  HTTP and MCP projections answer a principal the Host made so `internal`, not transient, logged with the fix, so neither
  a client nor a job retries it; a job queued by one before this is cancelled rather than run as no one.
  `AnonymousPrincipal` ("anonymous") and a `SystemPrincipal` with a name are unchanged.
- A struct value object's `default`, never made by its parse, is refused as it's written to the wire when its converter
  writes it as anything its `[ValueObject]` doesn't say (`null` for a string) or throws on it: `internal`, with the
  run-time check [Unset value object](docs/reference/run-time-checks.md#unset-value-object). A result carrying one rolls
  back; an input sent typed with one runs nothing. A default written as its scalar (a count of 0) is unchanged
  ([the decision](docs/decisions/unset-value-object-refused.md)).
- Product events (docs/events.md): every dispatched operation is an event, with nothing tracked by hand, delivered to the
  app's drains (`IEventDrain.DeliverAsync(EventBatch, ct)`) as `ProductEvent`s, redacted as the audit is. Committed ones
  are read from the audit, complete and replayable; observed ones (reads, refusals, failures, cancels, a stream's opening
  and close, a stream failing mid-way) are buffered in the process, each drain's overflow counted while the process lives;
  a crash loses the pending tail and its count. A product event's `outcome` is `failed` for every `internal`, a bug the
  same call meets every time included, and `refused` only for what the platform said no to. `JsonLinesEventDrain`
  writes a file per batch, named by the batch's stable id, the reference for a drain that writes an object per batch.
- `[ProductEvent]`: on a record in Contracts, an event of the app's own, tracked with `context.Track(...)`, committing
  with a write's audit record; on an operation, the name its events go by, or `Ignore = true` for none.
- `Principal.Kind` (`SubjectKind`: user, anonymous, system, operator) and `Principal.Credential` (`CredentialKind`: none,
  session, api key, token), which the audit and events record. An app's operator principal overrides `Kind` with
  `SubjectKind.Operator`. A job's credential is its enqueuer's, kept with the job as it's enqueued.
- The audit records each write's result (redacted), subject kind, credential, entry point, trace, app version
  (`LeveeOptions.AppVersion`), the events it tracked, its transaction, and each aggregate's version before and after. Every
  internal send names its entry point (`http`, `mcp`, `job`; the public sends are `app`, or what sent them: `operation`,
  `subscription`, `process`, `check`).
- `OperationOutcome.Result`: what a successful operation answered, redacted, told to `IOperationOutcome`.
- `DrainFilter` (`On<T>()`, `Committed()`, `Observed()`, `Outcomes(...)`, `Where(...)`), `ProductEvent.Is<T>()`,
  `EventsFrom`, `ProductEventsRejectedException`: a drain's selection by type, its starting point, and a permanent
  rejection, recorded and skipped.
- Metrics: `levee.events.dropped`, `levee.events.rejected`, and each drain's `levee.events.lag` and `levee.events.held`.
- An `internal` failure says whether the same call may succeed later: one Levee knows the same call meets every time (an
  aggregate loaded in part, a child attached by hand, a save another interceptor suppressed) is answered not transient, so
  `LeveeClient` and jobs don't try it again; the problem carries it, and a client reads it as answered.
- `IAggregateHistory`: who changed an aggregate, and when. `history.OfAsync(order.Id, ct)` answers each committed write
  of the root keyed by that id, oldest first (by time, then record), as `AggregateChange(At, Subject, Operation)`, read
  in the operation's own transaction, so a tenant reads only its own history. The id's type names the root, as an
  `IVersionedOperation<TId>`'s does. History is kept for a root keyed by one `uuid`, `smallint`, `integer` or `bigint`
  column, a typed id over one included; the key is copied into the audit, so it's a surrogate, never a person's data.
  Reading one keyed otherwise (text, a composite key), or by a type that keys no root or several, is refused with its fix.
- An operation's audit record is written as its unit of work commits, after its last save, rather than after its handler
  returns, so it names every aggregate the operation saved, a flush's included.
- A caller's cancellation is heard up to COMMIT: the last save, the audit and the key's result roll back with it. Before,
  the commit's last save ran on past it.
- `[Retired("score")]`: a member's wire name its record no longer carries, kept from coming back as another shape, as
  protobuf reserves a field. A member removed leaves its name retired on its record, since a job queued, an answer a key or
  a step kept, and a client built before it went hold it as the type it had. The start check refuses a member under a
  retired name, as LEVEE104 does.
- **A process's step runs its writes once.** Each write a step sends (through its context, or a helper handed its
  principal) is kept under a key made of the process (its job and Oxbow's job table), the step's name and what the write
  is (its operation, its input, the scope it runs in, and the caller's own key when a helper passes one), so a rerun of
  the step (its run died, failed, snoozed or was rescued after the write committed, before the step was recorded, or
  Oxbow ran the job again) is answered what it committed, and its handler doesn't run again, whatever order the rerun
  sends in and whichever sends it skips. Before, the rerun ran it again, and what it made fresh (`context.NewId()`, a
  send id) was made again: a second job, a second charge. The input is hashed as it reads: a number by its value (`1.0`
  is `1.00`, `-0` is `0`), whoever wrote it, an instant at UTC, as a value or a dictionary's key, and a member holding
  null left out, so a nullable member a later release adds leaves a write in flight the same write; another value, a
  default included, is another write. `dotnet levee diff` calls a member added with a default that isn't null, or a
  default changed, breaking for a write a process may send, since a step in flight would send it again. The same write sent twice in
  one run of a step is refused before its handler runs, with its fix; one answered a failure may be sent again, and is
  answered what committed under its key, if anything did. A step's key is kept while its job's row is in Oxbow's table,
  in any state, completed included, and removed by a periodic job, `levee_process_keys`, once the row is gone; never by
  the run. A caller's key keeps `IdempotencyKeyLifetime`. A sealed process keeps a step's answer sealed under the key, as
  it seals the step's record; an unsealed one can't send a write answering a `[Secret]` from a step. A read takes no
  key, and a write sent outside a step no step key (a helper's own key still holds it, for that key's lifetime);
  `Idempotency.None` stays refused from a process. ([The decision](docs/decisions/process-step-run-again.md))

- `[AdapterSetup]`: what an adapter needs beyond its ports (a provider's typed client, its options, a vendor's SDK), as
  an internal static method of its Adapter project taking `(IServiceCollection services, IConfiguration configuration)`,
  which the project's generated registration calls wherever the app composes, once per service collection however many
  roots compose it. A Host that composes itself had no way to register a provider's typed client: it calls nothing of an
  adapter's (LEVEE013), and the extension LEVEE015 has Composition call needs a Composition project. One taking
  `IConfiguration?` is handed none when the root passes none; one taking `IConfiguration` is checked before anything of
  its project is registered. A typed client an Infrastructure project shares keeps a registration of its own, which
  Composition or the Host calls.

### Levee.EntityFrameworkCore
- `LeveeSchema.DrainGrants(role)` resets its role to exactly the drain's list, as `Grants` resets the runtime role. It
  refuses the jobs role as it refuses the runtime role. A role is one installation's drain: granted it for another
  schema, it's reset to that one's.
- **The reset covers every kind of object, for both roles.** `Grants` and `DrainGrants` revoke what the role was granted
  on tables, columns, sequences, functions, schemas, the database, large objects, types and default privileges, not only
  tables; `connect` on the database, and PUBLIC's defaults that reach nothing of the app's, stay. What no revoke takes
  back is refused by name, each with its fix: what the role owns (reassign it to the schema's owner), a grant another
  role made, a role it belongs to, `replication` beside the attributes already refused, and what PUBLIC holds beyond the
  list (a table, sequence or large object, `create` in a schema or the database, a `security definer` function in a
  schema the role can use).
- **Breaking: the database is checked as the Host starts, not by its first operation.** Connected as the app's role
  through the context's own connection, before any hosted service starts, the start refuses a role row-level security
  doesn't bind, a table or view the role reaches that it doesn't hold, Oxbow's tables with no `AddLeveeOxbow()`, a child
  table not held as its root, and a database it can't reach, each with its fix: the Host doesn't start, so it never
  answers a health check, serves a request or works a queue against a database that doesn't hold. Before, the Host
  started and its first operation was answered `internal`. A database start didn't reach (a connection the context
  chooses per call, a server restarted since) and a Host built but never started (EF's design-time tools, a test that
  resolves the dispatcher) are still checked by their first operation; a Tool, the owner's work, checks nothing at its
  start. Levee doesn't retry a database that isn't up: the start fails, and the orchestrator's restart policy retries it.
  What passed is the Host's own, per model and target (each of server, database, role and search path apart), never
  another Host's in the same process, whose registrations (Oxbow's) may differ. The start's checks are a hook of Levee's own packages, so a check of what else a role reaches joins them.
- `LeveeSchema.DrainGrants(role)`: the drains' own role, which reads every scope's audit and its cursors and nothing else.
- `LeveeAuditRecord` maps the audit's new columns.
- The unit of work sets who it runs as beside the scope: `levee.subject`, `levee.system` and `levee.caller_scope`,
  local to the transaction, which the insert policy on Oxbow's queue holds a job to. LEVEE004 refuses SQL that sets them,
  as it does the scope's.
- **An aggregate's parts in tables of their own.** A part that needs a table (a unique index, a foreign key of its own, a
  query of its rows) is a child row: an ordinary entity on a table of its own, held in one collection of one root
  (`HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired()`), its required key to the root deleted
  with it, keyed by one column, navigating to nothing but its root and referred to by nothing. `AddLeveeConventions()`
  auto-includes each child collection, so a root always loads with its children, and leaves a child's Guid id the app's
  (`context.NewId()`), where EF's convention would take a new child with its id set for one already written. JSON complex
  types stay, for a value with no constraint of its own; the guidance leads with child rows.
- Any change to a child row is a write of its root's row, once per aggregate per save (each flush a save of its own):
  before EF writes, the unit of work locks each root holding children at the version it read (`select ... where id = @id
  and xmin = @read for update`), in one order (schema and table ordinally, then key as Postgres orders it), so a stale aggregate writes none
  of its rows, `store.stale`, and two saves over the same aggregates never deadlock. After EF writes, the store says
  whether EF's update wrote the root's row (its `ctid` moved since the lock); if not, the unit of work writes it (`update
  ... set name = name where id = @id and ctid = @locked`, a column of its own, never an identity key) and carries its new
  `xmin` back; a write a trigger drops fails the save. Nothing is predicted from EF's metadata. A root holding no
  children keeps the path it had before. Locks and writes go one statement per root type, checks one per child type. Across an
  operation's flushes, two operations taking the same aggregates in opposite orders can deadlock: Postgres refuses one,
  `store.contention`, to be tried again. Each flush that changes an aggregate writes its root's row, and the `xmin`
  Postgres returns is carried back so the next flush is held to it; it's opaque, and two flushes of one operation may
  leave the same one.
  A versioned operation is held to its root through a child's change as through the root's own. A save another
  interceptor suppressed fails the operation.
- A root written or deleted is checked as loaded whole against the store, under its lock, in one query per child type:
  each child tracked as a query read it or as the operation wrote it, and every child in the table tracked (otherwise
  `internal`, not transient, with its fix: a filtered or partial include fails the same way however often it's tried);
  each child tracked still in the table at the version the operation read, and what it holds of them read at the root's
  version it's held to (a root reloaded since, or children read before it), or it's `store.stale`, which a fresh call gets
  past. Each root is judged on its own rows, so a root of the same save read otherwise doesn't make another's partial
  load read as stale, which a retry would loop on. Every child row's
  version is its own `xmin`, a concurrency token as a root's is. A filtered or partial include (`Include(t => t.Members.Where(...))`, `Take`), a subset loaded by hand, or a
  child read apart and attached, updated, given a state by hand, or attached again after `ChangeTracker.Clear` is refused
  as it saves, with its fix; so is a root deleted without its children, whose rows the store's cascade would take unseen. A
  child changed or added apart from its root (the root not tracked), or moved to another root (its key changed, or the
  child taken from one collection into another), is refused before anything is written. `ExecuteUpdate` and
  `ExecuteDelete` of a child table, or through a projection, are refused as they're compiled: they'd move no version, where one of a root's table
  moves that root's. Raw SQL against a child table runs past the version, as it does against a root's.
- Start refuses every other shape a child could take, each with its fix: grandchildren (a child navigating to, or a row
  keyed to, a child), many-to-many links, a child split across tables, sharing one, or on a view, inheritance, owned types
  (`OwnsMany`, `OwnsOne`, on a root or a child), two collections of one child type, a child held by two roots, a child's
  own cascade or set-null key, a navigation from a child to anything but its root, an optional or restricted key to the
  root, a composite child key, auto-include turned off, a single entity part, a child or root read from a view, SQL or a
  function, a JSON or optional complex type on a child (at any depth), a root with children keyed by more than one column,
  by anything but a Guid, a number, text or a typed id over one (its children too), by a column the audit can't name it
  by (text, or a Guid kept as text: its children's history would be kept under no aggregate), or with no column of its own to write
  (a complex value's column counts), and an entity, owned or not, deleted with a root (a cascade key) that the root doesn't hold. A save interceptor registered after Levee's is refused at start: what it changed as a
  save began was written past the version.
- A child table carries its root's scope, held to it by a key over the root's id and scope
  (`LeveeSchema.ChildOf("team_members", "team_id", "teams", "id", "tenant")`, `migrationBuilder.HoldChildToRoot(...)`,
  `dotnet levee db child`), under the same policy as its root (`EnableScopeIsolation("team_members", "tenant")`): no child
  of one scope sits under a root of another, so a root that loads loads every child it holds. The Host's start refuses a
  child table without that key, or held by other policies than its root's, with its fix.
- A child's change is its root's in the audit and in `IAggregateHistory`: the record names the root's aggregate, and
  `levee_audit_part` (added by `LeveeSchema.Upgrade`, filled by `levee_audit_write`) keeps each child row the write
  saved, by its table and key: added, changed or removed, and each column that write changed (a complex type's member by
  its path, `Standing.Rank`), from what to what: the row as the table held it under the root's lock, and as it reads back
  after EF wrote, each column as Postgres renders it (`to_jsonb`; a `json` column as its text), never through .NET or a
  converter, and changed when that rendering is; of a changed row, only what EF writes and what the store generates. A
  `[Secret]` or `[Personal]` property, or one inside a complex value so marked, is kept by its marker and its value never
  selected by the audit's queries, nor anything made of it: of a changed row, Postgres keeps its rendering for the
  transaction under the root's lock and answers only whether it differs after EF writes, so an unchanged one isn't
  recorded as changed; a marked key, a child's or a root's, is refused at start, since the audit names rows by their keys.
- **Breaking:** what a save writes is fixed as EF begins writing it, after the context's `SavingChanges` callbacks: the
  roots then added, changed or deleted, each held by EF's row count. A versioned operation is held at that one point, a
  callback's change before it included. From then until the save ends, a callback that tracks a root or moves one's state
  (a `SavedChanges` handler attaching, removing or re-adding one) fails the operation, `internal`, as does a flush inside
  the save. A versioned operation whose callback only reads another root before that point is no longer refused. A change
  EF sends no UPDATE for (a property it doesn't write after an insert) names no aggregate. A context that turns off
  `AutoDetectChangesEnabled` has its changes detected as EF would, not at all, so what's written is what EF writes. History is what the unit of
  work's saves wrote through EF: a callback or interceptor that suppresses the save, accepts its changes itself or clears
  the tracker is outside it, as it is for ABP's entity history and Envers.
- `levee_audit_aggregate`: a row for each aggregate an audit record's write saved, by the schema and table its root's
  table resolves to in the operation's session (as EF's statements did, whatever its `search_path`) and its key as
  stored, so a typed id and the value it converts to are one aggregate. Append-only, scoped by row-level security like the
  audit, and read through an index the runtime role's read can use. A root keyed otherwise than by one uuid or integer
  column (`uuid`, `smallint`, `integer`, `bigint`, however the mapping spells them) is audited unnamed, and a set-based
  `ExecuteUpdate` or `ExecuteDelete` runs past the unit of work, so it isn't named. History is kept by the stored schema
  and table, so renaming a root's table strands it.
- `levee_audit_write` takes the aggregates as a sixth argument; the five-argument form, which an app from before alpha.5
  calls, still writes a record naming none. Neither is executable by `PUBLIC` any more (Postgres grants a new function to
  it, and the five-argument one was, since alpha.1): `Upgrade` revokes it, and `Grants` grants both to the runtime role.
  The audit's insert policies hold them when the schema's owner is an ordinary role.
- A process's step's keys: `levee_idempotency_complete(subject, operation, key, result)`, with no lifetime, keeps one
  until it's released; `levee_idempotency_sweep_processes(jobs)` releases those whose job's row is gone from `jobs`,
  only a process's (no caller's key holds the control character theirs begin with), in the transaction's scope or, for
  the platform, every scope's. It reads the job table as the owner of Levee's functions and answers nothing, so the
  runtime role reads none of it. It reads only a table the owner named with `LeveeSchema.ProcessJobTable(jobs)`, which
  `dotnet levee db schema --jobs` prints after Oxbow's tables; `Upgrade` names Oxbow's own `public.oxbow_job` where it's
  there, and `LeveePostgres` with jobs does, however its tables were made. It's refused, deleting nothing, where
  row-level security would hide a job's row from that owner.
- A subscription's watch that falls behind is told to read again: it still keeps the newest 1,024 signals and loses the
  older ones, and now gets a signal with no key before the next one it reads, as after a dropped listening connection.
  Before, the lost signals' changes went unheard until something changed again.

### Levee.Oxbow
- Oxbow works the queue as the jobs role: `AddLeveeOxbow(Func<IServiceProvider, NpgsqlDataSource>? jobs, configure)`
  takes its data source, never the app's, and Oxbow claims, heartbeats and finishes jobs and records a process's steps
  on it. A job's operation still runs through the pipeline as the app's role, in its scope. A process that works no
  queue and no periodic job passes `jobs: null` and holds no credential that reaches the queue.
- The app's role only enqueues. Levee's insert policy on `oxbow_job` admits one of Levee's jobs naming the caller the
  transaction's unit of work runs as (`levee.subject`, `levee.system`, and a scope that caller may run in, any for a
  platform operation), waiting to run in no batch, sequence or partition, through the columns Oxbow's insert names
  alone; the role reads, and updates the `kind` of, only the rows its own transaction inserted, and reads Oxbow's schema
  version, nothing else of Oxbow's. Oxbow is unchanged.
- A unique key is partitioned by who enqueued the job, so one caller's key never meets another's job. A live duplicate
  of the caller's own that its transaction can't see is answered by its id alone (`Enqueued.Duplicate`), by a trigger
  of the owner's and Levee's insert middleware; a concurrent one waits for the first and is named by it. An enqueue the
  policy refuses meets no job first, so it reads the same whatever is queued.
- A process's write takes its attempt's lock in its own transaction, through `levee_oxbow_hold_attempt`, the owner's:
  the lock lasts exactly as long as the write can commit, whatever becomes of the worker's connections. It holds only for
  the process's own caller, in its scope (any, for a process the platform started, and never from a platform
  transaction for one a tenant's operation started); any other call is refused alike, and locks nothing. An envelope
  that names a caller field twice, under two namings, is refused. A process queued before the upgrade is stamped with its caller as it next runs.
- A job queued before the upgrade blocks its equal twin only once its row says it's the same caller's (its envelope, read
  under whatever naming its serializer used); a sealed one's can't be read, so its twin is queued once more. The
  envelope's own naming is unchanged, so Oxbow computes its key as before. A guard run again over an earlier revision
  drops what that revision installed. Oxbow's tables are held at any table prefix (`OxbowOptions.TablePrefix`), in
  `public`: `OxbowSql`'s guard and grants take the prefix, and the checks read it from Oxbow's options.
- The worker cancels a job whose envelope names a subject, system flag or scope other than who its row says enqueued it
  (a sealed envelope Postgres couldn't read): `Jobs` › "Forged enqueuer" on the run-time checks page.
- The Host's start refuses Oxbow on the app's role; on a role not granted as the jobs role (a superuser, one bypassing
  row-level security or owning the queue, one no worker policy names, one lacking any grant Oxbow's own grants give); on
  a jobs role reaching an app's table; a process that works queues with no jobs role; an app's role granted more than
  enqueuing or reached by a policy of anyone's but Levee's on Oxbow's tables; and a queue without Levee's guard or with
  row-level security forced on it. Each says the fix.

- `AddLeveeEvents(name, from, drain, o => ...)` on Oxbow's builder: a drain whose committed side is an Oxbow periodic job,
  one run at a time across every process, reading past its own cursor below the oldest running transaction, retried with
  Oxbow's backoff; its observed side a buffer of its own in each process. Drains are independent of one another.

### Levee.AspNetCore
- An operation sent over `MapLeveeOperations` carries its route template and the status it was answered with on its own
  audit record and event.

### Levee.Testing
- `LeveePostgresOptions.DrainRole`, and `LeveePostgres.Drain`, its connection string: a drain's own role, granted.
- `LeveePostgresOptions.Jobs` provisions the jobs role too (`JobsRole`, `jobs` by default), granted as
  `dotnet levee db grants <role> --jobs-role <jobs_role>` grants it; `LeveePostgres.Jobs` is its connection string, for
  `ConnectionStrings:Jobs`. Migrations that install Oxbow's tables without Levee's guard are refused with the fix.
- `LeveePostgresOptions.Jobs`: Oxbow's grants after Levee's, and its tables unless `JobsSchema` is off, as
  `dotnet levee db schema --jobs` and `db grants --jobs` print them, from one definition the tool shares. An app that
  registers `AddLeveeOxbow` (every `new` scaffold) had to copy Oxbow's migrations and grants into its fixture, and its
  Host didn't start without them. Levee's schema and Oxbow's are each the fixture's or the app's (`LeveeSchema`,
  `JobsSchema`), so either may come from the app's migrations or its Tool; `Jobs` with neither installing Oxbow's tables
  is refused with its fix before a grant fails on them.
- `LeveePostgresOptions.Database`: the database's name, so the app's own owner SQL that names it
  (`grant connect on database billing to app`) runs in a test as it does in production. It was always `postgres`.
- `Jobs` with Oxbow's tables installed by nothing is refused as `InvalidOperationException` with its fix, declared on
  the [run-time checks](docs/reference/run-time-checks.md#testing) page, rather than as a Postgres exception raised by SQL.

### Generator and analyzers
- LEVEE119 reports a type's `context.Track` findings in source order: its members' bodies are analyzed concurrently, and
  two findings in one type came out in either order from one build to the next.
- LEVEE119: a product event is declared, never improvised. `context.Track` takes only a `[ProductEvent]` record (never an
  anonymous type, a dictionary or an operation); such a record is a public sealed record in Contracts, its members in the
  contract language, never `Ignore = true`; and `ProductEvent.Operation` or `.Event` compared to a string literal is
  refused for `e.Is<T>()` or the drain's `o.Filter.On<T>()`. The generator writes each declared event's shape into its
  assembly (`LeveeEventAttribute`), which only generated code may.
- LEVEE018 refuses Oxbow's client (`IOxbowClient`, `IOxbowNpgsqlClient`) held or resolved by app code in every role but
  a Tool: it reads, cancels and inserts any tenant's jobs as the jobs role. A job is enqueued through `IJobs`.
- LEVEE022 refuses SQL that notifies or listens on Oxbow's channels (`oxbow_control`, `oxbow_insert`,
  `oxbow_leadership`, `oxbow_sequence`): Postgres grants no privilege on a channel, and a control message cancels,
  pauses or resumes any tenant's jobs. Oxbow acting only on durable state is [open](docs/decisions/oxbow-control-messages-held-to-the-queue.md).
- LEVEE012 refuses Levee's own ports (`IJobs`, `IFlush`, `IChangeSignals`, `IAggregateHistory`, the `Dispatcher`,
  `ProcessContext`) in Kernel, Contracts and Domain, whether named, extended by an interface of anyone's, or called
  through one (an extension on one, a method a port's subtype inherits from elsewhere): they reach the database or the
  queue, so they're the application's to take. Levee's own, by its assembly: a type of the app's that shares a name isn't
  one. A name read for its text (`nameof`) isn't I/O, for this rule's I/O types too.
- LEVEE104 refuses a member written under a name its record retired (`[Retired]`), whatever its case, by its wire name (a
  `[JsonPropertyName]` too), in an input, a result, a stream's item, a nested record and a choice's case, and a blank
  name; LEVEE115 holds a process's input and a step's result to the same, as declared (the catalog doesn't publish what a
  process keeps, so a retirement dropped there isn't seen). `[Retired]` on a choice is refused: its cases own the members.
  The catalog the generator writes lists each record's retired names. A fix that prints `[Retired(...)]` writes the name
  as a C# literal.
- Each rule's help link is its page in the docs of the version that raised it
  (`https://rkingon.github.io/Levee/v/<version>/rules/levee004/`), not the site's root.

- LEVEE023's fixes key a send by a send id, `WithIdempotencyKey(sendId)`, and the one for a key made where it's sent says
  where the id comes from: the operation that decides to send makes it and keeps it in the job's input. They showed
  `$"order-{orderId}"`, which keys every send about one order as one act.
- LEVEE118 holds an `[AdapterSetup]` to what its registration can call and nothing else can: in an Adapter project,
  internal, static, neither generic nor async, in a type the registration can name (not generic, file-local or private
  to another), taking `(IServiceCollection, IConfiguration)` (or `IConfiguration?`), answering nothing or the
  `IServiceCollection`; and refuses a call to one written by hand, which would set it up twice. A setup named by a C#
  keyword (`@class`) is called as written.

### Levee.Cli
- `catalog.json` lists product events: an operation's `event` where it's renamed or left out, and the events the app
  declares under `events`. A catalog with neither is written as before. `dotnet levee diff` holds them as it holds a
  result: a renamed, removed or newly ignored event is breaking, and a declared event's members are judged as a result's.
- `dotnet levee db drain <role>`: what the product-event drains' own role needs.
- `dotnet levee db grants <role> --jobs-role <jobs_role>` grants the app's role enqueuing alone and the jobs role Oxbow's
  queue (`--jobs` without `--jobs-role` is refused); `dotnet levee db schema --jobs` installs Levee's guard after Oxbow's
  tables, and `dotnet levee db jobs-guard` prints it alone, for an install from before.
- `dotnet levee new` with jobs wires two data sources: `ConnectionStrings:Postgres` for the app's role and
  `ConnectionStrings:Jobs` for the jobs role, which its pipeline test provisions.
- `dotnet levee db child <table> <key> <root> <root-key> <column>`: the key that holds a child table to its root's scope
  (`LeveeSchema.ChildOf`).
- `dotnet levee brief`: what an agent reads before it designs anything. Each need an app meets (an edit two people make,
  work after a commit, a nightly run over thousands of rows, a record that outlives a rollback, a live screen, and the
  rest) with the shape Levee has for it and its doc, then every rule's fix. Read from the code, never written beside it:
  each shape from an internal `[Brief(need, Shape = ..., Doc = ...)]` on the type an app writes against, in the
  packages' own assemblies the tool ships (a need whose shape is a workflow, such as changing a published operation, on
  the command that runs it), and each fix from the rule's descriptor, so the pinned tool's brief is its
  own version's. A test holds every public interface and attribute in a `PublicAPI.Shipped.txt` or
  `PublicAPI.Unshipped.txt` to a brief or a reason it has none, and every doc a brief names to a page and heading that
  exist (or a rule `explain` has).
- **Breaking:** `dotnet levee diff` (and `check`) refuses a member removed without its name retired, in an input or a
  result, with `[Retired("name")]` on its record as the fix: a result's member removed with a default was a change that
  stranded no one, and its name could come back as another type, which an answer kept before both no longer reads. A
  name no longer retired is breaking wherever the record is read across the deploy, a client or a caller built before
  the retirement included. `catalog.json` lists a record's retired names
  (`"retired": [...]`), written from the record, so a catalog with none retired reads as it did.
- `dotnet levee new`'s `AGENTS.md` points at `dotnet levee brief` instead of listing shapes itself, so an app's guidance
  moves with the tool it pins. Written inline, it had stopped at alpha.2's shapes.
- The brief's pages and `llms-full.txt`, and the scaffold's `AGENTS.md`, link the tool's own version's docs at
  `https://rkingon.github.io/Levee/v/<version>/`. A pre-release pack (`<version>.dev.<stamp>`) links the release it's
  packed for, which is there once that's tagged; a local build (`0.0.1-dev`) links the root.
- `dotnet levee generate adapter AcmePrices --port IHomePrices --transport http --acts reads`: a vendor's adapter of a
  port, as one command. It builds the Application project and reads the port's signatures from its build, then writes
  the vendor's typed client (an action per port method), the adapter (`[Adapter("acme_prices")]`), its `[AdapterSetup]`
  (a base address, a bearer key, timeouts and retries from settings) and a test over a fake of the vendor's wire; it
  adds `Levee.Http` to the Adapter project, the Adapter project to the Test project and the one composition root, and the
  port's setting to the Host's `appsettings.json` when nothing of it is there and the Host wouldn't start without it. No
  Host or Composition is edited: the setup is registered wherever the app composes. It prints the diff and writes
  nothing until `--write`; a file that's there is never overwritten, an edited one keeps its line breaks, one that
  isn't UTF-8 is refused, and each is written only if it's still as it was read, checked as it's written; a destination
  it can't choose, or a port it can't scaffold buildable, is named before anything is written. Which adapters serve the
  port, and whether a file of the vendor's name is its own, are read from the Adapter projects' builds, by the port's
  full name. The setting is added only where configuration reads no key on its path (flat keys with colons included). Each test is red until the value the vendor's answer means is written
  and the adapter maps the answer to it. What's left is listed, each needing the vendor's documentation or the product.
  A vendor's reads alone (`--acts reads`): an action that acts is sent only from an External operation, which a test of
  the adapter alone isn't. The test is xUnit v3's.
- `dotnet levee brief` opens with an index: one line per need saying what to write (`[ProviderAction("name",
  Acts.ByKey)]`, `AddLeveeOxbow(o => ...).AddLeveeJobs()`), from an `Index` on its `[Brief]`, before the entries. Both
  alpha.5 trial agents read the brief through `head -100` or `head -110`, so every need sorted past that (who may do
  what, work after a commit, work that runs for minutes) went unread. Every index row is within the first 100 lines.
- The brief's value object need names a code or identifier with a fixed format (a serial number, a registration), and
  its shape declares the format, `[ValueObject(typeof(string), Pattern = ...)]`, checked by its converter rather than a
  handler. In each alpha.5 trial such an identifier was a bare string checked in a handler.
- The brief has a need for a vendor call that acts once per send the app decides on (a charge each billing period, a
  message each event that calls for one): `[ProviderAction("name", Acts.ByKey)]`, keyed by a send id
  (`WithIdempotencyKey(sendId)`) the operation that decides to send makes and copies into the job's input, so every run
  of one send carries one key and the next send its own. Its index line says so: each intended send its own stable key
  in the job's input (the subscription and its billing period, the event's id), the entity's id alone only for an action
  meant once per entity, ever. The third alpha.5 trial read the index alone, where "once per thing it's for" read
  as one key per entity, and keyed every send about an entity as one. `context.NewId()` is a send id only in an operation
  that runs once, held by an idempotency key: its caller's, or the one a process's step sends it under.
- `dotnet levee new` scaffolds the pipeline test on `Levee.Testing`. Its Tests project references the Host, and
  `tests/<Name>.Tests/PipelineFixture.cs` starts `LeveePostgres` migrated as the owner (the app's EF migrations, Levee's
  and Oxbow's schema) and the Host's own composition on it, as the app's role (`WebApplicationFactory<Entry>`, the
  Host's own type, since every web Host's `Program` is public and a second one's would be ambiguous). It's one for every
  pipeline test, a collection fixture: a run starts one container and one Host, and each test keeps to a tenant of its
  own. `Health/PingTests.cs` sends `health.ping` through the dispatcher there and checks the platform's time it answers.
  Its `AGENTS.md` says where the fixture is. In
  both alpha.5 trials the agent built a Testcontainers fixture of its own, roles, grants and all, since nothing in the
  scaffold used `Levee.Testing`. A test packs Levee, scaffolds an app on the packages, builds it and runs its pipeline
  test (Docker).
- An app starts in one line: `dnx levee.cli --prerelease new Acme.Billing`, then `cd` (`dnx` is the .NET 10 SDK's
  `dotnet tool exec`, which runs the tool without installing it; pinned, `dotnet tool exec Levee.Cli@<version> new ...`).
  `dotnet levee new` pins the version that ran in the app's tool manifest and packages, then runs `dotnet tool restore`
  and `dotnet build` and prints the next steps; `--no-build` skips both. The build runs with no build server or reused
  node, so nothing it starts holds the caller's output open (an agent's shell, CI). A restore or build that fails leaves
  the app in place, naming the step and the command to rerun. A directory in use is refused before anything is written,
  with its fix. `--package-source` is written to the app's `nuget.config` as XML (a path's `&` is the path's) and, for a
  local feed, absolute, there yet or not. A path it prints (`cd`, the command that says it all) is quoted for the shell
  it's read in, POSIX or PowerShell, and that command names the feed as the tool's source too (`--add-source`), so it
  finds the tool with nothing cached.
  It was five lines: a tool manifest, an install, `new`, `cd`, then a restore and build.
- `dotnet levee new`'s shape, each a flag: `--surface http|mcp|both` (the catalog at `/ops`, as MCP tools at `/mcp`
  through `Levee.Mcp`, or both), `--no-jobs` (no Oxbow: no `Levee.Oxbow`, no queue, the fixture without Oxbow's tables),
  `--composition` (a Composition project whose `Add<Name>(services, configuration)` the Host calls, the access policy
  in it) and `--tool` (a Tool project that migrates as the database's owner). Each builds clean, holds to its published
  catalog and passes its pipeline test.
- On a terminal, `new` without a name (or with `--ask`) asks each choice, naming its flag, then prints the command that
  says it all. It never asks without a terminal (an agent, CI) or with `--defaults`, and an answer a flag gave isn't asked
  again. Plain lines read and written, no package. The flags are `--ask` and `--defaults`, not `--interactive` and
  `--yes`: `dotnet tool exec` takes both as its own, so through `dnx` neither reached `new`. A test sends every one of
  `new`'s flags through `dotnet tool exec`.
- `dotnet levee new`'s `PipelineFixture` turns on `RefuseUndeclaredErrors`, so a handler failing with a code its operation
  doesn't declare (through a helper LEVEE110 doesn't follow) fails the app's pipeline tests, naming the code, where
  production only logs it. It's set on the options the Host registered, after the Host is built: the Host's own
  `AddLeveeOperations` takes none a test can reach, and no setting reads them.
- Every process the CLI starts (`generate adapter`'s, `catalog`'s and `diff`'s builds, `check`'s, `new`'s restore and
  build) runs within a time (15 minutes a build, 2 an evaluation), reusing no MSBuild node and, for `dotnet build`, no
  compiler or Razor server; past it, it's killed with everything it started and the command fails naming it and what it
  said, where it used to wait forever. `generate adapter`, `catalog` and `diff` used to build with both. The
  [CLI reference](docs/reference/cli.md) says so, the limits read from the tool.
- `check`'s summary in `help` and the CLI reference says all it holds: a published catalog compared as `diff` compares
  it, a suppression still failing it, and a project that doesn't compile or whose analysis is incomplete named.

### Documentation
- [Quickstart](docs/quickstart.md): a sequence that works as written in the app its first line makes (brief, the
  scaffold's tests, an operation generated, the catalog published and held, the check, the database's SQL), and
  `ScaffoldOneLineTests` runs it, line by line, read from the page's `<!-- runs: quickstart -->` blocks, against
  packages packed from the build. `generate adapter`, which needs a port the scaffold doesn't declare, moved beside the
  port it starts from, as did the sibling app. The pinned line names a release on an untagged build too (the latest
  before it), where it used to show `--prerelease`, which pins nothing; an untagged build's source links read its
  commit, not main's.
- The site's hero and every AI download's description say the architecture decision beside the tagline
  ([positioning](docs/decisions/positioning-the-architecture-decided.md)). "Why doesn't Levee…?" lists each answer
  with a link to its why, so the full download carries each decision once; Reference lists Needs before the rules.
- [Aggregates](docs/aggregates.md): one guide for an aggregate's child rows, which were spread across postgres.md,
  rules.md and the README. Its code is compiled snippets of `docs/Examples` (the team and its members, the mapping, the
  repository query, the owner's schema and its EF migration, the run and its job), and `AggregatesPageTests` holds each
  to be a run of lines of the sample's or the job test's, which the integration tests run, and the migration to make
  every policy and key the schema does; what a save does, as a sequence diagram; each
  concurrency case with its answer, whether it's transient, and what a fresh call does; the history kept of an added,
  changed and removed child, as a real record, and the SQL to read it; the bypasses; what it costs; and Spring Data JDBC,
  plain EF Core and Hibernate beside it. Its refusals link the generated [startup checks](docs/reference/startup-checks.md#aggregates).
  The concurrency table is shared data the integration tests assert and retry from (each case's answer, transient flag
  and what a retry does), each case bound to the tests it names, so neither the page nor a test changes an answer alone.
  The sample's `Team.Members`, and the example's, is a read-only view: the list behind it is no caller's to change. New tests prove raw SQL on a child
  table as the app's role (committed first, it's loaded; landing between load and save, a delete is `store.stale` and an
  insert `internal`), a child's version mapped off `xmin` refused, a rule across a team's members held without a lock on
  every way a lead leaves, and one job per item issuing each once however often its run runs. The site's check parses
  every Mermaid diagram, since one that doesn't parse builds clean and fails in the reader's browser.
- A wrong shape no rule can judge is a file of `docs/Examples/Wrong` opening `// fires: nothing`, held to compiling clean
  in its role ([contributing](docs/contributing.md)). Every wrong shape compiles as the solution builds, nullable on and
  every warning an error.
- [A rule across rows, without a row lock](docs/aggregates.md#a-rule-across-rows-without-a-row-lock): every alpha.5
  trial agent wrote `FromSql(... for update)`, raw SQL a renamed column breaks only at run time. A rule across several
  rows (a team keeps a lead) is a method on the one aggregate whose child rows they are (the sample's `Team.StepDown`, and
  `Team.Remove`, which no longer takes the last lead off),
  so a change to any of them writes the root's row and the second of two concurrent changes is `store.stale`; with each
  row an aggregate of its own, both commit. Work split across workers is one job per item through `IJobs`, the run
  returning any enqueue's refusal, and the job's handler checking what's persisted: `Unique` skips a job only while an
  equal one is still to run, so a later run queues it again. A lock stays the answer for a hot row a decision of several
  steps reads, where measured retries cost more than waiting, which is rare, and never for a counter. The brief indexes
  the need on `IAggregateRoot` and `IJobs`, the raw-read example takes no lock, and a row-lock operator (`.ForUpdate()`)
  is held ([decision](docs/decisions/row-lock-operator.md)).
- docs/events.md, a guide: product events, their two sources, the cursor, drains, filters, order, rejections, lag,
  redaction and erasure. docs/reference/product-events.md, generated from `ProductEvent`: every field a drain is sent.
  docs/postgres.md: the drains' role. Decisions: product analytics built, with what it closes (an operation's result in
  `IOperationOutcome`, `[Personal]` on a result) and what it declines, holds and leaves open (a drain per vendor, a
  string-named `Track`, an event per HTTP request, the page's events, an S3 drain).
- [Jobs](docs/jobs.md#the-jobs-role): the jobs role. [Postgres & RLS](docs/postgres.md) and
  [Security](docs/security.md#who-trusts-what) say what each role reaches; a [decision](docs/decisions/jobs-worked-by-a-role-of-their-own.md) records why.
- [Postgres & RLS](docs/postgres.md) and [Security](docs/security.md) are guides in the template. Postgres: the owner's
  setup, the runtime role's allow-list, an operation's transaction step by step (the admissions before the key's claim,
  as the dispatcher runs them), Postgres's refusals as a table, and what runs outside an operation; an aggregate's save
  and history are [Aggregates](docs/aggregates.md). Security: who trusts what, what each foothold can and can't do (a
  runtime role's password reaches every tenant the grants reach, as hostile code in the app does), redaction by where
  each mark keeps a value out, and where the app decides. Their code is compiled: a migration, the context, the
  registration, a separate context, principals, an access policy, the marks, and LEVEE018's, LEVEE021's and LEVEE113's
  wrong shapes.
- The Postgres refusals with a fix are declared once, as the aggregate ones are: the Host's start's (another context,
  one registered twice, a separate context's mapping or user name, `UseInternalServiceProvider`, `OnConfiguring`, a
  transaction interceptor, a save interceptor after Levee's, `EnableRetryOnFailure`, a role row-level security doesn't
  bind, a table or view it doesn't hold, Oxbow's tables unregistered, a child table not held as its root, a database
  start can't reach) on the [startup checks](docs/reference/startup-checks.md), and the rest on the new
  [run-time checks](docs/reference/run-time-checks.md): a command outside an operation, a name Levee can't write into
  SQL, history read by an id that names no one root, a platform operation's signal with no scope, and a principal made
  with a blank subject. Three messages now say `Fix:` where they didn't: another
  context ("Map its entities" before), a command outside an operation, and a role or schema that isn't an identifier.
- [What a key names](docs/providers.md#what-a-key-names): a key names each distinct send the app means, so it's a send
  id the deciding operation makes and copies into the job's input. Keyed by a subscription alone, a recurring charge goes
  through once; a version the caller read keys two sends one edit decides as one. LEVEE023's section says the same, and
  its `Fix:` says to give each intended send its own stable key, the entity's id alone only for an action meant once per
  entity, ever. [Vendor calls](docs/providers.md#you-write)
  states the rule where `Acts.ByKey` first appears, since the same trial read the page through `head -142` and the
  section starts past it.
- Examples no longer use the trial spec's words, in the docs or in Levee's messages (`EnableScopeIsolation("Invoices", "TenantId")`, `InvoiceId`,
  LEVEE021's `MapSharedNote` at `/shared/{token}`); a test holds README, `docs/` and `src/` to it.
  It catches the trial's table as SQL spells it too (an underscore for the space): the raw read of a root that selects
  `xmin` was still a row lock on it.
- `llms.txt` names `dotnet levee brief`, the brief of an app's own version, rather than copying it.
- Docs per version: the site keeps every release's pages at `/v/<version>/`, each built from its own tag with that tag's
  own site, back to alpha.2 (alpha.1 had no site), and its `llms*.txt` from alpha.3.1, the first release that had them.
  A release is a tag whose Publish run succeeded, so a tag whose packages failed or are still publishing has no tree and
  never takes the root. The root is the latest release's, by SemVer, rather than main's, so links already out there read
  what's on NuGet; a docs fix on main reaches the root with the next release. A release's tree is deployed once Publish
  has pushed its packages. Each tree's links to the site, its archived pages' included, stay in that tree, and its llms
  files name its version and say they were built from its tag. Each package's README on nuget.org links its own
  version's pages.
- The docs are rebuilt around Levee's stance, "opinionated on purpose": the README is the stance, an install, an
  operation and the packages, and the quickstart is one line (`dotnet tool exec levee.cli@<version> new Acme.Billing`,
  the version the docs or the package are); [Why Levee](docs/why.md) has the decisions Levee makes and the hooks where the app does.
  The site's sections are Start (why, a quickstart, the shape of an app), Guides (one per area: operations and the
  pipeline, aggregates, Postgres and RLS, jobs and processes, vendor calls, subscriptions, clients and the catalog and
  MCP, failures, security, telemetry, testing), Reference and Decisions, listed in `docs/sidebar.json`, which the site,
  its llms files and the brief's links all read. `catalog.md` and `mcp.md` are one guide (`clients.md`); the old URLs
  (`/overview/`, `/docs/`, `/catalog/`, `/mcp/`) redirect, and every heading a release published still lands, on its
  page or where it moved (`/overview/#an-operation` on the operations guide, `/decisions/#trust-model` on security's). A guide follows one template (Levee decides,
  You write, What holds it, Your choice, Not here), held by a test; the guides not yet in it are marked a stub or
  pending their rewrite.
- Code on a page is compiled: named regions of `docs/Examples`, a project per role built with Levee's analyzers, pulled
  into the page by the site's build and kept as a copy beneath the page's marker for GitHub and `explain`. A wrong
  shape is a file that must raise its rule, and only it, inside the lines the page shows, compiled against what its role's
  example references (LEVEE003's and LEVEE004's are the first). A page naming a snippet that doesn't exist, C# on a
  written page that isn't a snippet, and a snippet no project builds all fail.
- The reference is generated from code, each page held to it by `tests/Levee.Docs.Tests`: what the build says for each
  rule (from the descriptors), the needs (the brief), the CLI (its command table, which `help` prints and the tool dispatches from), the roles (the
  analyzer's role graph), the error codes (`LeveeErrors`, each now declaring its kind; whether it's transient is `Error.Transient`'s answer), the startup checks (each
  declared once and raised from where it's declared: the aggregate refusals first), the run-time checks (each
  `RunTimeCheck`, a refusal no check at start could make, declared the same way) and the options types. The README's
  package table is each package's description; its version is the package's, named as it's packed.
- [Testing](docs/testing.md) is written: an operation is tested through the dispatcher of the Host's own composition, on
  `LeveePostgres` as the app's role, each test in a tenant of its own, undeclared errors refused, with what the database
  holds read as the owner; adapters, jobs and processes the same way. Its fixture and test are in `docs/Examples/Examples.Tests`,
  which CI and publish now run against Postgres: the Examples Host started as the fixture starts it (its settings, `Entry`,
  a public `Member`), its migrations run as the app runs them (Levee's schema and `notes`, then `subscriptions`, each
  isolated). The brief's need for a pipeline test points at it.
- Every link, the brief's docs included, is checked against the pages and headings the site serves.
- The decisions are a file each in `docs/decisions/` (status, release, where they came from, and why), from which the
  site generates their index and "Why doesn't Levee…?". The roadmap is `docs/roadmap.md`, how a release ships is
  `RELEASING.md`, and the trust model is the security guide's. The trials moved to a repository of their own; the llms
  check reads them from `$LEVEE_TRIALS` when it's there, and fails on any eight words of theirs in a row, a quotation
  inside a line or across one included. Line ends are LF in the repository (`.gitattributes`), and the docs' tooling
  reads a CRLF checkout as LF.
- [Vendor calls](docs/providers.md) and [Clients, catalog & MCP](docs/clients.md) follow the guide template, their code
  compiled (`docs/Examples`, with a Client project; a key made at send time is LEVEE023's wrong shape, a retired name
  taken again LEVEE104's; `Examples.Tests` renews a subscription twice for one period and gets one charge key, and calls the guide's MCP server's `tools/call` against Postgres). Vendor calls drops its pre-alpha.4 migration (`SafeToRepeat`, `Repeats`; alpha.4's notes
  below keep it) and links each open question it named to its decision. The catalog's start refusals (a contract outside
  the language, a default the wire can't write back, a read answering a `[Secret]`, an External operation not declared
  `Idempotent`, a value object written as an enum) and a typed client's key header on an unkeyed action are declared on
  the [startup checks](docs/reference/startup-checks.md); a keyed send's key refusals, an action that acts sent outside an
  External operation, and what a call may send from inside another, on the [run-time
  checks](docs/reference/run-time-checks.md). Their messages are unchanged.
- [Telemetry](docs/telemetry.md) follows the template: what Levee emits with nothing instrumented and what it never
  does, the exporter as a compiled snippet (`docs/Examples`' Host now wires it, as the scaffold does), and a section
  for alpha.5's product events. `#spans` moved to `#operation-spans`, and `#whats-next` to `#product-events`.
- [Jobs & processes](docs/jobs.md) and [Subscriptions](docs/subscriptions.md) follow the guide template, their code
  compiled (`docs/Examples`, with LEVEE115's and LEVEE022's wrong shapes). Jobs: committed together, an operation as a
  job (a vendor's key taken from the input), work across workers (one job per item, on the aggregates guide), processes
  and their steps, scheduled work, and which process works which queue. Subscriptions: opening and rechecking, following
  changes, the wire, and how a stream fails mid-way. Oxbow's tables installed with no `AddLeveeOxbow` are refused with
  the fix of registering Oxbow where the app composes, rather than in the Host alone. Their run-time refusals
  (enqueuing or starting a process outside the running handler, an operation a job can't repeat, a secret in what a job
  stores, a step's null or secret result, a process sending what may not run again, a signal raised or watched where it
  can't be) are run-time checks, each with its fix.
- [Value objects](docs/value-objects.md), a guide: a value with rules of its own (an email address, a code with a fixed
  format) as a type in Kernel, its converter the check; a `Pattern` declared from the constant its converter matches
  against, held to the whole string, and a `Format` the parse holds to only what it names; where a value with several
  members lives (a contract's own record, mapped from the domain's); what `catalog.json` and every schema show for one,
  and what's breaking; and what each layer holds. Its code is compiled (`docs/Examples` has a Kernel project now, with
  LEVEE104's undeclared converter as a wrong shape), and `Examples.Tests` holds each converter to what it declares. The
  brief's `[ValueObject]` links the guide rather than only `explain LEVEE104`.

## 0.0.1-alpha.4.2 (2026-11-28)

Fixes to alpha.4.1, from its published trial.
**Upgrading:** a request's span now holds only its route, method, status and protocol: a tag an app adds to it under
another name, by an enrichment callback or in a handler, is dropped; put it on a span of the app's own.

### Levee
- A request's span names no caller: every server span of ASP.NET Core's source ends with only `http.route`, `url.path`
  (the route), `http.request.method`, `http.response.status_code`, `error.type`, `url.scheme`
  (`http` or `https`; a caller's own scheme goes) and `network.protocol.version`, and a status with no description. alpha.4.1 left `client.address`
  (the caller's IP), `user_agent.original`, `server.address` and `server.port` (the Host header, a tenant's name), the
  method's original text, and any other tag an enrichment callback or handler wrote. An allowlist, so what a later
  instrumentation records goes too; held by the same listener `AddLeveeOperations` makes, with nothing for the app to
  write ([docs/telemetry.md](docs/telemetry.md#a-requests-span)).

### Documentation
- `docs/telemetry.md`: what a request's span holds, attribute by attribute, and where a client's address belongs instead.

## 0.0.1-alpha.4.1 (2026-11-28)

Fixes to alpha.4, from its published trial.
**Upgrading:** nothing to rebuild beyond taking alpha.4.1. A request's span now carries its route template, not its
path, on every route of a host that maps Levee's operations; a table created by hand unquoted in mixed case is passed to
the isolation helpers in lower case.

### Levee
- A request's span names its route, never a value it carried: every server span of ASP.NET Core's source, on Levee's
  routes and the app's own (a Projection's `GET /links/{token}`), ends with `url.path` its `http.route`, none when no
  route was named, and no `url.query` or `url.full`. OpenTelemetry's ASP.NET Core instrumentation, which
  `docs/telemetry.md` tells apps to subscribe to, recorded the path, and with it a link's token. Held by a listener
  `AddLeveeOperations` makes, before the container builds any exporter, with nothing for the app to write
  ([docs/telemetry.md](docs/telemetry.md)).

### Levee.EntityFrameworkCore
- `LeveeSchema.Isolation`, `Shared` and `AppendOnly` (and `EnableScopeIsolation`, `ShareAcrossScopes`, `MakeAppendOnly`)
  quote the table, its schema and the column, so EF's default names work as mapped: `EnableScopeIsolation("Invoices",
  "TenantId")` failed with Postgres's `column "tenantid" does not exist`. snake_case names are unchanged. A name of anything
  but letters, digits and underscores, or more than schema.table, is refused with a `Fix:`. A table made by hand unquoted
  in mixed case (`create table Invoices`) is `invoices` to Postgres: pass that.

### Levee.Http
- `[ProviderAction(..., Billed = true)]` for a send the vendor charges for (a lookup billed per call), on any kind of
  action: Levee's retries send it again only after an attempt that failed before the wire (a provider's handler). One
  handed to the wire may have reached the vendor, so its failure is answered as it otherwise is, transient, for its
  caller to decide ([docs/providers.md](docs/providers.md#a-send-the-vendor-bills-for)).

### Levee.Cli
- The first catalog written over the one `dotnet levee new` wrote strands no one: `diff` and `check` report the build's
  catalog against the scaffold's as one change that isn't breaking, where the placeholder's refusal (`access.unconfigured`)
  removed was breaking. Still a change, so `check` fails until it's written; once written, it's held as every catalog is. The catalog each release's scaffold wrote is held, so an app scaffolded
  by an earlier one is known too.
- `catalog` and `diff` read a build's output and its errors at once: a build that filled its error pipe waited forever.
- `dotnet levee db isolate` and `share` take a table and column as the model maps them, case kept (`Invoices TenantId`).
- `dotnet levee new`'s `.editorconfig` marks `src/**/Migrations/**.cs` generated code, so a migration `dotnet ef
  migrations add` writes builds as written (its block namespace and array arguments were IDE0161 and CA1861, as errors).
  Levee's rules still hold there: a forged scope setting or a wall-clock read in a migration still fails the build.
- `dotnet levee new`'s Host exports telemetry: it subscribes to Levee's spans and metric, Oxbow's and ASP.NET Core's,
  and exports over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set (OpenTelemetry 1.21.0, the Host's dependency, never
  Levee's).

### Documentation
- `docs/jobs.md`'s process example declares its input beside the process, in Application, where LEVEE115 wants it.
- `docs/telemetry.md`: the scaffold's exporter, and what a request's span holds.

## 0.0.1-alpha.4 (2026-11-28)

**Upgrading:** rebuild every roled assembly on Levee 0.0.1-alpha.4 (Kernel, Contracts, Domain, Application, Adapters and
the rest) and take each roled package's alpha.4 build: a contract that reaches one built earlier fails LEVEE020 until it's
rebuilt. An operation acting outside the platform (`Effects.External`) declares `Idempotency.Idempotent`, a provider
action declares `Acts`, and a keyed send is written in the send ([docs/providers.md](docs/providers.md)). Upgrade every
worker of a queue before a producer writes a new input member.

### Levee
- Telemetry through .NET's own APIs, with no OpenTelemetry dependency: an app's exporter subscribes to
  `LeveeTelemetry.ActivitySourceName` (`Dispatcher.Source`'s) and `LeveeTelemetry.MeterName`, both `"Levee"`
  ([docs/telemetry.md](docs/telemetry.md)). A span for every operation sent, subscription opened and stream rechecked
  (`notes.watch recheck`), from the moment its contract is found (input refused as it's read is a call too), a child of
  whatever is current, with `levee.operation`, `levee.call` (`send`, `open`, `recheck`) and `levee.scope.kind`; who
  refused it before its handler (`levee.refused_by`: `access_policy` or `admission`, the refusing type in
  `levee.access_policy` or `levee.admission`, and a `levee.access.refused` or `levee.admission.refused` event as it
  did); whether the handler ran (`levee.handler.ran`, false for one that couldn't be built); a keyed write's
  `levee.idempotency.claim`; the transaction's outcome as the store answered COMMIT (`levee.transaction.outcome`:
  `committed`, `rolled_back`, or `unknown` when COMMIT's answer was lost), told by the unit of work itself, so an
  admission's transaction as a subscription opens or is rechecked is told too, and nothing that runs after the store's
  answer can make a durable write look rolled back; and a failure's `levee.error.kind` and `levee.error.code`. No span
  names a subject, a scope key, an id or an input.
- **Breaking:** a refusal, or any failure the domain expects, leaves a span's status unset; only a bug (`internal`) is
  `ActivityStatusCode.Error`, with `error.type`. `levee.outcome` is gone: a failure's code is `levee.error.code`, and
  success is its absence.
- `levee.operation.duration`, a histogram in seconds from dispatch to outcome, by operation, call, transaction outcome,
  error kind and code, and `error.type`. Every dimension is bounded: a code neither the operation, Levee nor a refusal
  declares is `_OTHER` (on its span it stays as answered), and a kind is one `ErrorKind` names, since `Error` can't hold
  another.
- `Error.Of`, and every way an `Error` is made, refuses a kind `ErrorKind` doesn't name (`ArgumentOutOfRangeException`);
  a client reads a problem with such a kind as no answer of the platform's.
- `LeveeErrors.ProviderUnavailable`, `ProviderRateLimited` and `ProviderUnexpectedResponse`:
  Levee's own codes, so an operation whose port a vendor serves declares none of them.
- The dispatcher makes an operation current around its handler, and a subscription around its handler as it makes each
  item, for Levee's own packages alone (the provider client links a call to it and holds a call to its effects), and no
  longer current once it ends, even to a task the handler left running; nothing public reads it. Each call is its own: a
  call sent from a handler runs its access policy and admissions as no operation, as does an authorization asked alone
  (a job's enqueue).
- An operation acting outside the platform (`Effects.External`) declares `Idempotency.Idempotent` (LEVEE105, and the
  start check): no rollback undoes it, and everything that runs an operation runs it again; through `Levee.Http` each
  act at a vendor is harmless to repeat by construction. `Effects.External` is never read-only, even beside `Read`.
- A process sends only what may run again: an operation declaring `Idempotency.None`, sent from its context or a helper
  it hands the principal to, is a bug answered `internal` before its handler runs.
- Every DI scope Levee makes for a call or a run is disposed without deciding how it ended: a scoped service that
  throws as it's disposed is logged, and a result, a superseded attempt or a cancellation stands.
- Whether a key keeps an answer is one rule with the catalog's `replayable` (`Declared.KeptByKey`), and whether a value
  its converter writes whole carries a `[Secret]` is one rule for the generator and the dispatcher (`SecretHolding`),
  counting a base class's private `[JsonInclude]` members and marked fields.
- A versioned operation is held to its caller's version after its admissions and its key's claim: a keyed retry of a
  committed edit answers what it did. Its root, however it's seen, is held at its caller's version: as a query reads it,
  tracked or not, or as the change tracker holds it (attached by hand from a projection, already tracked). Seen by an
  admission, it's refused after the key's claim; seen after, as it's read, or by the next flush or the commit. A root that
  leaves the change tracker is judged by the version it was last held at: as it's detached, or, cleared with no event
  (`ChangeTracker.Clear`), at the next check.
- `IOperationOutcome` recorders run as no call's: what one keeps, it keeps by dispatching an operation of its own, never
  bounded as the check or handler that ran before it.
- An HTTP idempotency replay reads its kept answer as a typed one does: one its contract can't read now is answered
  `internal`, never handed on.
- What an operation sends from its handler is held to what it declares: an effect its sender doesn't declare, or one
  that may not run again sent from one that may, is a bug, answered `internal` before the sent operation's handler runs.
  A check (an access policy, an admission, an authorization asked alone) decides and doesn't act: LEVEE117 refuses one
  that holds the dispatcher, `IJobs`, Oxbow's client, a vendor's provider client or a service lookup
  (`IServiceProvider`, `IServiceScopeFactory`, a keyed provider, an `ObjectFactory`), directly or through the app's own
  classes and, where the build sees them, through a port to its adapters (at a composition root, through adapters only it
  sees; a vendor's client reached through a port is the adapter's to use). At run time each access policy and admission
  runs in a check's holder of its own, and what it sends is held as a read's is; a task it started acts for no call once
  it returns. `IJobs` enqueues and starts a process only from the handler that's running, and a task a handler or a
  check left running after it ended sends nothing.
- A listener that throws as it's told a span started or stopped, or a measurement, is logged and changes nothing about
  the call; what's decided on a call comes before what's told of it. No operation is current from before a call's span
  starts until after it stops. The duration histogram is made at its first measurement: a listener that throws as the
  meter publishes it is logged and the measurement skipped, and `Dispatcher.Source` doesn't depend on it. An
  `ActivityListener` whose `ShouldListenTo` throws breaks making every `ActivitySource` in the process, Levee's included:
  that's .NET's behaviour, so keep `ShouldListenTo` to a name comparison.
- A process's recorded step result is read back as a kept answer is (`LeveeJson.Answers`): a member removed since it was
  recorded is skipped, as for an idempotency key's replay.
- A contract's enum is its members' names and nothing else: the wire reads one member name, camel cased, whatever its
  case, never a number or names joined by commas, and writes no value its members don't name, dictionary keys included.
- An operation's contract refuses an enum with two members of one value (an alias), `[Flags]`, any System.Text.Json
  attribute on an enum or its members (`[JsonStringEnumMemberName]`, `[JsonConverter]`), an enum behind a value object
  (`[ValueObject(typeof(Tier))]`), a choice naming two cases by one discriminator (`"1"` and `1` are two), a record's members the wire writes by one name whatever its case (`Ab` and `AB`, or a
  `[JsonPropertyName]` another member has), and a default the wire can't write and read
  back as itself (a struct's zero, `= default`; an enum value no member names; a number that isn't finite; null where the
  member takes none, `string Note = null!`; text with half a surrogate pair): LEVEE104, LEVEE115 for what a job keeps,
  and the start check.

### Levee.Http
- A new package: outbound provider calls, for Adapter and Infrastructure projects ([docs/providers.md](docs/providers.md)).
  A typed provider client is the vendor's API as the vendor writes it: a class marked `[Provider("name")]` that takes
  `ProviderClient<itself>`, each action a method that sends a `ProviderRequest` through it, declared by what it does at
  the vendor: `[ProviderAction("name", Acts.Reads)]` changes nothing there; `Acts.Idempotently` lands the same state
  however often it's sent (an upsert by id, a delete by id); `Acts.ByKey` is held by the vendor to the idempotency key it
  carries. Each is harmless to send again, and there's no fourth kind. The method that sends is the action it sends as
  (the compiler names it), so what it does is declared once, on the action. `AddLeveeProvider<TClient>(http => ...,
  options)` registers it over `IHttpClientFactory`: the base address there, authentication a `DelegatingHandler` added
  to what it returns, run for every attempt; a client without `[Provider]`, registered twice, with two actions of one
  method's or one action's name, with a `KeyHeader` on an action that isn't keyed, or with timeouts out of bounds, fails
  as it's registered. Coming from `SafeToRepeat` or `Repeats`: a lookup or a quote is `Acts.Reads`; an upsert by the
  app's own id or a delete by id is `Acts.Idempotently`; anything the vendor holds to an idempotency key is `Acts.ByKey`;
  an old `SafeToRepeat = false` whose vendor offers no key can't be called through `Levee.Http` yet.
- Only `Acts.Reads` is sent outside the handler of an operation declaring `Effects.External`; from anywhere else (an
  admission, an access policy, outside any operation) any other action is a bug, thrown before anything is sent.
- A keyed action sends `ProviderRequest.WithIdempotencyKey(key)` in `Idempotency-Key`, or the header its `KeyHeader`
  names, the key taken from what the operation was asked, so every send from every run (a retry, a job's, a process's
  next run, a parent's) is one act at the vendor. At the last handler, on every attempt, that header carries exactly the
  one value it was taken with: a handler that rewrites, adds to or drops it is a bug, thrown before it's sent. A keyed
  action without a key, any other action with one, and the key header set by `WithHeader` are refused before anything is
  sent.
- Timeouts and retries from `Microsoft.Extensions.Http.Resilience`: a total timeout (30 seconds), retries (3, from 2 seconds,
  doubling, with jitter) and each attempt's timeout (10 seconds), set by `ProviderOptions`. Every action is retried, a
  keyed one with its one key, after a 5xx or 408 that names no wait, a transport's failure, or an attempt's timeout, each
  transient `provider.unavailable`; a rate limit (`provider.rate_limited`), or any answer naming its wait, is answered
  with the wait, not waited inside the call. An answer the action reads is read whole within its attempt; a rate limit's
  or a 5xx's body is never read, so its wait survives a body that breaks off. Each attempt is a message of its own
  (authentication runs on a fresh one, so nothing accumulates). The provider's resilience handler is Levee's alone: any
  other (added to the builder, or to every client by `ConfigureHttpClientDefaults`) is taken out, since it would wait out a
  vendor's `Retry-After` inside the call and spend the total timeout on retries of its own. The total timeout is the call's
  one deadline: the provider's `HttpClient.Timeout` is off, whatever its registration sets.
- A request goes only to its provider's origin (scheme, host and port), held on the address as it resolves, so no path
  (`" //host"`) sends the provider's credentials elsewhere, and checked again at the last handler on every attempt, so no
  handler between can point it elsewhere either; one that would is thrown before it's sent. .NET's own primary handler,
  however it's configured, follows no redirect for a provider, since one followed carries the body and every header but
  `Authorization` (a vendor's API key) wherever the vendor pointed: a redirect is an answer the action doesn't read.
- A body sent or read is a record class of the vendor's that the wire writes as an object, or `Unit`, by one predicate
  (`VendorBodies`) that LEVEE023 and the client each hand the same facts of the type: not text, a `JsonElement`, a
  collection, a record struct, a plain class, a record that's enumerable or that names its own `[JsonConverter]`. An
  answer is read strictly into it (`SendAsync<T>` for a 2xx's body, or a read of the action's own over `ProviderReply`:
  `Read<T>`, `Header`, `Unexpected`), with required members, nullability, members sent once and numbers as numbers
  enforced; a member the record doesn't name is skipped. An answer the action doesn't read, and whatever reading a body
  throws (the wire's refusal, a converter's, a record's constructor), is `provider.unexpected_response`; its message
  never reaches a log or a caller, and none of it escapes to the dispatcher as a bug. The caller's cancellation is
  thrown.
- Logged under `Levee.Http` with no address (the factory's own request logs are off for a provider), each exchange by its
  shape and never a body, at any level: provider, action, attempt, status, response length, code, call and operation. A
  body its record wouldn't read logs its record's type and the exception's type. Each attempt at Information, a failed
  call at Warning (at Information when its code is the action's own). Logging never changes how a call ended. Each call
  is a span of the `Levee` source, linked to the operation whose handler made it, each attempt an event on it, and a call
  that ends in a bug ends its span as one; a span listener that throws is logged and never changes the vendor's answer.
  An attempt is told around every handler of the provider's, so one its authentication fails before anything leaves is
  an attempt too. What an attempt is told by (its status, its content's length) is read inside what's told, so a measure
  that throws loses the line, never the answer its retries decide on. An attempt whose content's length can't be read is
  told by its status, its size unknown.

### Levee.EntityFrameworkCore
- A COMMIT that nothing confirmed (no answer: a connection broken or timed out mid-COMMIT; or a FATAL that ends the
  session, which a backend terminated while it waits on a synchronous replica sends after committing locally) is told
  as `unknown`, never as rolled back. An ERROR answered to COMMIT (a deferred constraint, a serialization failure) is a
  confirmed rollback. The caller's answer is unchanged (`store.unavailable`, transient): a retry under its idempotency
  key learns which it was.
- An operation's transaction commits on the connection itself, not through EF's transaction, so nothing runs between
  the store's answer and the outcome told, in one round trip with a statement that asks first: Postgres answers COMMIT
  in a transaction it aborted (a statement failed, and the handler caught it and carried on) with ROLLBACK and no error,
  so such a call is told `rolled_back` and answered `internal`, the handler's bug, never success. A context carrying an
  `IDbTransactionInterceptor`, in its options or in EF's own service provider, is refused at start, since it would see a
  transaction open and never see it commit: work after a commit is a job.
- A context on a provider of EF's services the app built (`UseInternalServiceProvider`) is refused at start, with its fix:
  Levee's interceptors, one of them run as each entity is read, can't be added to it, and EF refuses to make the context.
- A statement or COMMIT the server stopped (SQLSTATE class 57: a cancel, a statement timeout, a shutdown) is transient
  `store.unavailable`; the caller's own cancellation stays the dispatcher's to answer.
- `PostgresSignals`' listener carries none of the context of the call that first started it.
- Start validates the context in scopes disposed asynchronously, so a scoped service that's only `IAsyncDisposable` no
  longer fails start; a disposal failure is logged and never decides what was validated.

### Levee.Oxbow
- A job and a process's next run try a failed operation again by the rule a client does (`MayTryAgain`, read from what
  the operation declares: a read freely, a write where its repeat is held); since an External operation is
  `Idempotent`, its transient failure is retried as any other. A job's or a process's outcome is decided before its run's
  services are disposed, and workers hold nothing scoped, so no cleanup turns a cancellation into a retry or hides a
  superseded attempt. A job is held to what may run as a job as its operation is declared now, before every delivery: one
  whose operation has since come to declare `Idempotency.None`, or to stream, is cancelled, never run. An interruption (a
  shutdown, a crash) runs it again, since delivery is at least once.
- An insert through `IOxbowClient` joins the operation's transaction from its running handler alone, as `IJobs` does; one
  while an access policy or an admission runs is refused, however the check came by the client.
- A rolling deploy upgrades every worker of a queue before a producer writes a new input member: a worker reads an
  operation's input strictly, so an older one refuses a member it doesn't know.
- A job carries its enqueuer's trace: W3C's `traceparent`, kept in Levee's job envelope beside the operation's input,
  never in it. Its span links to the enqueuing span rather than continuing that trace, by OpenTelemetry's messaging
  default: a job runs at least once, maybe long after, and its retries would otherwise stretch a request's trace. A
  process's run is a span of its own (its input's type), linked the same way, its steps beneath it.
- The trace is no part of a unique job's key: the same work enqueued from two requests is one job, and a job queued by
  alpha.3 keys exactly as before, so it still blocks its equal twin. An alpha.3 worker runs an alpha.4 job, ignoring its
  trace.

### Levee.Client
- A tolerant reader of what it's answered: a member a result, a stream's item or a problem carries that the client doesn't
  know is skipped, where it was refused as `Unavailable` and retried. The platform may add a member to an answer without
  stranding a client built before it. A member the client requires that's missing, null where it was promised a value,
  and a value it can't name (an enum's, a choice's case) are still refused. Read with `LeveeJson.Answers`, the wire's
  options for what's answered; what's sent stays held to `LeveeJson.Options`, and the platform refuses an input's unknown
  member as before.

### Generator and analyzers
- The generator writes each operation's contract into its assembly (`LeveeContractAttribute`, public for generated code
  alone): its input, its result, and every type they reach, each member with its wire name, its type, its default as
  the wire writes it (none: required), and whether the wire takes null there, a type parameter's member as the wire reads
  it (not null where it's constrained `class` or `notnull` and isn't `T?`). It's read from the source, where a
  reference's nullability still is, so `dotnet levee catalog` reads it from a build without running the app.
- Each contract records whether a keyed retry is answered what was kept (`replayable`), by the rule the dispatcher keeps
  by (LEVEE116's). The composition root writes the operations it serves (`LeveeServesAttribute`); a Host that only calls
  writes none.
- LEVEE020 refuses the generator's assembly attributes written by hand (`LeveeHandles`, `LeveeAdapts`, `LeveeRefuses`,
  `LeveeContract`, `LeveeServes`, ...): the composition and the published catalog take each as the assembly's word.
- LEVEE117: a check decides, it doesn't act. An access policy or an admission that holds the dispatcher, `IJobs`, Oxbow's
  client, a `ProviderClient<T>`, a `[Provider]` client or a service lookup (through its constructor, a field or a
  property, wrapped in a `Func<>`, a `Lazy<>` or an array, by a base class, or through the app's classes and ports it
  holds, naming the path) fails the build. It follows a check's path as far as it goes, through wrappers however they
  nest (`Lazy<Lazy<IJobs>>`); each constructed type is walked once, so a cycle ends the walk and there's no depth limit.
- Each roled assembly writes, for every type whose members a reference assembly hides, whether those members hold a
  `[Secret]` (`LeveeHeldSecretAttribute`, generated only; LEVEE020 refuses it by hand), so a contract reaching such a
  type from another assembly is `replayable` exactly as the dispatcher keeps it. It numbers the type parameters in a
  type's scope, its containing types' first, so a hidden member typed by an enclosing type's parameter (`Outer<T>.Slot`)
  is counted with its argument. It names the type as a generated file
  can write it (a keyword escaped, `global::`); a file-local type, which no other assembly reaches, publishes nothing.
- Each roled assembly's `LeveeRole` says what else its generator publishes (`Metadata = 1`: `LeveeHeldSecret`). A
  contract reaching a roled assembly a Levee before 0.0.1-alpha.4 built, or a type whose hidden members do, fails the
  build (LEVEE020): what it hides was never published, and the catalog would guess whether a key keeps the answer.
- A value object's wire is one set for the build, the start check and the catalog (`ContractLanguage.ValueWires`), and a
  framework type is the framework's by its full metadata name and assembly on both sides: a type of the app's that
  shares a name (`System.Partner.Guid`, a `System.Guid` declared in the app) is the app's.
- A choice's case is a record, never a value object, an enum or another choice: LEVEE104, the start check and the
  catalog's parse ask one rule (`ContractLanguage.CaseProblem`), so no clean build publishes a catalog its next `diff`
  refuses.
- A contract reaching a roled assembly built before 0.0.1-alpha.4 is refused (LEVEE020) whatever else it carries, a
  `[Secret]` of its own included.
- LEVEE104 and LEVEE115 refuse one subtype under two discriminators, which the wire can't write.
- LEVEE023: a vendor is called only through its typed provider client. It's held by type: an Adapter or Infrastructure
  project holds or uses nothing that sends HTTP or hands out what does (an `HttpClient` or any `HttpMessageInvoker`, a
  `WebClient`, a `WebRequest`, the client and handler factories), however it came by it; setting properties of the
  client a registration configures (`http => http.BaseAddress = ...`) is the one exemption. A `ProviderClient<T>` sends
  only from one of `T`'s `[ProviderAction]` methods (a helper over a `ProviderClient<T>` of a type parameter is refused),
  never naming its action by hand or as a method group; no two actions share a method's or an action's name; a body it
  sends or reads is one `VendorBodies` admits. A keyed send is held by how it's written: its request is built in the send with
  `.WithIdempotencyKey(...)` on it, and its key is a tree of `+` and interpolation (holes aligned by a constant, never
  formatted) over constants and stored values of the action's own parameters, every node judged by one walk. A stored
  value is a parameter taken by value and never written in the action, read through members that keep what they were
  made with (a record's positional members, `readonly` fields, get-only or `init` auto-properties whose storage the build
  sees, their getter without a body), never a computed getter or one that reads `field`, an override, a settable member
  or an array's element, each read through a type nothing
  can change once made. Each part is text the culture can't change: a string, a `Guid`, a `bool`, a `char` or an unsigned
  integer. A signed number (Swedish writes −5 with U+2212), an enum, a `decimal`, a float, a date or a formatted hole is
  refused, as is a key rooted anywhere else (a local, a call, a field of its own class, a static) and a key sent by an
  action that isn't `Acts.ByKey`.
- LEVEE002 holds `Levee.Http` to Adapter and Infrastructure projects and what composes them: a Kernel, Contracts, Domain,
  Application, Client or Projection project referencing it fails the build.

### Levee.Cli
- The published catalog: `dotnet levee catalog --write` writes the build's catalog to `catalog.json` beside the project
  (by default, the app's one Host), committed with the code, so a change to it is reviewed as a diff. `--json` prints
  exactly that: now indented and ordered, one way, where it was one line. It reads the roled assemblies the target
  references, transitively, found beside it or where its `deps.json` says restore put them (an app's Contracts restored
  as a package included); a project is its build's assembly and a directory every assembly in it, so an assembly that's
  only beside a project's build isn't its catalog's. A catalog is what the Host's composition serves (`LeveeServes`),
  not every operation a referenced Contracts declares. A project's packages are read from the folders its restore
  resolved (its assets file's `packageFolders`), and a reference `deps.json` says restore put somewhere it isn't is an
  error naming it. Each operation carries `replayable`. Line breaks are made one way (CRLF to LF, nothing else) where
  it's written, scaffolded and compared, so a default holding U+2028 or U+2029 passes its own `diff`. A catalog naming two
  of a type's parts as the wire reads one (two members or enum values whatever their case, two choice cases under one
  discriminator) is malformed, reported as not compared, never thrown on. Each member carries its `default` as JSON (none: required). Each operation carries `errors` (sorted),
  `refusals`, its input's and result's `types`, and `result` as the catalog names a type (`list<Acme.NoteView?>`; it was
  the CLR type's short name, ``IReadOnlyList`1``).
- `dotnet levee diff [PROJECT] [--no-build] [--json]`: the project's build against the `catalog.json` beside it. It fails
  on every change the file doesn't record, and names each one that strands someone, with its fix. An input and a result
  are judged by who writes them on one side of the deploy and reads them on the other: a caller's input (which may leave
  out a member that has a default) and a job's, both read strictly by the new platform; an answer read by a client built
  on the published catalog, and an answer the platform kept (a key's replay, a process's recorded step) read by the new
  platform, both tolerantly. A change is breaking when any reader can't read what its writer wrote: so a member added
  without a default breaks both an input and a result, one with a default neither; a result member no longer taking
  null, and an enum value or choice case removed from a result, break what was kept. An internal operation is read
  across the deploy only by its jobs and what it kept, and a subscription only by its caller and its client. Operations
  removed or renamed, access, scope or streaming changed, a repeat less safe than promised, an error code or a refusal
  removed are breaking too, and losing `replayable` (a keyed retry is then refused `idempotency.replayed`). A job's
  exchange exists only for an operation a job may run, by the rule `IJobs` enqueues by, and what the platform kept is two
  exchanges, each only where it keeps one: a key keeps a write's answer whose result carries no `[Secret]`, and a
  process's step records an answer of what a process may send. An answer the platform kept is judged as written by any
  release before, since one outlives a release: a result member that loses its default, or whose default changes, is
  breaking. Whether a key keeps an answer at all is compared on both sides, so a write that becomes a read is breaking for
  a keyed caller. A catalog whose choice names one subtype under two discriminators, or whose value object's wire isn't
  one scalar the generator allows (not `Unit` or `Version`), or whose choice case isn't a record never null
  (`App.Circle?`), is malformed and never walked. A job's queued input is judged as written by any release before, as a
  kept answer is: an input member that loses its default, or whose default changes, strands a job queued before it was
  added, an internal operation's included. No flag passes a breaking change: recording it, in the same change, is the deliberate act.
  [The published catalog](docs/clients.md#the-published-catalog) has the table.
- `dotnet levee check` holds every solution project that publishes a catalog to it, once the app compiles. In `--json`,
  each change is an entry of rule `catalog` whose file is the catalog, and every entry has `breaking` (null but for those).
- `dotnet levee new` publishes the scaffold's catalog (`src/<Name>.Host/catalog.json`), so a new app is held to it from
  its first change, and its `AGENTS.md` says what holds it.

### Documentation
- "The .NET framework that keeps your AI in check: wrong code fails the build with the fix in the error, and what the
  build can't see, Postgres refuses." The README opens with it, as the site does, and every package's description leads
  with it, from one property (`LeveeTagline` in `Directory.Build.props`).
- [The published catalog](docs/clients.md#the-published-catalog), and what strands whom.
- The llms check expects every page the site publishes, by the rule it publishes them by, so a page missing from the
  sidebar fails the build rather than going missing from llms files that follow the sidebar.
- `docs/providers.md`. The sample's `notes.translate` reaches a vendor through a translations port, its Lingo adapter a
  typed provider client, and `Sample.Tests` composes the sample as an app does, faking only Lingo's wire.

## 0.0.1-alpha.3.2 (2026-11-28)

Fixes to alpha.3.1, from its published trial,
and Oxbow's release candidate. **Upgrading:** rebuild every assembly that generates a catalog or registration
(Contracts, Composition, and a Host, Tool or test that generates its own) against alpha.3.2, since its generated binding
calls a method alpha.3.1's doesn't have.

### Levee
- **Breaking (generated code only):** a port's `SelectedBy` setting is read as the port is first resolved, not as
  `AddLeveeOperations` registers it, so a Tool that reuses the app's Composition needs the settings only of the ports it
  uses: the operator CLI needed `Providers:Prices` though it never prices anything. The setting is read once, as the
  port is bound. A Host still fails at start, now naming every wrong setting at once (`AddLeveePostgres`'s start checks
  run it), and any process but a Tool is refused them before its first operation (the `Dispatcher` isn't made); a Tool
  checks each only as it resolves. The
  generated binding calls `PortSelection.Bind<TPort>(services, configuration, setting, port, adapters, fallback)`;
  `PortSelection.Select` and the old `Bind` are gone (the analyzers refused them by hand, LEVEE020).

### Levee.EntityFrameworkCore
- A root whose version a naming pass renamed (a snake_case loop over every property, or `HasColumnName`) is refused at
  start naming the column it's mapped to and that it must stay `xmin`: skip the version in the pass, or map it
  `HasColumnName("xmin")`. It read as "an aggregate root without a version", which sent the app to a convention it
  already had. A root with no version at all keeps that message.
- `AddLeveeConventions()` maps the version to `xmin` at an attribute's precedence, so a naming convention (one the app
  adds, or a package's) can't move it, whichever runs last; only a rename the app writes itself can, and that is refused.

### Levee.Oxbow
- Needs Oxbow 1.0.0-rc.1, up from 0.2.0-alpha.5: its load-testing fixes, with the same API and schema (version 3,
  `job_step` included), so there's no migration to run and no grant to change.

### Generator and analyzers
- **Breaking:** LEVEE021 holds a Projection too, as the README and the rule's page already said: a principal made or held there is
  refused, with a fix of its own; the caller hook it's handed (a delegate) it may keep. A Projection's `Map` extension takes the caller as a delegate the Host or Composition
  supplies, as `MapLeveeOperations` does, and a route whose credential is in its URL (a status link) has that delegate
  turn the token into a principal scoped to what it opens, never an `AnonymousPrincipal` with the token in the input.
- LEVEE002 judges a Tool's Projection or Client by what it names, not by its references: a Tool may reference a
  Composition that maps a Projection (the Projection comes with it) and call its registration, and naming a Projection's
  or a Client's type or extension, or holding a value of theirs, is refused, with the fix: the Composition's `AddX`
  alone, never `MapX`.

### Levee.Cli
- `dotnet levee new`'s `AGENTS.md` says Levee is pinned, the tool and the packages together, moved to a version named
  exactly, and how to clear NuGet's HTTP cache when `--prerelease` still resolves the version before a release.

### Documentation
- The site's quick start installs the CLI at the latest release (`--version`), and with the README says that just after a
  release `--prerelease` can resolve the version before it from NuGet's local cache, cleared with
  `dotnet nuget locals http-cache --clear`.
- LEVEE021's page shows a Projection's caller made where the app composes: a shared note's `MapSharedNote(caller)`, the
  delegate in Composition turning the route's token into a `LinkPrincipal` for that one order.

## 0.0.1-alpha.3.1 (2026-11-28)

Fixes to alpha.3, from a trial, checked by a second
run on the fixes.

### Levee
- **Breaking:** a versioned edit names the root it edits, and is refused as it loads that root, not only as it writes.
  `IVersionedOperation<TId>` adds `TId RootId` to `ExpectedVersion`, implemented explicitly over a positional parameter:
  `uint IVersionedOperation.ExpectedVersion => Version;` and `Guid IVersionedOperation<Guid>.RootId => Id;`. The root
  it names, loaded at any version but its caller's, fails the load itself with 409 `store.stale`, so a handler that calls
  a vendor after loading never calls it on a version its caller didn't see (the hand check both trial apps wrote goes
  away); roots it only reads aren't held, and the write's `where` still holds it. `TId` is the type the root is keyed by
  and must key it alone: start refuses one that keys no root, several (two roots keyed by `Guid`), or a composite key,
  with the fix, a typed id in Kernel (`public readonly record struct InvoiceId(Guid Value)`, its key mapped with
  `HasConversion`). An operation that implements only `IVersionedOperation` is refused by LEVEE114.
- **Breaking:** a stale edit that would write nothing is refused `store.stale`, where alpha.3 held it to nothing and let
  it succeed: the version is the edit's precondition, not a property of its write.
- **Breaking:** `IAmbientTransaction` is internal, Levee's own (Oxbow's job queue enlists through it). An app's SQL on
  the operation's connection kept row-level security and the audit but skipped what the context holds: the aggregate
  rules, versioning, `IVersionedOperation`. SQL goes through the context the unit of work holds,
  `db.Database.SqlQuery(...)` and `ExecuteSql(...)`, in the operation's transaction; a set-based write there (raw SQL,
  `ExecuteUpdate`) isn't held to a caller's expected version, so a change that must be is the aggregate's own method.

### Levee.EntityFrameworkCore
- A root that navigates to an entity, or refers to another by a key whose delete would write it, is told how to refer by
  key: `HasOne<Other>().WithMany().HasForeignKey(x => x.OtherId).OnDelete(DeleteBehavior.Restrict)`, with no navigation.
  It passes the aggregate language, and a save that adds both inserts the one referred to first, where a key the model
  doesn't know about left the order to chance and a foreign key refused it. `docs/postgres.md` shows the shape.
- `docs/postgres.md` says a raw read of a root (`FromSql`) selects `xmin` too, since `*` doesn't return a system column,
  and what EF or Postgres answers when it's left out.
- Oxbow's tables installed with no `AddLeveeOxbow()` are still refused before the first operation, but with their own
  fix: register Oxbow in the Host, or drop its tables if the app runs no jobs. The isolate-or-share fix sent the app to
  put row-level security on Oxbow's queue. They're told apart by the names `db schema --jobs` installs, never by prefix,
  and only for the message: an app's own `oxbow_`-named table still gets isolate-or-share.

### Generator and analyzers
- LEVEE116: a read's result, or a subscription's item, holds no `[Secret]` at any depth or in any subtype its contract
  declares: a secret is shown once, by the write that makes it, and a keyed write answering a view that declares one is
  never replayed. Its fix tells it from `[Personal]`. The catalog refuses the same where it's made, for an assembly the
  build didn't judge.
- LEVEE105's fix names the conventional answer for each write: a versioned edit is `Idempotent` (a repeat is stale), a
  create whose caller picks the id is `Conflicts`, any other harmless repeat is `Idempotent`, and `None` is only for a
  write that must never run twice and is never a job.
- The generated registration claims only Application's own internal classes: a record or a public class a handler or
  process takes is settings, which Composition binds, so registering it after `AddLeveeOperations` is no longer shadowed
  by a scoped construction of it.
- **Breaking:** LEVEE018's fix no longer offers `IAmbientTransaction`'s connection, and a record that takes a connection is one of
  its own, as a class's is: with the operation's connection Levee's alone, the app has none to hand it. Reading Oxbow's
  `IOxbowTransactionAccessor.Current`, the same connection Levee hands Oxbow for its inserts, is refused outside a Tool.

### Levee.Cli
- `dotnet levee new`'s Host works the `default` queue (`o.Queues["default"] = new QueueOptions { MaxWorkers = 10 }`). It
  worked none, so it only enqueued: a scaffolded app's jobs and processes sat in `oxbow_job` and never ran, and nothing
  said so. Its `AGENTS.md`, the README and `docs/jobs.md` say a process that works no queue runs none of its jobs.
- `dotnet levee catalog` reads a Composition project, by its directory or its assembly: a directory holding one project
  builds and reads that project (a Host's directory too, which answered "No operations"), and a library's output finds
  the packages it references (Levee among them) where its `deps.json` says restore put them, and its frameworks (ASP.NET
  Core) beside the tool's runtime. An assembly whose references can't be found is a message saying which, never a stack
  trace.
- `dotnet levee check` analyzes a project only once the projects it references are analyzed. An analyzed build remakes
  its outputs, the apphost deleted and written again, and a test project referencing the Host copies them: analyzed side
  by side, the copy could find nothing there (MSB3030), and the check came back incomplete for a clean app.
- `dotnet levee new`'s `AGENTS.md` names alpha.3's shapes: a versioned edit, an idempotency key and `Levee.Client`, a
  process and its steps, work after a commit as a job, scheduled work as an Oxbow periodic job, a record that outlives a
  rollback as an internal operation Composition sends, `[Personal]` and `[Secret]`, a value object, pipeline tests on
  `Levee.Testing`.

### Documentation
- Scheduled work is an Oxbow periodic job, not a hosted service's loop (LEVEE021, and [jobs.md](docs/jobs.md#scheduled-work)'s
  new section): Oxbow's leader enqueues each run once, whichever node it's on; its worker sends an operation as a
  `SystemPrincipal`, and that operation starts a process per tenant.
- The site serves its docs to agents as markdown, in one fetch: [llms.txt](https://rkingon.github.io/Levee/llms.txt)
  indexes every page as the sidebar groups them, `llms-full.txt` is every page and rule under its title and URL, and
  `llms-small.txt` leaves out decisions and benchmarks; each opens with the latest release tag. Every page's head links
  `llms-full.txt`, and the scaffold's `AGENTS.md` says to read it before designing anything. The site builds on pull
  requests too, and fails if a page or rule is missing from the files, or HTML, a relative link or `docs/trials` is in
  them.

## 0.0.1-alpha.3 (2026-11-28)

Writes that hold under retries and races.

### Levee
- `IVersionedOperation`: an edit held to the version of the aggregate its caller saw (`ExpectedVersion`, implemented
  explicitly over a positional parameter, as `IScopedOperation` is). Its root is held to that version as it's written,
  and the edit is refused as 409 `store.stale` if it moved on. One that writes nothing is held to nothing, since a write
  that changes nothing loses no one's edit. One that creates a root, or changes more than one aggregate, is a bug,
  answered `internal`.
- Idempotency keys for retryable writes: `Dispatcher.SendAsync(operation, principal, idempotencyKey, ct)`, and the
  `Idempotency-Key` header over HTTP. A write sent again with the same key, by the same caller in the same scope, answers
  its first result without running again, the wire it answered then; equal requests at once make one write; a key sent
  with other input is 409 `idempotency.mismatch`. The key and its result commit with the write, so a request that rolled
  back leaves nothing to replay. A result carrying a `[Secret]` (by the contract as it is now) is never replayed: 409
  `idempotency.replayed`, since a secret is shown once. A key holds for `LeveeOptions.IdempotencyKeyLifetime` (24
  hours), counted from just before its commit: work that runs at COMMIT (a deferred constraint) runs inside it. An
  anonymous caller can't hold one (`idempotency.invalid_key`), since every anonymous caller is one subject. A read
  ignores its key.
- A result, or a stream's item, that its contract says isn't null and is, is a bug of the handler, answered `internal`
  (a stream's ends with it), typed or as JSON: the generator carries each result's declared nullability on its descriptor
  (`OperationDescriptor.ResultNullable`), and `/ops` shows a result that may be null as one. A result sent as JSON, and a
  stream's item, is written once and read back before it's answered (a result before it commits), so one its own contract can't read is a bug that rolls back. A keyed
  request is compared by where it was asked (its scope's kind: a platform request and an unscoped one are two) and its
  input as it was received. A typed input is taken once (written, and read back as what its key, its handler and its
  audit's redaction read), whether it's sent, subscribed to, enqueued as a job or starts a process, so a sequence read
  once is the same to all of them; a converter that writes anew each time still writes anew for the audit. A member sent
  twice, in any case, is `input.invalid`, and so is an input whose converter throws, whatever it throws; a typed send or
  subscription refused that way is told as an outcome. Whether a result
  may be replayed is judged by its contract's type and told to the claim, which never reads what was kept when it may not.
- `ProcessContext.StepAsync(name, run, ct)`: a process's durable step. Its success is recorded under its name, and every
  later run (a retry, a snooze, a rescue) gets it back instead of running it again, so a process written from the top
  resumes where it was. A failure records nothing. A step's result type, and a process's input, are held to the contract
  language before the step acts or the process starts (a public constructor the wire calls, no public field it doesn't
  write), so what's recorded reads back; a step's result is never null (`where T : notnull`; a null answered is refused, unrecorded); a
  result whose type declares a `[Secret]` is refused before the step acts, unless jobs seal their inputs. Every write a process's run
  sends, through its context or a helper it hands its principal to, takes its attempt's lock first, so a run the rescuer
  has taken over can't commit.

### Levee.EntityFrameworkCore
- **Breaking:** an aggregate is its root's row, versioned by it.
  - Every root's version is Postgres's `xmin`: `configurationBuilder.AddLeveeConventions()` in the context's
    `ConfigureConventions` maps it (on `uint Version { get; private set; }` when the root declares one, a shadow property
    otherwise), and no migration creates it. Two operations changing one aggregate at once can't both commit: the second
    is 409 `store.stale`.
  - Every part of an aggregate is a complex type on its root's entry (`ComplexProperty`, `ComplexCollection(...).ToJson()`):
    a value, so a change anywhere in it is a change of the root and a write of its row, which EF holds to the version it
    was read at. Inside an aggregate only the root has an identity the outside sees; a part that needs one holds it as a
    value. An entity of its own is an aggregate of its own, referenced by its id. A root in an inheritance hierarchy, split
    across tables, without the version, navigating to any entity (another, or an owned type), or holding a key whose
    delete writes it (a cascade, EF's default for a required one, or `SetNull`, whatever it refers to), fails before the
    first operation, with its fix. The root shows its parts read-only (`IReadOnlyList<Line>` over a private list, which EF
    maps: `ComplexCollection<List<Line>, Line>("_lines", ...)`), and LEVEE007 holds the parts it hands out to the same as
    the root: no public setter.
  - One aggregate per operation is the convention, held for an `IVersionedOperation`: the root it changes is held to the
    version its caller saw in the write's own `WHERE` (so a stale edit is stale, whatever else the write would trip over),
    and whose version each save actually moved is checked after it (a callback's change counted; a root a callback began
    tracking, loaded or added, refused): it changes one aggregate, which it doesn't create. An unversioned operation may change
    several, each held to its own version. What the unit of work doesn't see (raw SQL, `ExecuteUpdate`) moves a row's
    `xmin` but isn't held to a caller's version.
  - Every save of an operation goes through its unit of work, and the first that fails fails the operation: every later
    flush, and the commit, throws the same failure, however the handler caught it. A `SaveChanges` of the context's own
    inside an operation, a callback's inside the unit of work's own save included, is refused and fails it the same way:
    `IFlush` writes pending changes.
- Needs EF Core 10.0.15 and Npgsql's provider 10.0.4: 10.0.0 can't delete a root holding a complex collection.
- **Upgrading** an installation from before alpha.3, as the owner: `migrationBuilder.UpgradeLeveeSchema()` (or
  `LeveeSchema.Upgrade(schema)`) adds the idempotency keys, and is safe where `AddLeveeSchema()` already made them, so a
  fresh database replaying both migrations gets them once. `LeveeSchema.SweepExpiredKeys()` removes keys past their
  lifetime.
- **Rolling out** keys: an alpha.2 server ignores `Idempotency-Key`, so a write retried against it can run twice. Upgrade
  every instance serving `/ops` before clients retry writes.

### Levee.Oxbow
- **Breaking:** needs Oxbow 0.2.0-alpha.5 and its schema version 3 (`job_step`): apply Oxbow's pending migrations
  (`OxbowSchema.GetMigrations(fromVersion: 2)`). Then, with the `Levee.Cli` tool updated to alpha.3 (alpha.2's leaves out
  `oxbow_job_step`), run the SQL `dotnet levee db grants <role> --jobs` prints as the owner, and after it whatever the app
  grants itself: Levee's grants reset the role to its allow-list, so an app's own grant (a table with a policy of its own)
  is applied again after them. A step's result is kept as the wire's bytes.
- **Breaking:** with `AddLeveeJobs(sealSecrets: true)` every process is sealed (`levee_process_sealed`), its steps'
  results with its input. A process started `Unique` then needs Oxbow's `ArgsEncryptionOptions.UniqueKeySecret`, as a
  sealed operation does. A process queued before the upgrade still runs as the plaintext kind: a unique one doesn't block
  its sealed twin, and one whose new code takes a step whose result declares a secret is refused at that step. Let those
  drain (or cancel them) before deploying such steps, or starting the same input again.

### Levee.Client
- New: a typed client for `/ops`, on the contract wire the platform reads and writes itself (`ContractWire`, shared by
  the dispatcher, the projections and the client), typed by a Contracts project's `LeveeCatalog.Catalog`.
  `SendAsync(operation, ct)` answers `Result<TResult>`; an input refused as the platform would refuse it is
  `input.invalid` before anything is sent; a failure reads back as the platform's own `Error` when its problem agrees
  with its status; anything else (a connection refused, a body cut off, a sign-in page, what the contract doesn't read,
  null where it promises a value, a problem whose kind isn't one of the kinds by its name, a body that stalls past the
  `HttpClient`'s timeout, a stream's refusal included) is `Unavailable` `platform.unreachable`, with the `Retry-After` of
  whatever answered (a gateway's too).
- A write carries an idempotency key across its retries, so a retry after a lost answer finds the first result.
  Transient failures are retried (`LeveeClientOptions.Retries`, 2) after the failure's own wait (`Retry-After`, as a
  delay or a date) or a doubling delay, and never past `RetryWindow` (30 seconds) from the first send, however late a
  wait ends; a write acting outside the platform (`Effects.External`) is
  retried only when it declares a repeat safe (`Idempotent`). `IdempotencyKeys = false` is for a client that sends as no
  one: its writes are sent once.
- `SubscribeAsync` answers a `LeveeSubscription<TItem>`: its items as they come, ended by the platform's last failure as
  `OperationFailedException`, and closed when it's disposed, read or not.
- `AddLeveeClient(catalog, http => ...)` registers it through `IHttpClientFactory`; the app's authentication is a
  handler on what it returns. The core roles can't reference it (LEVEE008).

### Generator and analyzers
- **Breaking:** `OperationDescriptor.Create` and `CreateSubscription` take the result's nullability: rebuild every assembly
  holding a generated catalog against alpha.3 (Contracts, Composition, and a Host, Tool or test project that generates its
  own), since a catalog generated by alpha.2 calls the old signatures.
- LEVEE114: an `IVersionedOperation` declares `Effects.Write`. That it changes the one root it loads is held at run time.
- LEVEE115: a process's input (every one it's registered for) and a step's result are in the contract language, judged as
  LEVEE104 judges an operation's; a record a Contracts project declares (a view a step's operation answers) is judged there.
- LEVEE007 holds the parts an aggregate root hands out (a line in the list it shows) to the same as the root: no public setter.
- LEVEE104 refuses an operation that declares more than one contract (`IOperation<int>` and `IOperation<string>`): a
  caller sending it as one would read the result of the other.
- LEVEE004 also refuses app SQL that calls the idempotency key functions (text that begins as a statement does: `select`,
  `with`, a `DO` block); a message that only names them, as a call or not, is fine.

### Levee.Cli
- `dotnet levee new` scaffolds the context with `AddLeveeConventions()`.

## 0.0.1-alpha.2 (2026-11-27)

### Levee
- `[Operation(Unscoped = true)]`: an operation in no one's scope, for what touches no tenant's rows (a health check, a
  lookup in a `Shared` table). It sees no tenant's rows, where `Platform = true` sees every one; `WorkScope.Unscoped`
  tells an access policy which it is.
- `AnonymousPrincipal`: a caller with no credentials, for what anyone may do. An operation in its caller's own scope,
  or across every scope (platform), answers it `Unauthenticated` (401), whatever the access policy grants: what anyone
  may do is `Unscoped`. A policy from alpha.1's scaffold (`"anyone" when Scope.Key is null`) grants unscoped operations now.
- `OperationContext.NewId()`: a UUIDv7 at the operation's time, later than every id the operation made before it (a
  42-bit counter in the version's sequence bits, RFC 9562's method 1, seeded from random bits of its own, so every id
  keeps the operation's own time and operations in one millisecond don't collide), where
  `Guid.CreateVersion7(context.Now)` would order ids minted in one operation at random.
- Processes: `IProcess<TInput>`, long-running work an operation starts with `IJobs.StartAsync` (inserted in its
  transaction, run only if it commits) and `Levee.Oxbow` runs as a job, outside any transaction. Each step is an operation
  it sends through `ProcessContext`, as its starter, in their scope; `Snooze` runs it again later, from the top, reading
  where it was. The generated registration finds a process in Application. A process started in a scope (or in none) stays in it, step
  by step, its principal (each run's own copy) held there by whatever path it reaches the dispatcher; one the platform started may act in any. A stored process resolves only to a registered process's input, and
  one that snoozes before its first await isn't counted as failed.
- `IChangeSignals`: change notifications, the store's own. Raised in an operation and delivered when it commits, never if it
  rolls back; watched from a subscription's handler in the scope the dispatcher authorized (every scope's for a platform
  one). A platform operation names the scope it changed; one with no scope is an unscoped
  operation's, heard only by unscoped watchers. `WatchAsync` returns once Levee listens, so watching, reading, then following misses nothing, and a signal with no
  key after the listening connection comes back says to read again. A signal is a kind and a key, a hint to read again.
  `Levee.EntityFrameworkCore` serves it over one Postgres `LISTEN` connection per process, Levee's own.
- `[ValueObject(typeof(string), Format = ..., Pattern = ...)]`: a value object written by its own converter says what
  it writes, and every schema (the catalog's, each MCP tool's) shows that, nullable where the member is; a member's
  `[Description]` is its description in every schema, a nullable member with a default included; a nullable reference
  value object allows null. LEVEE104 refuses a contract type written by its own converter
  without one, and a value object's converter is handed only the JSON its `[ValueObject]` says it writes. A value object is
  one JSON scalar; LEVEE104 refuses any other wire, and so does the contract wire.
- **Breaking:** the contract wire is Levee's, one and unconfigurable. `LeveeJson.Create` and `LeveeOptions.Json` are gone:
  every schema Levee shows is `LeveeJson.Options`'s, so a setting changed would make each a promise the wire breaks.
  It's strict (unknown members refused, nullability and required parameters respected, every member written) and numbers
  are numbers both ways (Web's reading of one from a string is off). A value's JSON is its value object's own: a
  converter goes on a `[ValueObject]` type, never a member, and a `[ValueObject]` has one. A contract can't loosen the wire
  (`[JsonNumberHandling]`, `[JsonUnmappedMemberHandling(Skip)]`, `[JsonExtensionData]`, any `[JsonIgnore]`: a member off
  the wire is skipped when sent, not refused, so a contract carries what's on its wire and nothing else). Its resolver is Levee's own and sealed, with nothing to add to. Contracts are written in a small, closed language, so a type's schema is its parameter list and the wire can't
  disagree with it: values (scalars, enums, value objects), lists and dictionaries of them, plain positional records whose
  members are their parameters, and a choice of them (an abstract record with no members, its `[JsonDerivedType]`
  subtypes plain positional records). Anything else (another property or field, a constructor, a base, a struct, an
  interface, a JSON attribute but `[JsonPropertyName]`) is refused by LEVEE104 and by the catalog where it's made (a
  host's start, the generated catalog test), naming the operation. A referenced assembly's operation is judged where it's
  declared and carried as declared where it's composed, never left out of the catalog.
- **Breaking:** the unit of work is Levee's alone. `IUnitOfWorkFactory`, `IUnitOfWork` and `AuditEntry` are internal: an
  app's own would keep the transaction and lose what Levee's Postgres unit of work holds (row-level security checked at
  startup, the guard on the context, the audit, classified failures). `AddLeveePostgres<TContext>()` is the unit of work.
- An input built in-process with null where its type forbids it is refused as `input.invalid` before any transaction
  opens, as the wire refuses it, not failed as `internal` by the audit's redaction. Each call's input is redacted once,
  for the audit and the outcome both.
- **Breaking:** internal by default, public only what an app writes against. Internal now: the dispatcher's by-name and
  JSON entry points (`SendJsonAsync`, `SendFromClientAsync`, `SubscribeJsonAsync`, `SubscribeFromClientAsync`,
  `AuthorizeAsync`, `AuthorizeFromClientAsync`), which Levee's projections use for an app; `CurrentOperation`; and
  `LeveeJson.Redact`, `FindSecret`, `FindSecretIn` and `Schema`, which the audit, outcomes, jobs and catalog apply
  themselves. In `Levee.AspNetCore`, `OperationView` (the catalog's wire shape); in `Levee.Oxbow`,
  `OperationUnavailableException`.

### Levee.Testing
- `LeveePostgresOptions.LeveeSchema = false` for an app whose own migrations add Levee's schema, and `Schema` for one
  that keeps Levee's objects in a schema of their own, as production does.
- New: `LeveePostgres.StartAsync`, Postgres for pipeline tests as production has it (Testcontainers): the owner runs
  Levee's schema, the app's migrations and its SQL, and the app connects as a role that owns nothing and doesn't bypass
  row-level security. Referenced from Test and TestSupport projects only.

### Levee.EntityFrameworkCore
- **Breaking:** the runtime role's grants are an allow-list. `LeveeSchema.Grants(role)` grants exactly the tables a Levee
  policy holds (`Isolation`, `Shared`) and resets the role to them; a table isolated later is granted as its policy is
  made. A table without one is unreachable, whatever names it: no blanket grant, no default privileges. Run Levee's
  grants first, then the app's own.
- Before the first operation, what the role can reach beyond Levee's grants (by table or column, in any schema it can use) is
  checked as what the context maps is, and so is the role itself: a superuser, a role that bypasses row-level security,
  or one that owns a table row-level security holds fails before the first operation. The tables Levee.Oxbow installs are left to it by name, not by prefix.
- `LeveeSchema.Grants` resets the role to its allow-list: it revokes exactly what the role holds, wherever it is (by
  table or column) and the default privileges (per schema and database-wide) that would grant it more, then fails naming
  anything another role granted that it couldn't take back, and anything it still reaches in effect (through a role it
  belongs to, or PUBLIC) beyond what this installation allows, read from the privileges themselves as an allow-list (so one a
  later Postgres adds, as 17 added `maintain`, is refused, not missed): another's table nothing, its audit reading
  only, its own tables what row-level security holds (`truncate` would empty every scope's rows). An extension's own
  relations (PostGIS's `spatial_ref_sys`) are the extension's, here and in the first operation's check. The runtime
  role belongs to no role: a group, or a predefined one such as `pg_read_all_data`, lends it what no ACL shows, so
  `Grants` fails naming it.
  `Grants` is one statement: refused, it changes nothing (the registered role included), whatever the client's autocommit;
  `dotnet levee db grants --jobs` runs Oxbow's grants inside that same statement, so both hold or neither does, standalone
  or inside a caller's transaction, which it never commits. It grants only this installation's tables: a second Levee
  schema's tables and audit stay its own role's. A schema's owner provisions it without rights over anyone else's.
- **Breaking (schema):** the audit's policies are a read (`levee_scope`) and an insert (`levee_audit_insert`) that takes an
  unscoped operation's record, so an unscoped write commits when the audit's owner is an ordinary role. A database
  made by an earlier alpha runs, as the audit's owner: `drop policy levee_scope on levee_audit;` then the two
  `create policy` statements from `LeveeSchema.Create`.
- A context registered more than once (the separate store beside its `AddLeveeSeparateContext`) fails the host's start.
- A watch waiting for, or reading, the listening connection ends when the host does.
- `[SeparateContext("OpenIddict")]` and `AddLeveeSeparateContext<T>`: a separate bounded context's store (identity:
  OpenIddict's) beside the app's, used by the library it names outside every operation, kept apart by the database: it
  connects as a role of its own, and the app's role reaches only the tables Levee's policies hold. The host's start
  refuses it registered any other way, connecting as the app's role, or mapping an entity that isn't the library's (an
  assembly built with Levee is the app's); LEVEE018 refuses the app's own code holding it.
- LEVEE021 (new): a principal is made only where the app composes (Composition, a Host, a Tool), and a process sends
  through its `ProcessContext`, never a `Dispatcher` it holds.
- LEVEE112 (new): one process per input across the composed app, or a queued run would go to whichever DI resolves.
- LEVEE113 (new): an access policy reads the scope's `Key`; one that grants by the access word alone, or reads only
  `Scope.Platform`, lets any caller into any scope. A policy that refuses everything is exempt. `dotnet levee new`'s
  policy grants `anyone` only at platform scope.
- LEVEE022 (new): change signals go only through `IChangeSignals`; SQL naming `levee_signals` is refused.
- LEVEE021 also refuses holding a principal (a constructor parameter, field or property) in Kernel, Contracts, Domain,
  Application or an Adapter: those act as the caller their context names. Acting as the system is a Host's or
  Composition's own code, as LEVEE016, LEVEE018 and LEVEE008's messages now say.
- LEVEE003 refuses a clock (`TimeProvider`, NodaTime's `IClock`) held by an operation's or a subscription's handler: a
  handler's time is `OperationContext.Now`, its ids `OperationContext.NewId()`.
- LEVEE020 refuses `OperationAttribute` named as a type anywhere outside an attribute.
- LEVEE020 follows reflection into Levee's types through `Type` locals and fields, `Type.GetType`, `GetTypeInfo`, the
  reflection extensions and activators, and judges an `[UnsafeAccessor]` by its target; it refuses a `dynamic` call on the
  `Dispatcher`.
- LEVEE005 refuses reflecting on the container and the DI extensions to locate services, outside where the app composes.
- LEVEE004's migration exemption covers only SQL handed to the `MigrationBuilder`.
- LEVEE003 refuses Visual Basic's `DateAndTime` clock, and NodaTime's `SystemClock.Instance` outside where the app composes.
- LEVEE018 refuses holding a separate context in every role; Composition and a Host name it only as a registration's type
  argument.
- LEVEE104 checks the members System.Text.Json writes: `[JsonIgnore]` left out, `[JsonInclude]` fields and non-public
  properties in. LEVEE108 refuses a `Default` on a set (`Many`) port.
- LEVEE015 allows an adapter's extension only in the registration shape, called to register. LEVEE006 exempts .NET's
  generators only by their output's path shape, and refuses a TestSupport project that's a test project or an executable.
- The generated registration adds a closed generic helper as constructed.
- LEVEE104 leaves System.Text.Json's own converters alone (`JsonStringEnumConverter` on an enum): the schema shows what
  they write.
- The generated registration finds Application's own classes its handlers and processes take, at any depth (a store, a
  calculation over ports), and registers them scoped; a class that takes a value is configuration, Composition's.
- **Breaking:** a LEVEE suppression builds only while the app declares it's migrating,
  `<LeveeAllowSuppressions>true</LeveeAllowSuppressions>`; elsewhere LEVEE006 refuses it. `check` stays red either way.
- LEVEE006 leaves .NET's own source generators' output alone (`[GeneratedRegex]` emits a bare `#pragma warning disable`),
  and holds every other generator's to the rule.
- LEVEE004 leaves an EF migration's SQL alone: it's the owner's, run at migrate, so it may backfill the audit.

### Levee.Cli
- `generate operation` takes `--unscoped` and `--caller-scoped` beside `--scoped-by` and `--platform`; `catalog` shows
  each operation's scope (`input`, `caller`, `unscoped`, `platform`), as `scope` in its JSON, and a generated test
  asserts all three scope flags.
- The scaffold's anonymous caller is Levee's `AnonymousPrincipal`, so the dispatcher's 401s hold for it.
- `dotnet levee check` no longer passes a failed analyzed build: a project whose analyzed build fails on anything but a
  LEVEE rule is named with its errors and its analysis is incomplete, in the verdict and in `--json` (an entry per project,
  `"incomplete": true` and no rule; each finding gains `"incomplete": false`). It reads a multi-target project's findings
  (`[App.csproj::TargetFramework=…]`) once each, and builds the app at its real path, so an `.editorconfig` applies as it
  does to `dotnet build` in the directory. `--json` lists projects that don't compile.
- `dotnet levee check` ends with its verdict: not on Levee yet while any rule is broken or suppressed, or a project
  doesn't compile.
- `dotnet levee db isolate` and `share` take a table in a schema of its own (`billing.invoices`), as the docs say.
- `dotnet levee check` lists every suppressed LEVEE rule with its reason and fails until none is left: a suppression lets
  a migration build, never makes it green.
- `dotnet levee check` takes stock partway through a migration: projects that don't compile are named, and the rest are
  still checked.

### Generator and analyzers
- LEVEE104: a converter goes on the value's type, never a member; a library's attribute deriving `JsonConverterAttribute`
  is one too; a `[ValueObject]` has its converter; `[JsonNumberHandling]` other than strict, `[JsonUnmappedMemberHandling(Skip)]` and
  `[JsonExtensionData]` and `[JsonIgnore]` are refused on a contract, through the interfaces a result extends and the subtypes a
  `[JsonDerivedType]` declares too; so is a contract type with more than one public
  constructor and none marked `[JsonConstructor]`, which the wire writes but can't read back.
- LEVEE113 takes a policy returning a `static readonly Error` as refusing everything; LEVEE021 doesn't count a delegate
  that takes a principal (`Action<Principal>`) as holding one.
- LEVEE003: a handler holding a port that tells the time (a `[Port]` or delegate answering a date or time at once without
  being handed one) holds a clock, as one holding `TimeProvider` does. In Application only a process holds a clock: a
  helper class holding one would hand the wall clock to every handler that takes it.
- `[Port(SelectedBy = "...", Default = "none")]`: an optional port's null object serves when its setting isn't set, so
  only a deployment that uses the port configures it (LEVEE108 holds the default to an adapter that exists).
- LEVEE015 lets Composition call an adapter's own registration, one `IServiceCollection` extension in its Adapter
  project for what it needs beyond its ports; nothing else of an adapter's.
- A Tool binds the ports it references, not every port the app declares (LEVEE107 holds a Host and Composition to all).
- LEVEE020 refuses reflection into Levee's own types (`typeof(Dispatcher).GetMethod(...)`): what Levee keeps internal
  is its own, and what it makes public is called.
- LEVEE020 refuses a by-name surface of the app's own (reading an operation's `InputType` or `ResultType` from its
  descriptor) and a contract that sends itself (the `Dispatcher` from Kernel, Contracts or Domain): sending by name is
  `MapLeveeOperations` and `WithLeveeOperations` alone.
- LEVEE020 refuses calling the composition's plumbing by hand (a generated `LeveeRegistration_*`, `PortSelection`),
  which is public only because the root's generated code calls it; the generated registration is hidden from IntelliSense.
- A `TestSupport` role for what several test projects share (fixtures, fakes, a harness): held to no code rule, like a
  test, and referenced by tests alone.
- Every rule's help link opens its page on the site (`https://rkingon.github.io/Levee/rules/levee0nn/`).

### Documentation
- The packed README links each guide to its page on the site, not the repository's `docs/` paths nuget.org can't follow;
  it names a subscription's route, `GET /ops/{name}/events`.
- The access policy lives in Composition, where the catalog is composed, so its refusals reach `GET /ops`.
- Recorded the open proposal for `ProcessContext.StepAsync` in the [decision log](docs/decisions/).
- The Starlight site includes a NuGet quick start, the guides, and a stable reference page for each build rule. Pages preload their self-hosted fonts to keep text stable on first load.

## 0.0.1-alpha.1 (2026-11-26)

The first release: the keystone, for feedback from the apps migrating onto it. Everything may change.

### Levee
- **Operations.** `[Operation(name, access)]` with effects, idempotency, declared errors (`Errors`), metadata
  (`[OperationMetadata]`) and one scope: the input's (`IScopedOperation`), the caller's (`CallerScoped`, `IScopedPrincipal`)
  or every scope (`Platform`). `Internal` operations never reach a projection. Subscriptions (`ISubscription<TItem>`).
- **The dispatcher.** Scope, authorize (`IAccessPolicy`), unit of work, admit (`IAdmission`), handler, audit, commit, for
  every call, job and subscription. `IOperationOutcome` is told how each call ended, cancellations included, and how each subscription opened,
  within `LeveeOptions.OutcomeTimeout`, never failing the operation. A principal's scope is read once per call.
  `OperationContext.Now` at the store's precision.
- **Failures.** `Result<T>` and `Error`, made only by its factories, with a closed `ErrorKind`: `internal` is the
  dispatcher's alone, for a bug, logged once under its trace. `Fields`, `RetryAfter`, `Transient`. `LeveeErrors` for
  Levee's own codes (among them `store.stale`, `store.invalid_value`, `caller.unconfirmed`). Input its own type refuses is
  `input.invalid`; a result is serialized before the commit. `ProblemView`, the one wire shape for a failure. `RefuseUndeclaredErrors` for tests.
- **Ports and adapters.** `[Port]` (one adapter, a `SelectedBy` setting, or a `Many` set), `[Adapter]` with lifetimes,
  `IAdapters<TPort>`, repositories as ports; only the chosen adapter is registered. `IFlush`, `IAmbientTransaction`.
- **Personal data and secrets.** `[Secret]` (write-only, never stored unsealed) and `[Personal]` (redacted in the audit
  and outcomes). Redaction is the serializer's own pass: each marked member is written as its marker wherever the
  serializer writes it (nested records, collections, nullable values, interfaces, derived and fallback types), a mark on
  an abstract or interface member holding for the property that implements it, and a value its own converter writes whole
  marked whole when its type carries a mark. `LeveeJson.FindSecretIn` finds a secret in a value the same way.
  Inputs are typed all the way down (LEVEE104 refuses `object`, raw JSON, `dynamic`, non-generic collections, the app's
  own included), so no member hides from either. A subscription's input, which travels in its URL, holds no `[Secret]`.
- **The strict wire.** `LeveeJson`: unknown members and missing required members refused; schemas for every contract.
- **Jobs.** `IJobs`: an operation enqueued in its caller's transaction, authorized as the caller, run as a `JobPrincipal`
  in the scope it was authorized in; `IJobPrincipals` restores the app's own principal, and a run restored as another
  subject or scope is cancelled.

### Generator and analyzers (shipped in `Levee`)
- Roles: Kernel, Contracts, Domain, Application, Adapter, Infrastructure, Composition, Host, Client, Projection, Tool,
  Test; every project a Levee project references declares one.
- The catalog, handler and adapter registration, and port binding, generated across the app's assemblies; a Contracts
  project's own `LeveeCatalog` for clients.
- LEVEE001–020 and LEVEE101–111, each with `Fix:` in its message and a long form in `dotnet levee explain`. Turning them
  off, by property, config severity, a global config, a generated-file header or a Test role on a project with no test
  framework, is itself refused (an IDE's design-time pass excepted).

### Levee.EntityFrameworkCore
- Every table the app's context writes to, however it's mapped, has forced row-level security and a policy (`Isolation`,
  `Shared`, or the app's own), and every view it maps is judged by what it reads, down to the tables,
  checked before the first operation: a forgotten policy fails closed. Refusals classified
  as `store.stale` (no row to change) and `store.invalid_value` besides the others.
- The Postgres unit of work: one transaction per operation, `read only` when declared, `levee.scope` for row-level
  security, COMMIT never cancelled by the caller, store failures classified (undeclared writes, scope violations,
  conflicts, constraints, contention, an unreachable store).
- `LeveeSchema`: the scope functions, the append-only audit added to only through `levee_audit_write` (stamped by the
  database), isolation policies (`Isolation`, and `Shared` for tables every scope reads) and the runtime role's grants,
  qualified by schema.
- The app's context refuses commands outside a transaction its unit of work began (EF's connection probe aside); a second
  context, a context the guard can't reach and a retrying execution strategy are refused before any operation runs;
  `LeveeOwner.Run()` for a Tool's owner work.

### Levee.Oxbow
- Oxbow (0.2.0-alpha.3) enlisted in the unit of work; operations as jobs, retried when transient (after the failure's own
  `RetryAfter` when it has one), sealed when they carry secrets.

### Levee.AspNetCore
- `MapLeveeOperations`: the catalog (`GET /ops`, with schemas, errors and refusals), calls (`POST /ops/{name}`) and
  subscriptions over SSE (keep-alive, the caller rechecked in the subject and scope it opened with, an `error` event to
  end). Failures as
  `application/problem+json`; `LeveeProblems` for an app's own routes.

### Levee.Mcp
- `WithLeveeOperations`: the catalog as MCP tools, named by a fixed rule, through the dispatcher; bound inputs, rendered
  results, and a remote mode for a server with no dispatcher of its own.

### Levee.Cli
- `dotnet levee`: `new`, `generate operation`, `catalog`, `check`, `explain`, `db schema|isolate|share|grants`.
