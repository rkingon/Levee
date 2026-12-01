# Run-time checks

<!-- generated from each RunTimeCheck in Levee's packages by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What Levee refuses as an app runs, where no check at start could see it (a call's argument, what an operation did), each
with what's wrong, then `Fix:` and the shape to write. "…" is what the check names from the app it found.

## Aggregates

### History of a composite key

```text wrap
A … is one part of …'s composite key (…), which one id can't name, so its history isn't kept. Fix: key … by one id, a typed id in Kernel over a Guid (public readonly record struct …Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new …Id(value))), the rest of its key kept as values on its row.
```

### History of no root

```text wrap
No aggregate root in … is keyed by a …, so there's no history to read by one. Fix: read it by the type of the root's key, a typed id in Kernel over a Guid (public readonly record struct InvoiceId(Guid Value), its key mapped with HasConversion(id => id.Value, value => new InvoiceId(value))) when it has one: history.OfAsync(invoice.Id, ct).
```

### History of several roots

```text wrap
A … keys … in …, so whose history to read can't be told. Fix: key each root by an id of its own type, a typed id in Kernel over a Guid (public readonly record struct …Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new …Id(value))), and read it by that.
```

### History unnamed

```text wrap
… is keyed by a … stored as …, not a uuid or an integer, so its changes aren't named in the audit and its history isn't kept. Fix: key it by a typed id in Kernel over a Guid (public readonly record struct …Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new …Id(value))), minted by context.NewId(), and read it by that.
```

## Caching

### Cached secret

```text wrap
… caches …, whose … is a [Secret], shown once: the cache answers it to every read of the key until it expires, kept in plain text in this process and in the distributed store. Fix: cache a value without the secret (a view holding a reference to it), and read the secret through its port where it's needed.
```

### Elsewhere from scope

```text wrap
… invalidated … in the scope …, but runs in …: only a platform operation reaches another scope's entries, as only it reaches another scope's rows. Fix: invalidate in the operation's own scope, naming none; an operator's edit of a tenant's data is a Platform = true operation, which names the scope it changed (inScope: <yourScopeKey>).
```

### Expiry refused

```text wrap
…'s [CacheKey] keeps an entry … seconds in all and … in this process: neither may be below 0, and what this process keeps is at most the whole. Fix: [CacheKey(ExpirySeconds = <YourSeconds>, LocalExpirySeconds = <YourLocalSeconds>)], the local at most the whole, or either left out for the cache's default.
```

### In stream

```text wrap
… was … the cache in …, a subscription, which holds no transaction: nothing commits to publish what it read or invalidate after. Fix: cache in the handler of the operation the subscription reads through, and invalidate in the handler of the write that changes what it holds.
```

### Key of one value

```text wrap
… is the key of …, but a key names one value. Fix: declare a key of each value's own, each implementing ICacheKey<TValue> once.
```

### Key outside language

```text wrap
… is a cache key, whose members are written as the contract wire writes them, so one the wire drops (a tuple's fields) or can't read back would make two keys one: … Fix: make it a positional record of what the value depends on, each member a value, a list or a record the contract language holds.
```

### Outside handler

```text wrap
… was … the cache …, where no operation's scope holds it: an entry made there would be no tenant's, so any tenant's. Fix: read and invalidate the cache in an operation's handler, or an adapter its handler calls, which runs in the operation's scope; a check reads what it decides by through its port, uncached.
```

### Personal without expiry

```text wrap
… caches …, whose … is [Personal], with no expiry of its own: the cache's default keeps it, in plain text in the distributed store, for as long as a setting no reader of the key sees. Fix: declare how long it may be kept on the key, [CacheKey(ExpirySeconds = <YourSeconds>)] on ….
```

### Personal written without expiry

```text wrap
… cached a … that holds [Personal] data as it's written (a member's own type marks it), with no expiry of its own: the cache's default keeps it, in plain text in the distributed store, for as long as a setting no reader of the key sees. Fix: declare how long it may be kept on the key, [CacheKey(ExpirySeconds = <YourSeconds>)] on …, or cache a value whose types say what it holds.
```

### Shared by partition

```text wrap
…'s [CacheKey] is both Shared, one entry for every scope, and ByPartition, one for each partition's subscopes. Fix: Shared for what no tenant owns, ByPartition for what a tenant's modes share, and neither for a value read from a scope's own rows.
```

### Shared in scope

```text wrap
… invalidated … in the scope …, but … is Shared, one entry for every scope, which no scope names. Fix: invalidate it naming no scope.
```

## Jobs

### Forged enqueuer

```text wrap
Job … runs as …, but was enqueued by …, so it isn't run. Fix: enqueue through IJobs, which stores who enqueues as the transaction's unit of work runs; a job's row is never written by hand.
```

### No process

```text wrap
No IProcess<…> is registered to run what this starts. Fix: implement it in Application, where the generated registration finds it.
```

### Not from handler

```text wrap
… only from an operation's handler, as it runs, in its transaction: …. Fix: call it from the handler, awaited before it returns.
```

### Not repeatable

```text wrap
… can't run as a job: jobs run at least once, and it declares that repeating it isn't safe (Idempotency.None). Fix: declare what a repeat does, Idempotent (it leaves the same state) or Conflicts (it's refused), as LEVEE105 says.
```

### Secret input

```text wrap
… can't run as a job: its input … is a secret, and job inputs are stored. Fix: pass a reference to it, or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Secret process input

```text wrap
… can't start a process: its input … is a secret, and a process's input is stored. Fix: pass a reference to it, or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Started from read

```text wrap
… declares only reads, and starting a process is an effect. Fix: start it from an operation that declares Effects.Write.
```

### Step null

```text wrap
Step … answered null, which a step never does: its result is what every later run reads. Fix: answer a value (Unit.Value for a step that only acts).
```

### Step secret

```text wrap
Step …'s result … is a secret, and a step's result is stored. Fix: return a reference to it, or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Step sent twice

```text wrap
Step … sent … twice with the same input in one run: a step's write is kept under a key made of what it is, so the second would only be answered as the first, not done again. Fix: make each send's input name what it's for (carry the item's id, the line it's about), or send the repeat from a step of its own.
```

### Step write secret unsealed

```text wrap
…, sent in step …, answers …, a secret, and a step's write is kept to answer its rerun, but this process's results aren't sealed. Fix: answer a reference to the secret, not the secret; or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Streams

```text wrap
… streams, and a job runs an operation that answers once. Fix: enqueue an operation that does the work; the subscription reads what it wrote.
```

## Operations & the pipeline

### Check sends effects

```text wrap
…, which declares …, was sent from …: a check has no effects, and the call it checks is retried as what that call declares. Fix: send … from the handler of an operation that declares ….
```

### Process sends unrepeatable

```text wrap
… sent …, which declares that repeating it isn't safe (…): a process runs at least once, from the top after a failure or a snooze, so it would send … again, and what it did committed on its own. Fix: declare … Idempotent (a repeat leaves the same state) or Conflicts (a repeat is refused), as a job's operation is.
```

### Sends beyond its effects

```text wrap
… sends …, which declares …, and … doesn't: what an operation sends is what it does, and …'s callers retry it as what it declares. Fix: declare … on …, or send … from an operation that does.
```

### Sends less repeatable

```text wrap
… may be run again and …, which it sends, may not (…): a repeat of … would send … again, and what it did committed on its own. Fix: declare … no safer to repeat than …, or make … as safe to repeat as ….
```

### Sent after it ended

```text wrap
… was sent from …: it acts for no call, so nothing holds what it sends to anyone's contract. Fix: send it from the handler, awaited before the handler returns; work that runs after an operation is a job it enqueues (IJobs).
```

## Postgres

### Across scopes not owner

```text wrap
LeveeOwner.AcrossScopesAsync was handed a transaction of a role that doesn't own …'s Levee schema: across scopes is the owner's bootstrap, never the app's. Fix: open the Tool's connection as the schema's owner (ConnectionStrings:Owner); what the app's role does across scopes is a platform operation, sent through the Dispatcher.
```

### Not an identifier

```text wrap
"…" isn't a Postgres identifier Levee writes unquoted, as the …. Fix: name it in lowercase letters, digits and underscores, starting with a letter or an underscore, at most 63 characters (app_role, billing).
```

### Outside an operation

```text wrap
The app's DbContext ran a command outside an operation's unit of work (…), so it's not authorized, scoped or audited. Fix: send an operation through the Dispatcher; a Tool's owner work runs inside LeveeOwner.Run().
```

### Step keys not installed

```text wrap
A process's step sent a write, and the schema … can't keep its key until the process's job completes: it lacks levee_idempotency_complete(text, text, text, text), which 0.0.1-alpha.5 adds. Fix: run LeveeSchema.Upgrade as the owner (migrationBuilder.UpgradeLeveeSchema()), then Levee's grants again.
```

### Unquotable

```text wrap
"…" isn't a … name Levee can write: letters, digits and underscores, or schema.table for a table. Fix: pass the name as the model maps it, unquoted, its case kept (EnableScopeIsolation("Invoices", "TenantId") for EF's defaults, EnableScopeIsolation("billing.invoices", "tenant_id") for snake_case).
```

## Product events

### No cursor

```text wrap
The drain … has no cursor row in levee_event_cursor, though its run placed one: something removed it. Fix: leave the drains' cursors to their runs; to rewind one, update its row as the owner, never delete it.
```

### Not registered here

```text wrap
No drain named … is registered here: a job for it was enqueued by a process that registers it. Fix: register every drain in the composition every process shares (AddLeveeEvents).
```

### Tracked no event

```text wrap
… tracked a …, which isn't a product event, so nothing names it or redacts it. Fix: declare it a [ProductEvent] record in Contracts, its members in the contract language: [ProductEvent] public sealed record …(...).
```

### Unplaceable

```text wrap
The drain … filters by type, and … is neither an operation in the catalog nor an event the app declares (renamed or removed), so its filter can't place it: recorded in levee_event_rejected and counted, never left out unseen. Fix: keep the operation's name, or the event's [ProductEvent("...")] name, while its records may still be drained; to deliver it, send it again from levee_event_rejected.
```

## Security

### Blank subject

```text wrap
A principal was made with the subject …, so the audit would record what it wrote as no one's, and every caller without one as the same caller. Fix: resolve a non-blank subject where the Host authenticates the caller, an opaque id that names no one (the token's sub, an API key's id), never an email or a name; a caller with none is answered as no one (return null: 401).
```

## Subscriptions

### From read

```text wrap
… was raised by …, which declares only reads: raising a signal is an effect. Fix: raise it from the operation that writes the change, which declares Effects.Write.
```

### Into another scope

```text wrap
… raised … into another scope: only a platform operation names one. Fix: raise it with no scope, RaiseAsync(kind, key, ct), into the operation's own.
```

### Key too long

```text wrap
A signal's key is at most 200 characters: it names what changed, not what it is. Fix: key it by the row's id, and read the row again.
```

### Kind

```text wrap
'…' isn't a signal kind. Fix: lowercase segments joined by dots, as notes.changed.
```

### Outside operation

```text wrap
… was raised outside an operation, and a signal is sent with the operation's transaction. Fix: raise it from the handler of the operation that changed what it names.
```

### Platform without scope

```text wrap
… is a platform operation raising … with no scope, which would reach every unscoped watcher and none of the scope whose rows changed. Fix: name it: RaiseAsync(kind, key, scope, ct), once for each scope it changed.
```

### Watch outside subscription

```text wrap
… is watched from a subscription's handler, which the dispatcher scopes: there's none streaming here. Fix: call WatchAsync from the ISubscriptionHandler's SubscribeAsync.
```

## Testing

### Jobs without guard

```text wrap
Jobs is set, but Oxbow's tables aren't held to who enqueues after Migrate. Fix: in the migration that installs them, after OxbowSchema.GetMigrations, what dotnet levee db jobs-guard prints.
```

### Jobs without tables

```text wrap
Jobs is set, but Oxbow's tables aren't there after Migrate. Fix: leave JobsSchema on, or install them in the app's migrations (OxbowSchema.GetMigrations, then what dotnet levee db jobs-guard prints).
```

### Wire after every time

```text wrap
…'s wire gives its last answer every time (EveryTime()), so an answer queued after it would come before that answer's repeats, not after. Fix: queue every other answer first, and EveryTime() on the last.
```

### Wire ambiguous

```text wrap
'…', whose wire is faked, is the provider of …: a fake of one would leave the other sending to the vendor itself. Fix: give each typed client a provider name of its own, [Provider("name")], the name its calls are logged under.
```

### Wire credential read

```text wrap
… isn't what …'s request set: it's what authenticated it (a handler of the provider's, or its credential), which is never read, so no assertion prints it. Fix: compare it, Assert.True(sent.Carries(…)).
```

### Wire every time of nothing

```text wrap
…'s wire was told to give its last answer every time, and has none queued. Fix: queue the answer first, wire.Answers(...).EveryTime().
```

### Wire twice

```text wrap
…'s wire is faked twice. Fix: fake it once, and queue every answer on the VendorWire AddLeveeVendorWire returned.
```

### Wire unanswered

```text wrap
…'s wire was sent … with no answer left for it: a test answers each send it means, and a retry is a send. Fix: queue its answer before the call (wire.Answers(...), Unreachable(), TimesOut()), one per attempt, or the last answer for every attempt after it (.EveryTime()); or, if the test didn't mean it, find what sent it.
```

### Wire unregistered

```text wrap
No typed provider client names '…', whose wire is faked; …. Fix: fake the wire of the provider its [Provider("name")] names, composed as the app composes it.
```

## Value objects

### Unset value object

```text wrap
A … written to the wire is default(…), never made by its own parse, and its converter wrote …, not the … its [ValueObject] says it's written as. Fix: make every … through its parse (TryParse), never default or new …(); a member that may have none is a …? left null.
```

## Vendor calls

### Acts outside external

```text wrap
… … changes the vendor's state (Acts.…), and …: what an operation does outside the platform is declared in the catalog. Fix: send it from the handler of an operation declared [Operation(..., Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]; or, if it changes nothing at the vendor (a lookup, a quote), declare it [ProviderAction(..., Acts.Reads)].
```

### Billed handed twice

```text wrap
… … is billed, and a handler of the provider's sent one attempt of it to the vendor twice: each is a charge, and one send is recorded. Fix: send each attempt once from the provider's handlers (base.SendAsync once); Levee's retries are the ones that send again, and a billed send only after an attempt that failed before the wire.
```

### Billed outside operation

```text wrap
… … is billed, and is sent outside any operation's handler (an access policy, an admission, a hosted loop, a Tool's own work): there's no operation for its record to be held to, so it's refused before anything is sent. Fix: send it from the handler of the operation that needs it, through its port; scheduled work is an operation a periodic job sends. A test of the adapter alone registers Levee.Testing's recorder, services.AddLeveeBilledSendRecorder(), and asserts what it recorded.
```

### Billed unrecordable

```text wrap
… … is billed, and was sent from …'s handler where nothing records it: Levee.EntityFrameworkCore isn't composed. Fix: compose the app's database with AddLeveePostgres<TContext>(), which records each billed send.
```

### Credential changed

```text wrap
… …'s per-call credential, in …, was changed by a handler of the provider's before it was sent: the vendor would authenticate another connection than its record names. Fix: authenticate an action that sends a credential per call by its ProviderCredential alone; a handler of the provider's leaves … as the request carries it, and adds it only where it's missing.
```

### Credential is connection

```text wrap
A credential's connection is named by the credential itself, which a billed send's record and the call's span would keep. Fix: name the connection by the id the app keeps the credential under: ProviderCredential.Bearer(<yourConnectionId>, <yourToken>).
```

### Credential of its own

```text wrap
… … carries a credential of its own (WithCredential, or an Authorization header by WithHeader), and … authenticates by client credentials: its token is Levee's to send. Fix: send the request without it.
```

### Credential set by hand

```text wrap
… … sets … by hand and sends its per-call credential there too: the vendor would read one, and the record name the other's connection. Fix: take the … set by hand off; WithCredential(<yourCredential>) sends it.
```

### Credential twice

```text wrap
A request was given …'s credential after …'s: a request is authenticated by one connection, the one its billed send's record names. Fix: send it WithCredential(<yourCredential>) once, the connection chosen for this call.
```

### Elsewhere

```text wrap
A billed send's record would be written somewhere else than the operation's own transaction is (…): the record goes where the operation's data is, so nothing is sent. Fix: name the app's host, database, role and search path in its connection string, not a physical connection initializer or a list of hosts, so a connection made from it reaches what the operation's does.
```

### Endpoint moved

```text wrap
…'s token endpoint is registered at …, and its client would send to …: a configuration of its named client after AddLeveeClientCredentials moved it, and the client's secret would go there. Fix: set the token endpoint once, in the settings the ClientCredentials are made from, and configure no base address of its client.
```

### Key header set by hand

```text wrap
… … sends its key in …, and was sent with that header set by WithHeader: a key has one value, the one it's held to. Fix: send the key WithIdempotencyKey(...) alone.
```

### Key missing

```text wrap
… … is held to its key, and was sent with none: every send of it (a retry, a job's, a run after a crash) would be a new act at the vendor. Fix: send it WithIdempotencyKey(sendId), the send id taken from what the operation was asked (its job's input), the same on every run.
```

### Key unexpected

```text wrap
… … acts …, and was sent with an idempotency key, which it has no header for. Fix: if the vendor holds it to the key, declare it [ProviderAction(..., Acts.ByKey)]; otherwise send no key.
```

### No unit

```text wrap
… … is billed, and was sent from …'s handler, which runs in no unit of work Levee records beside (a subscription's). Fix: send it from an operation's handler: a subscription reads, and a lookup it needs is an operation it sends.
```

### Primary propagates

```text wrap
…'s primary handler is an HttpClientHandler, which writes the current trace and its baggage (a caller's among them) into every request to the vendor, by .NET's propagator for the whole process, and can't be told not to for one client. Fix: configure it as a SocketsHttpHandler, ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { <YourSettings> }): a client certificate goes in its SslOptions, a proxy in its Proxy.
```

### Read outside operation

```text wrap
IBilledSends is read outside any operation (its handler or an admission's check), where no scope holds what it reads. Fix: read it in an operation's handler, or an IAdmission of it: a tenant's reads its own sends, a platform operation's every scope's.
```

### Resource moved

```text wrap
… … would carry its client-credentials token to …, and … is registered at …: a configuration of its named client after AddLeveeProvider moved it, and the token would go there. Fix: set the provider's base address once, where AddLeveeProvider is, and configure no base address of its client after.
```

### Send id header set by hand

```text wrap
… … sends its send id in …, and was sent with that header set by WithHeader: the id is the one its record is kept under. Fix: take the WithHeader off; Levee sends the id.
```

### Token changed

```text wrap
… …'s client-credentials token was changed or added to by a handler of the provider's before it was sent: the token is Levee's. Fix: take the authentication handler off the provider's registration; AddLeveeClientCredentials sends its token.
```

### Unacknowledged

```text wrap
… …'s record, send …, wasn't acknowledged by the database, so it isn't sent: something between Levee and its writer answered for it. Fix: let nothing intercept Levee's billed-send writer (levee_billed_send_begin), and run Levee's schema and grants as released.
```
