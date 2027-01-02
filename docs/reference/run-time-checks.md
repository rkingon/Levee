# Run-time checks

<!-- generated from each RunTimeCheck in Levee's packages by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What Levee refuses as an app runs, where no check at start could see it (a call's argument, what an operation did), each
with what's wrong, then `Fix:` and the shape to write. "…" is what the check names from the app it found.

## Admin

### Not admin

```text wrap
… asked for staff's administration of …, and only Levee's own admin operations reach it: …. Fix: send Levee's admin operation (…) from staff's connection; an app's operation reads its own scope's rows through its own ports.
```

### Outside handler

```text wrap
Staff's administration of … was asked for outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to the platform. Fix: send Levee's admin operation for it (…); it's answered from its own handler.
```

### Unanswered

```text wrap
… reads …, and this Host doesn't register …. Fix: … where the Host composes, so staff's operation is answered here.
```

## Aggregates

### Conflicts repeatable

```text wrap
… declares Idempotency.Conflicts, a repeat refused, but it creates … keyed by context.NewId(), a new id each call, and nothing it adds is unique on its own, so a repeat makes a second one. Fix: take the id from the input, so the caller picks it and a repeat is refused by the key (Guid Id in the operation, the conventional create); or declare what's unique in the model (HasIndex(x => new { x.<YourTenant>, x.<YourNaturalKey> }).IsUnique()), unfiltered and over no column holding a made id; or declare Idempotency.Idempotent where a repeat is harmless.
```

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

### Name with colon

```text wrap
The inputs name … holds a colon, which ends a name in their fingerprint. Fix: name them in letters, digits, dots or underscores.
```

### Not a member

```text wrap
… names something other than members of its parameter. Fix: x => x.<YourMember>, or x => new { x.<YourMember>, x.<YourOtherMember> }.
```

### Parts unloaded

```text wrap
…'s … weren't loaded whole as its inputs … were fingerprinted, so the fingerprint isn't of what the value is computed from. Fix: load the … through its repository, its child rows with it, as the store holds them.
```

### Read hold unwritable

```text wrap
… is held to the … it read, which this scope may read but not write (…'s update policy is narrower than its select policy: shared across scopes, a parent's rows). Its commit takes the root for share, which Postgres holds to the update policy, so the hold would never be taken and every call would fail. Fix: hold the derived write from an operation that may write …, a platform operation (Platform = true on its [Operation]); or derive it from a root of the caller's own scope.
```

### Unknown

```text wrap
… names no inputs … (its model names …). Fix: e.HasInputs("…", x => new { x.<YourMember> }) on … in the model, or name one it has.
```

### Untracked

```text wrap
The … whose inputs are fingerprinted isn't tracked, so the version it was read at isn't known. Fix: load it with tracking, through its repository.
```

## Connections

### Handed after its call

```text wrap
A … handed from … was read after its call ended (its use returned, or its long step ended): what's handed lives only while it's used. Fix: use it inside the call it's handed to, and keep nothing of it.
```

### Handed another connection

```text wrap
… asked for the credential of … … while it holds the socket of … …: a held socket's adapter is handed its own connection's alone. Fix: hand it the connection it holds, handover.OpenAsync(this, socket.Connection, (<YourRoot> r) => r.<YourColumn>, ...).
```

### Handed before saved

```text wrap
… was handed a … that hasn't been saved, so it names no row and may never commit. Fix: hand it from a job the operation that sets it enqueues (jobs.EnqueueAsync(new <YourFirstUse>(connection.Id), null, ct)), which loads the connection once it has committed.
```

### Handed column not sealed

```text wrap
A …'s credential was asked for by …, which isn't a property of … keeping a Sealed<…>. Fix: name the property itself, (<YourRoot> r) => r.<YourColumn>.
```

### Handed from no row

```text wrap
… was handed a … read from no row (a query that selected the column alone), so what it is can't be told. Fix: load the entity that keeps it (await connections.FindAsync(id, ct)) and hand its credential.
```

### Handed held to an endpoint

```text wrap
… was handed …'s credential, which is held to the tenant's endpoint on its row, and only a provider's send to that endpoint holds it there. Fix: send it with the provider, ProviderCredential.Bearer(connection.<YourColumn>, c => c.<YourMember>), to the endpoint.
```

### Handed member unselected

```text wrap
… read … of a handed …, which it didn't select, so it wasn't judged before it was handed. Fix: select it with the others, [c => c.…], in the handover's call.
```

### Handed nothing selected

```text wrap
… was handed a sealed … with no member selected, so nothing of it is judged before it's handed. Fix: select what it uses, [c => c.<YourMember>], each one of …'s positional parameters.
```

### Handed outside a long step

```text wrap
… asked for a …'s credential by its key outside a long step that's running (an operation's call, detached work, or a step that has ended or was cancelled). Fix: call its port from a process's long step, and hand it within that call: handover.OpenAsync(this, <yourConnectionId>, (<YourRoot> r) => r.<YourColumn>, [c => c.<YourMember>], (credential, ct) => <YourUse>(credential, ct), ct); in an External operation's handler, pass the connection's Sealed<TCredential> down the port instead.
```

### Handed outside external

```text wrap
… was handed …'s credential in …, which isn't External, and a credential handed to an adapter goes outside the platform. Fix: declare … Effects = Effects.External, Idempotency = Idempotency.Idempotent; or hand it in a process's long step.
```

### Handed outside its operation

```text wrap
… was handed …'s credential outside the operation that loaded it (kept past its operation, carried into another, or handed from a check). Fix: load the connection in the External operation whose handler calls …'s port, and pass its credential down within that handler; in a process's long step, hand it by its row's key: handover.OpenAsync(this, <yourConnectionId>, (<YourRoot> r) => r.<YourColumn>, [c => c.<YourMember>], (credential, ct) => <YourUse>(credential, ct), ct).
```

### Handed root unmapped

```text wrap
A …'s credential was asked for by its key, but … doesn't map … to one table of its own with … a column of it. Fix: map … in …, its own table, keyed by the Guid its credential is sealed to, … a column of that table.
```

### Handed table unisolated

```text wrap
A …'s credential was asked for by its key, but its table … isn't held by one of Levee's isolations (…), so the caller's read may find another's row. Fix: isolate it in its migration with Levee's own (EnableScopeIsolation, ShareAcrossScopes or EnablePlatformOnly), and no policy of the app's beside it.
```

### Handed to an unmarked adapter

```text wrap
… was handed a sealed …, but isn't an adapter marked for it, so nothing says it's trusted with what it opens to. Fix: [Adapter(TakesCredentials = true)] on …, in the Adapter project, implementing the port its caller calls.
```

### Handed to another step

```text wrap
… asked for a …'s credential in long step …, whose adapter is another (…): a credential is handed only to the adapter resolved for its step. Fix: hand it in that adapter's own call, handover.OpenAsync(this, ...), from the port the step calls.
```

### Handed where it was sealed

```text wrap
… was handed …'s credential in the operation that sealed it, which may still roll back. Fix: hand it from a job the operation enqueues (jobs.EnqueueAsync(new <YourFirstUse>(connection.Id), null, ct)), which loads the connection once it has committed.
```

### Handed with no key ring

```text wrap
… was handed …'s sealed credential, but no Data Protection key ring is registered to open it. Fix: register the key ring every node shares, persisted and protected at rest: services.AddDataProtection().SetApplicationName("<your-app>").PersistKeysTo...(...).
```

### Opened by another holder

```text wrap
… would open …'s credential, and …: a holder's credential opens for its own holder's calls alone, and a call reaching every holder lists, rotates and disconnects credentials without opening one. Fix: send it from an operation its holder calls (an IHeldPrincipal), or the platform's own Internal = true operation whose input names the holder (IHeldOperation.HolderKey), never one declaring Holders = Holders.Any. A holder's OAuth grant is begun and finished by its holder's own call too, or, for a holder with no browser, by a person consenting for it: begin and finish both [Operation("<your-name>", "<your-access>", Holders = Holders.Consent)] on an IHeldOperation input.
```

### Sealed credential moved

```text wrap
….… was set to a sealed … loaded from another row or column, and ciphertext is bound to the row and column it was sealed for. Fix: a credential belongs to one connection; set the other from the credential itself, Sealed.Of(credential), from an operation whose input carries it [property: Secret].
```

### Sealed credential stored unsealed

```text wrap
A … not yet sealed reached the database: the unit of work seals it as it saves the entity holding it. Fix: set it on an entity (connection.Rotate(credential), with Sealed.Of(credential) inside it) and let the unit of work save it; never write it with SQL or a context outside the operation's unit of work.
```

### Sealed from no row

```text wrap
….… was set to a sealed … read from no row (a query that selected the column alone), which can't be told from ciphertext copied from anywhere. Fix: set it from the credential itself, Sealed.Of(credential), or leave the value the entity loaded with.
```

### Sealed of an unprinted record

```text wrap
A … was sealed, but it isn't a [Credential] record whose printing Levee's generator wrote, so its secrets may print. Fix: [Credential] public sealed partial record …(string <YourAccount>, [property: Secret] string <YourKey>), in a project with its role.
```

### Sealed outside a unit

```text wrap
….…, a sealed credential, was saved outside an operation's unit of work, where nothing seals it. Fix: change it in an operation's handler, which the dispatcher commits.
```

### Sealed selection not a member

```text wrap
A sealed …'s credential was made from …, which isn't one of its record's members: what's sent is read from the sealed record by member, never computed. Fix: name the member itself, ProviderCredential.Bearer(connection.Key, c => c.<YourMember>), one of …'s positional parameters.
```

### Sealed sent before saved

```text wrap
… … was sent with a … that hasn't been saved, so it names no row and may never commit. Fix: send it from a job the operation that sets it enqueues (jobs.EnqueueAsync(new <YourFirstSend>(connection.Id), null, ct)), which loads the connection once it has committed.
```

### Sealed sent from no row

```text wrap
… … was sent with a … read from no row (a query that selected the column alone), so what it is can't be told. Fix: load the entity that keeps it (await connections.FindAsync(id, ct)) and send its credential.
```

### Sealed sent off its origin

```text wrap
… … was sent with …'s sealed credential to …, not the https address … was registered with. Fix: register the provider's base address as https where it's registered (AddLeveeProvider), and configure its named client nowhere else.
```

### Sealed sent outside its operation

```text wrap
… … was sent with …'s credential outside the operation that loaded it (kept past its operation, carried into another, or sent from a check). Fix: load the connection in the operation that sends, and pass its credential down the port within that operation's handler.
```

### Sealed sent where it was sealed

```text wrap
… … was sent with …'s credential in the operation that sealed it, which may still roll back. Fix: send it from a job the operation enqueues (jobs.EnqueueAsync(new <YourFirstSend>(connection.Id), null, ct)), which loads the connection once it has committed.
```

### Sealed sent with no key ring

```text wrap
… … was sent with …'s sealed credential, but no Data Protection key ring is registered to open it. Fix: register the key ring every node shares, persisted and protected at rest: services.AddDataProtection().SetApplicationName("<your-app>").PersistKeysTo...(...).
```

### Sealed table unresolved

```text wrap
… keeps sealed credentials, but its table … isn't found where the transaction resolves names. Fix: create it in the migration that maps …, in a schema the app's role's search path reaches, or map it with its schema (ToTable("<your_table>", "<your_schema>")).
```

### Sealed with no key ring

```text wrap
….…, a sealed credential, was saved with no Data Protection key ring registered. Fix: register the key ring every node shares, persisted and protected at rest: services.AddDataProtection().SetApplicationName("<your-app>").PersistKeysTo...(...).
```

## Inbound

### Admin uninstalled

```text wrap
… administers vendors' deliveries, and the installed inbound module is from before 0.18.0, which has no staff functions. Fix: as the owner, run LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs, then the grants, before the Hosts start.
```

### Aged unchilded

```text wrap
The inbound source … is polled by age (InboundCadence.ByAge), but … isn't polled per child with an age: nothing says how old its connection is. Fix: o.PolledPer<…, <YourItem>>(i => i.<YourRootKey>, i => i.<YourVendorId>, where: i => !i.<YourSettled>, age: i => i.<YourSentAt>); or poll it every so often, o.PolledBy<YourPoll>(<YourInterval>).
```

### Child not a property

```text wrap
The inbound source …'s PolledPer names …, which isn't one of …'s own properties: Levee reads a child's root key, name and age from its row's columns. Fix: name each property itself, o.PolledPer<YourRoot, …>(c => c.<YourRootKey>, c => c.<YourVendorName>).
```

### Child of no root

```text wrap
The inbound source … polls … per child of …, which isn't one of its roots: a child is polled as its root's connection. Fix: connect from … beside PolledPer, o.PollFrom<…>("<your-root>", where: r => r.<YourEnabled>), or name the root it's under, o.PolledPer<YourRoot, …>(c => c.<YourRootKey>, c => c.<YourVendorName>).
```

### Child twice

```text wrap
The inbound source … names …'s children twice: each root is polled per one kind of child. Fix: one o.PolledPer<…, <YourChild>>(c => c.<YourRootKey>, c => c.<YourVendorName>, where: c => c.<YourEnabled>) per root.
```

### Child unpolled

```text wrap
The inbound source … names … as children to poll, but no poll: nothing would read them. Fix: o.PolledBy<YourPoll>(<YourInterval>) beside PolledPer, <YourPoll> an IInboundPoll<TRecord> of the source's record.
```

### Connect twice

```text wrap
The inbound source … names its connection twice (Connect beside a root, or one root type twice): a delivery would be read as two connections. Fix: ConnectFrom alone, for a webhook key the connection's root keeps sealed, with PolledBy beside it to poll it too; PollFrom alone, for a vendor with no webhook; Connect alone, for one the app's settings hold; each root type once.
```

### Decision unreadable

```text wrap
Step …'s decision … isn't one a delivery can record and read back: …. Fix: decide on a record of the contract language.
```

### Deliveries uncomposed

```text wrap
A vendor's deliveries were …, and the app doesn't compose Levee's inbound module, so there are none to reach. Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include="Levee.Inbound" />, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.
```

### Filter streams

```text wrap
…'s filter opened …, a stream: a filter decides on reads that answer once, before its delivery is kept, so the delivery is kept. Fix: read once in the filter, await arrival.ReadAsync(new <YourLookup>(<YourArguments>), ct); open the stream from a handler the source's DeliverAsync sends once it's kept.
```

### Filter unwebhooked

```text wrap
The inbound source … filters what it keeps (… is an IInboundFilter), but takes no webhook: a filter runs only on a webhook's verified delivery, never on a poll's or a socket's. Fix: drop IInboundFilter from …, and leave out what isn't the app's where its poll reads; or connect it from its root's webhook key, o.ConnectFrom<YourRoot, YourWebhookKey>([r => r.<YourKeySlot>], k => k.<YourSecret>).
```

### Filter writes

```text wrap
…'s filter sent …, which writes: a filter decides before its delivery is kept, so what it runs only reads, and the delivery is kept. Fix: read in the filter, await arrival.ReadAsync(new <YourLookup>(<YourArguments>), ct), and write from the source's DeliverAsync once it's kept, await send.WriteAsync("<your-step>", <yourWrite>, ct).
```

### Handed from tenant

```text wrap
A vendor's delivery bound to a tenant's scope, a partition or a parent was handed to …: only a delivery bound to the platform is handed a partition, since any other's binding already holds where it writes. Fix: send its operations where its binding holds them, each naming its scope in its input; hand a delivery off only from a connection bound to the platform.
```

### Handed mid send

```text wrap
A vendor's delivery's hook handed it to a partition while it sent …: what a send opens (a stream) would go on where it was opened, on either side of the handoff. Fix: await each send and the handoff in turn: await send.HandToAsync(<yourPartition>, ct), then the sends that write there.
```

### Held by body

```text wrap
The inbound source … is held open, but tells deliveries apart by their body's hash (IdentifyByBody): a socket's envelope is named by the vendor's id for it, so the one it sends again after a holder ends is the same delivery. Fix: drop IdentifyByBody, and name each envelope by the vendor's id in socket.AcceptAsync.
```

### Held by unmarked

```text wrap
The inbound source … is held by …, which isn't an interface marked [Port(RunsLong = true)] (and not Many): its adapter holds the vendor's socket for minutes outside any transaction, as a long step, bound by the generated composition. Fix: [Port(RunsLong = true)] public interface <YourSocketPort> : IInboundSocket; in Application, implemented by its adapter, and o.HeldBy<YourSocketPort>(<YourTerm>, "<your-socket-queue>").
```

### Held from settings

```text wrap
The inbound source … is held open (HeldBy), but connects with Connect: a connection the app's settings hold has no row Levee claims, binds and fences its holder by. Fix: connect from the connection's root, o.HoldFrom<YourRoot>(where: r => r.<YourEnabled>) beside HeldBy.
```

### Held from several

```text wrap
The inbound source … is held open (HeldBy), but connects from several roots (…): its socket's adapter opens one root's credential. Fix: hold it from one root, o.HoldFrom<YourRoot>(where: r => r.<YourEnabled>), and register a source of its own for another.
```

### Held out of bounds

```text wrap
The inbound source …'s held socket is out of bounds: its term from a minute to a day, and its holders on a queue named and apart from the source's Queue (…), since each holder takes a worker for its term. Fix: o.HeldBy<…>(TimeSpan.FromHours(1), "<your-socket-queue>"), that queue worked with a worker for each connection a node may hold.
```

### Held queue shared

```text wrap
The inbound sources … and … share a queue between one's socket holders and the other's deliveries: each holder takes a worker for its term, so the deliveries and their supervisor would wait behind it. Fix: give the holders a queue of their own, o.HeldBy<YourSocketPort>(<YourTerm>, "<your-socket-queue>"), apart from every source's Queue.
```

### Held under parent

```text wrap
The inbound source … holds its connections open from …, whose table is isolated under a parent: its holder's credential is read as the connection, and a parent's level reads only in a transaction that can't hold the holder's claim. Fix: hold it from a scope's, a partition's or the platform's root, o.HoldFrom<YourRoot>(where: r => r.<YourEnabled>), its table isolated by EnableScopeIsolation, EnableScopePartitionIsolation or ShareAcrossScopes.
```

### Holder unbound

```text wrap
The inbound source …'s connection makes its caller a … holding …, and binds its deliveries to …: a delivery runs as the holder its root's row is held by, and as none where there's none. Fix: connect a holder's deliveries from its own row, o.ConnectFrom<YourRoot, YourKey>([r => r.<YourKeyA>, r => r.<YourKeyB>], k => k.<YourSecret>) on a table held by migrationBuilder.EnableScopeHolderIsolation, whose rows Levee binds to their holder; a Connect from settings makes a caller that holds none.
```

### Kept unrooted

```text wrap
The inbound source … kept a delivery for a root none of its roots here (…) is: this Host's configuration hasn't it yet, or it was removed. It's tried again, its attempts counting, so a Host that has the root processes it. Fix: run every Host with the source's same roots; a delivery whose attempts this spends is replayed once they do.
```

### Key unreachable

```text wrap
The inbound source …'s connection … couldn't open its webhook key: the key ring couldn't reach its key (its store, or what protects it, didn't answer). The vendor is answered 503, so it tries again. Fix: keep the ring's key store and its protection (the KMS key, Key Vault) reachable from every node that accepts deliveries.
```

### No connect

```text wrap
The inbound source … has no Connect: nothing reads the connection a delivery names. Fix: o.ConnectFrom<YourRoot, YourWebhookKey>([r => r.<YourKeySlot>], k => k.<YourSecret>), for a webhook key the connection's root keeps sealed; or o.Connect = (services, connection, ct) => ..., for one the app's settings hold; or o.PollFrom<YourRoot>(where: r => r.<YourEnabled>) with o.PolledBy<YourPoll>(<YourInterval>), for a vendor with no webhook.
```

### No connection

```text wrap
No connection … of … has the keys its webhook is verified with. Fix: replay to a connection the database holds: dotnet levee dev inbound <your-route-with-its-connection> --file <your-payload.json>.
```

### No connection

```text wrap
The webhook … for … names no {connection}: a delivery is verified and kept as the connection its route names. Fix: name it in the route, /webhooks/<vendor>/{connection}.
```

### Not a webhook

```text wrap
… is mapped as a webhook, but its source takes none: it polls a vendor with no webhook (PollFrom), or verifies nothing. Fix: drop o.Webhook<…>("<your-path>") from AddLeveeHost, since its connections are polled; or connect it from its root's webhook key, o.ConnectFrom<YourRoot, YourWebhookKey>(...).
```

### Not registered

```text wrap
… is mapped as a webhook but isn't registered. Fix: AddLeveeInbound<…, TRecord>(name, o => o.Connect = ...) where the app composes.
```

### Out of bounds

```text wrap
The inbound source …'s options are out of bounds: MaxAttempts and MaxBytes are 1 or more, Retain and ReplayFor longer than zero, Queue named, a poll every second or longer, and FilterTimeout from a millisecond to 5 seconds. Fix: set each within them, or leave it at its default.
```

### Outside handler

```text wrap
A vendor's deliveries were … outside an operation's handler (an access policy, an admission, a task left running), where no transaction or scope holds what's reached. Fix: take IInboundDeliveries in the handler of the operation that reads or replays them.
```

### Parent unheld

```text wrap
The inbound source …'s connection is bound under the parent …, but its caller, a …, isn't held to that parent: its writes would run where nothing holds them. Fix: make the connection's caller an IParentScopedPrincipal whose ParentKey is the binding's parent.
```

### Platform not system

```text wrap
The inbound source …'s connection is bound to the platform, but its caller, a …, isn't the system: a vendor account the platform holds acts for no tenant or member. Fix: make the connection's caller a SystemPrincipal named for the vendor's account (new SystemPrincipal("<vendor account>")), where the app composes.
```

### Poll by body

```text wrap
The inbound source … is polled, but tells deliveries apart by their body's hash (IdentifyByBody): a polled event re-encoded wouldn't be the webhook's delivery it is. Fix: name each event by the vendor's id, in EventId and in each InboundPolled, and drop IdentifyByBody; or poll a source that names its events.
```

### Poll from settings

```text wrap
The inbound source … is polled, but connects with Connect: a connection the app's settings hold has no row Levee enumerates, binds and keeps a cursor for. Fix: connect from the connection's root, o.ConnectFrom<YourRoot, YourWebhookKey>(...) beside PolledBy, or o.PollFrom<YourRoot>(where: ...) for a vendor with no webhook.
```

### Poll of another

```text wrap
The inbound source … is polled by …, which isn't an IInboundPoll<…>: what it reads wouldn't be the source's record. Fix: implement IInboundPoll<…> in …, its PollAsync answering an InboundPage<…>.
```

### Poll writes

```text wrap
… was sent from a vendor's poll, but it writes: a poll reads the vendor, and what it finds is kept and then processed. Fix: send a read from PollAsync with poll.ReadAsync(...), and the write from the source's DeliverAsync with WriteAsync(step, ...).
```

### Polled by nothing

```text wrap
The inbound source … polls or holds from …, but names no poll and no socket: nothing would read its connections. Fix: o.PolledBy<YourPoll>(<YourInterval>) beside PollFrom, <YourPoll> an IInboundPoll<TRecord> of the source's record; or o.HeldBy<YourSocketPort>(<YourTerm>, "<your-socket-queue>") beside HoldFrom, for a vendor that pushes over a socket.
```

### Read writes

```text wrap
… was sent as a delivery's read, but it writes: a write sent so would run again on every attempt. Fix: send it with WriteAsync(step, ...), as a named step.
```

### Replay from read

```text wrap
… replays a vendor's delivery, but declares no write: a replay queues the delivery's processing again. Fix: declare the operation a write (Effects = Effects.Write, Idempotency = Idempotency.Idempotent), and replay from its handler.
```

### Root account not a property

```text wrap
The inbound source …'s ConnectFrom reads the vendor's account as …, which isn't one of …'s own properties: it's read from the row's column, as the database holds it. Fix: name the property itself, account: r => r.<YourVendorAccount>.
```

### Root key not a slot

```text wrap
The inbound source …'s ConnectFrom names … as a webhook key, which isn't one of …'s own Sealed<…> properties, each once: Levee opens the keys from the row's own columns, never a value computed from them. Fix: name each property itself, [r => r.<YourKeySlot>, r => r.<YourOtherKeySlot>].
```

### Root named twice

```text wrap
The inbound source … names two of its roots alike, or one blank (…): a poll, a hook and a webhook's route would read one as the other. Fix: give each root a name of its own, o.PollFrom<YourRoot>("<your-root>", where: r => r.<YourEnabled>).
```

### Root secret not a member

```text wrap
The inbound source …'s ConnectFrom reads its key as …, which isn't one of …'s members: the key is read from the opened record by name, never computed. Fix: name the member itself, k => k.<YourSecret>, one of …'s positional parameters.
```

### Root secret not secret

```text wrap
The inbound source …'s ConnectFrom reads its key from ….…, which isn't [Secret]: what verifies a vendor's deliveries is never printed, answered or audited. Fix: mark it, [property: Secret] string …, in …, the webhook key's own [Credential] record.
```

### Root unknown

```text wrap
The webhook … for … names the root …, which isn't one its source takes webhooks for (…). Fix: name a root the source connects from with a key, o.ConnectFrom<YourRoot, YourWebhookKey>("…", [r => r.<YourKeySlot>], k => k.<YourSecret>), or map the route to one of ….
```

### Root unnamed

```text wrap
The inbound source … connects from several roots (…), and … isn't named: a poll, a hook and a webhook's route say which root a connection is by its name. Fix: name each root, o.ConnectFrom<YourRoot, YourWebhookKey>("<your-root>", [r => r.<YourKeySlot>], k => k.<YourSecret>) or o.PollFrom<YourRoot>("<your-root>", where: r => r.<YourEnabled>).
```

### Root unnamed

```text wrap
The webhook … for … names no root, and its source takes webhooks for several (…): a connection's Guid may be a row of more than one. Fix: map one route per root, builder.AddLeveeHost(o => o.Webhook<…>("/webhooks/<vendor>/<your-root>/{connection}", "<your-root>")), keeping an existing route as it was for the root it served.
```

### Root unstored

```text wrap
The inbound source … connects from …, but no store of Levee's reads it here. Fix: AddLeveePostgres<YourDbContext>() in every Host that accepts or processes its deliveries, its context mapping ….
```

### Sent as another

```text wrap
…, run for a vendor's delivery, sent … as a …, not as the delivery's caller: it would run outside the delivery's binding and attempt, and again if the delivery does. Fix: send it as the delivery's caller, from the hook with InboundSender.WriteAsync(step, ...) or ReadAsync(...), from a poll with InboundPoll.ReadAsync(...), from a handler, a stream, or a job or process the delivery enqueued or started with its context.Principal; or keep the write in its handler's own transaction.
```

### Twice

```text wrap
The inbound source … (…) is registered twice, by name or by type: a delivery would be kept under one and processed by the other. Fix: register each source once, under a name of its own.
```

### Unsealed

```text wrap
The inbound source … has nothing to seal a delivery with: Levee's jobs aren't composed here, or have no args protector. Fix: call AddLeveeOxbow(...).AddLeveeJobs().AddArgsEncryption(...) (Oxbow.DataProtection, which Levee.Inbound brings), over a key ring every node shares, in every Host that accepts or processes deliveries.
```

### Unsigned

```text wrap
…'s verifier accepts none of the schemes dotnet levee dev inbound signs with (…); a vendor that signs with a private key (Ed25519) can't be signed for, its connection holding only the public key. Fix: replay a delivery the vendor signed, its headers as it sent them: dotnet levee dev inbound <your-route> --file <your-payload.json> --header "<Your-Signature-Header>: <its-value>".
```

### Webhook uncomposed

```text wrap
… is mapped as a webhook, and the app doesn't compose Levee's inbound module, so nothing would keep its deliveries. Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include="Levee.Inbound" />, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.
```

### Webhook unverified

```text wrap
The inbound source … takes webhooks, but … is an IInboundHook<…>, not an IInboundSource<…>: nothing would verify or name a delivery. Fix: implement IInboundSource<…> in … (EventId, Verify and DeliverAsync); or, for a vendor with no webhook, o.PollFrom<YourRoot>(where: r => r.<YourEnabled>) with o.PolledBy<YourPoll>(<YourInterval>) in place of Connect or ConnectFrom.
```

### Write is read

```text wrap
Step … sends … as a write, but it only reads. Fix: ReadAsync for a read, or DecideAsync(step, ...) for one whose answer decides what follows.
```

## Jobs

### Admin ungranted

```text wrap
… administers Oxbow's queue, and the installation has no staff functions for it yet: its grants are from before 0.18.0. Fix: as the owner, run what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.
```

### At parent level

```text wrap
… is done once, and was done from …, which runs at its caller's parent's level: a marker is kept under a partition's scope, and this has none. Fix: do it from the partition's write the route hands the work to.
```

### Cancel ungranted

```text wrap
… cancels job …, and the app's role can't call …: the installation's grants don't include it. Fix: as the owner, run what dotnet levee db grants <app_role> --jobs-role <jobs_role> prints.
```

### Cancelled without write

```text wrap
… cancels job … and declares no write, and a cancel commits with the write that makes the job pointless. Fix: cancel it from an operation that declares Effects.Write.
```

### Discard null

```text wrap
….Discarded answered null, and a job's end is sent as the … it makes. Fix: make one from the input and the end's codes.
```

### Discard secret unsealed

```text wrap
…'s discard … carries …, a secret, and a job's end keeps its discard's input until it's sent, but jobs don't seal. Fix: pass a reference to it, or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Discard sends write

```text wrap
… is a job's discard, and sent …, a write: what a discard does is its own unit's, so its record covers all of it. Fix: write it in …'s handler, through its ports.
```

### Discard under parent

```text wrap
… declares a discard (…), and it's enqueued by a client a member consented to at a parent: the discard runs later from the job's end, which keeps nothing to hold it to that parent. Fix: enqueue it from a client consented in the partition, or from the member's own session; work through the parent's client enqueues only operations that declare no discard.
```

### Discard unwritable

```text wrap
…, a job's discard, isn't one the contract wire writes, so it can't be recorded to send. Fix: give it the contract language's members only (LEVEE104).
```

### Enqueued without write

```text wrap
… enqueues … and declares no write, and a job is queued with the write it follows, committed with it or not at all. Fix: enqueue it from the handler of an operation that declares Effects.Write.
```

### Forged enqueuer

```text wrap
Job … runs as …, but was enqueued by …, so it isn't run. Fix: enqueue through IJobs, which stores who enqueues as the transaction's unit of work runs; a job's row is never written by hand.
```

### Forged target

```text wrap
Process … runs in …, but its row says it was started in …, so it isn't run. Fix: start it through IJobs.StartAsync, which keeps where it was started as its row is inserted; a job's row is never written by hand.
```

### From discard

```text wrap
IExternalEffects.OnceAsync(…) was called from a job's discard (…): a discard records what became of its job, and what it does is its own unit's. Fix: do nothing outside the platform from a discard; what must be done is a job of its own the discard's handler enqueues.
```

### From filter

```text wrap
…'s filter …: a filter decides before its delivery is kept, and a job would run for a delivery it may decline, so the delivery is kept. Fix: only read in the filter, await arrival.ReadAsync(new <YourLookup>(<YourArguments>), ct); enqueue from a write the source's DeliverAsync sends once it's kept.
```

### Guest unrestored

```text wrap
A guest (IGuestPrincipal) … it, and the app's IJobPrincipals restored it as …, which isn't held to the guest's own partition, so it isn't run. Fix: in the app's IJobPrincipals, hand back the job itself when job.Guest is set, job.Guest ? job : <YourOtherRestore>, so its run stays in the guest's partition.
```

### Holder unrestored

```text wrap
It was … holding … (IHeldPrincipal), and the app's IJobPrincipals restored it as …, holding …, so it isn't run: it would read another holder's rows, or not its own. Fix: in the app's IJobPrincipals, hand back a principal holding exactly job.Holder (the job itself, or <YourAgentPrincipal> with Holder = job.Holder), and one holding none where job.Holder is blank.
```

### Inserted without write

```text wrap
… inserts a job through Oxbow's client and declares no write, and a job is queued with the write it follows, committed with it or not at all. Fix: enqueue it through IJobs from the handler of an operation that declares Effects.Write.
```

### Long step handed

```text wrap
Long step …'s result carries the … of a credential handed in it, and what a long step answers is kept for every later run. Fix: use the credential inside the handover's call, and answer what it did (an id, an outcome), never a value it was handed.
```

### Long step in call

```text wrap
Long step …, calling …, was started where an operation's call runs (its handler, a check, or a task one left running), whose transaction and connection it would hold for the whole run. Fix: call context.LongStepAsync from the process's own RunAsync, never from what it sends.
```

### Long step many

```text wrap
Long step … calls …, a set of adapters (Many), and a long step's adapter is one, resolved for it alone. Fix: a port of its own for each adapter a long step runs, [Port(RunsLong = true)] without Many.
```

### Long step repository

```text wrap
Long step … calls …, a repository, whose aggregates are loaded and saved in an operation's unit of work, never outside one. Fix: read or change them in an operation's handler, which a step sends (context.StepAsync).
```

### Long step secret

```text wrap
Long step …'s result … is a secret, and what a long step answers is kept for every later run, sealed or not, beside the adapter a credential is opened into. Fix: answer a reference to it (its row's id), never the value.
```

### Long step unmarked

```text wrap
Long step … calls …, which isn't a port marked to run long, so it's resolved and run outside the unit of work its adapter expects. Fix: mark it [Port(RunsLong = true)] if its calls run for minutes outside the platform; otherwise call it from an operation's handler, which a step sends (context.StepAsync).
```

### Member unrestored

```text wrap
A member (IMemberPrincipal) … it, and the app's IJobPrincipals restored them as …, which no membership holds, so it isn't run. Fix: in the app's IJobPrincipals, restore one whose job.Member is set as its member principal, job.Member ? new <YourMember>(job.Subject) : <YourOtherRestore>, so its run is held to their membership as it is now.
```

### No process

```text wrap
No IProcess<…> is registered to run what this starts. Fix: implement it in Application, where the generated registration finds it.
```

### No unit

```text wrap
… did something once from where no unit of work keeps its marker beside it (a subscription's). Fix: do it from an operation's handler, declared Effects.External.
```

### Not from handler

```text wrap
… only from an operation's handler, as it runs, in its transaction: …. Fix: call it from the handler, awaited before it returns.
```

### Not repeatable

```text wrap
… can't run as a job: jobs run at least once, and it declares that repeating it isn't safe (Idempotency.None). Fix: declare what a repeat does, Idempotent (it leaves the same state) or Conflicts (it's refused), as LEVEE105 says.
```

### Outside external

```text wrap
IExternalEffects.OnceAsync(…) …: an effect outside the platform is declared in the catalog. Fix: call it from the handler of an operation declared [Operation(..., Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)].
```

### Page stuck

```text wrap
Page … of … answered not done, with the cursor it was sent as its next: the walk would read the same page forever. Fix: answer the cursor past the page's last root as Next, and Done once a page reads fewer roots than it asks for.
```

### Parent incomplete

```text wrap
Job … was queued under a member's consent at a parent, and its row doesn't hold all of it (the parent, the client, the words, a member's, who enqueued it), so it isn't run. Fix: nothing to fix in the app: such a job is only ever enqueued whole by Levee; a row changed by hand is cancelled.
```

### Parent unrestored

```text wrap
A job … under a member's consent at … was restored as …, held to …. Fix: in the app's IJobPrincipals, hand back the member's own principal (job.Subject, an IMemberPrincipal): Levee holds the run to the parent the job was queued under.
```

### Process deadline

```text wrap
A process of … is started with a deadline, and a process's steps are operations of their own, each committed as it runs, so no one time holds them all. Fix: give the deadline to the job whose operation makes the vendor's send (IJobs.EnqueueAsync(<yourOperation>, new JobOptions { Deadline = <yourDeadline> }, ct)), or check the time in a step.
```

### Process from every holder

```text wrap
… starts the process …, and reaches every holder's rows (Holders = Holders.Any): a process is held step by step to the scope and the holder it's started in, and one reaching every holder has none. Fix: start it from an operation holding one holder or none (Holders.Own, the default), or enqueue each holder's work as a job of its own (IJobs.EnqueueAsync) for an operation naming it.
```

### Secret input

```text wrap
… can't run as a job: its input … is a secret, and job inputs are stored. Fix: pass a reference to it, or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Secret process input

```text wrap
… can't start a process: its input … is a secret, and a process's input is stored. Fix: pass a reference to it, or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Secret under parent

```text wrap
… carries a secret (…), and it's enqueued by a client a member consented to at a parent, whose jobs are never sealed. Fix: enqueue it from a client consented in the partition, or from the member's own session.
```

### Settled outside platform

```text wrap
IExternalEffects.… was called from …, …: a marker is settled by the platform's operator, in a write the audit records. Fix: call it from an operator's operation declared [Operation(..., Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]….
```

### Started by handed delivery

```text wrap
… starts a process for a vendor's delivery its hook handed to a partition: its steps would run later, where nothing holds them to that partition. Fix: do the partition's work in the writes the delivery sends there; work that follows it is started by an operation the partition's own caller, or the platform, sends.
```

### Started by parent

```text wrap
… starts a process as …, a caller held to a parent (IParentScopedPrincipal): its steps would run later, as whoever started it, where nothing holds them to that parent. Fix: do the partition's work in the write the parent's caller sends; work that follows it is started by an operation the partition's own caller, or the platform, sends.
```

### Started by parent delegate

```text wrap
… starts a process as …, a client a member consented to at a parent: its steps would run later, where nothing holds them to that parent or the member's membership of it. Fix: do the partition's work in the write the client sends; work that follows it is started by an operation the member's own session, or the platform, sends.
```

### Started from read

```text wrap
… declares no write, and a process is started with the write it follows, committed with it or not at all. Fix: start it from an operation that declares Effects.Write.
```

### Step held null

```text wrap
Step … answered null at …, which its result's type doesn't take there: what's recorded is what every later run reads, and the catalog publishes it as taking none. Fix: answer a value there, or declare it nullable.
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

### Step write secret input unsealed

```text wrap
…, sent in step …, carries …, a secret, in its input, and a step's write is kept under a key made of what it is, but this process isn't sealed, so the key would hold the secret's digest. Fix: seal it: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption(o => o.UniqueKeySecret = Convert.FromBase64String(<yourSettings>.UniqueKeySecret)), whose key hashes the write; or send the secret in a write of its own, outside the process.
```

### Step write secret unsealed

```text wrap
…, sent in step …, answers …, a secret, and a step's write is kept to answer its rerun, but this process's results aren't sealed. Fix: answer a reference to the secret, not the secret; or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Streams

```text wrap
… streams, and a job runs an operation that answers once. Fix: enqueue an operation that does the work; the subscription reads what it wrote.
```

### Timeout

```text wrap
… is given a timeout of …, and a run's timeout is finite and positive: a millisecond up to JobOptions.MaxTimeout. Fix: give it how long one run may take (new JobOptions { Timeout = TimeSpan.FromMinutes(<minutes>) }); a run that computes for longer heartbeats (ProcessContext.HeartbeatAsync) and is held to a timeout that outlasts it.
```

### Unrecordable

```text wrap
… is done once, and was done from …'s handler where nothing keeps its marker: Levee.EntityFrameworkCore isn't composed. Fix: compose the app's database with AddLeveePostgres<TContext>(), which keeps each marker; a test of an adapter alone registers services.AddLeveeOnceRecorder() (Levee.Testing).
```

### While reconciling

```text wrap
… was sent while a once marker's read ran (its landed callback): the read asks what an earlier send did, so it may only read. Fix: read in the landed callback with Acts.Reads actions alone, and answer Landing.Of(<yourValue>), Landing<YourRecord>.Absent or Landing<YourRecord>.Unknown.
```

## Metered usage

### At parent level

```text wrap
The recorded meter '…' was reported from …, which runs at a parent's level, and a record is kept under a partition's scope, which a parent's level has none of. Fix: report it from a partition's operation (IScopedOperation), or declare the meter observed alone (Recorded = false).
```

### Elsewhere

```text wrap
A recorded meter's report would be written somewhere else than the operation's own transaction is (…): the record goes where the operation's data is, so nothing was recorded. Fix: name the app's host, database, role and search path in its connection string, not a physical connection initializer or a list of hosts, so a connection made from it reaches what the operation's does.
```

### From filter

```text wrap
The meter '…' was reported from …'s filter: a filter decides before its delivery is kept, and uses no vendor's work it would meter, so the delivery is kept. Fix: decide from the record or a read of the app's own data, await arrival.ReadAsync(new <YourLookup>(<YourArguments>), ct); report usage from the adapter of an operation the source's DeliverAsync sends once it's kept.
```

### Inexact

```text wrap
The meter …'s reports in … sum to …, which a decimal can't hold exactly, so no total is answered rather than a rounded one. Fix: read the reports (IUsageRecords.ListAsync) over a shorter range, and sum them where the app keeps its own precision.
```

### Malformed

```text wrap
… declares a meter named '…' in '…': a name is lowercase words of letters, digits and underscores separated by dots, at most 128 characters, and a unit printable ASCII without spaces, at most 32. Fix: [Meter("<your-area>.<your-meter>", "<YourUnit>")].
```

### Negative

```text wrap
The meter '…' was reported …: a report counts what was used, never a credit, so nothing was reported. Fix: report what the vendor counted, zero or more; a refund is the app's own record against the invoice.
```

### No unit

```text wrap
The recorded meter '…' was reported from …, which runs in no unit of work Levee records beside (a subscription's). Fix: report it from an operation's handler: a subscription reads, and work it needs is an operation it sends.
```

### Outside call

```text wrap
The meter '…' was reported …, so nothing names whom it's for, and an adapter never names a tenant itself. Fix: report it from the adapter an operation's handler, a process's step or a long step calls, awaited before that call returns.
```

### Outside operation

```text wrap
IUsageRecords is read outside any operation (its handler or an admission's check), where no scope holds what it reads. Fix: read it in an operation's handler, or an IAdmission's AdmitAsync of it: a tenant's reads its own reports, a platform operation's every scope's.
```

### Unacknowledged

```text wrap
The meter '…''s report … wasn't acknowledged by the database, so it isn't recorded: something between Levee and its writer answered for it. Fix: let nothing intercept Levee's usage writer (levee_usage_record), and run Levee's schema and grants as released.
```

### Undeclared

```text wrap
The meter '…' was reported, and no class declares it (…), so nothing bounds the names a report, a metric or the catalog carries. Fix: declare it on the adapter that reports it, [Meter("…", "<YourUnit>")], or report one it declares.
```

### Unrecordable

```text wrap
The recorded meter '…' (…) was reported, and nothing records it: the app registers no store of Levee's. Fix: services.AddLeveePostgres<YourDbContext>() where the app composes, or declare the meter observed alone (Recorded = false).
```

## Operations

### Unwritten

```text wrap
…'s quota counts by a …, which declares it's written as a …, but its converter wrote …, so what it counts by isn't one value however it's sent. Fix: write the scalar its [ValueObject(typeof(…))] declares.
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

### Stream under shared fill

```text wrap
… was … under …, a read kept AcrossScopes: a stream runs as a call of its own, past what holds the fill to the provider's own credential or the platform's and away from the reads each scope keeps, and what it streams would be kept for every tenant. Fix: send … the reads it needs, held as it is, dispatcher.SendAsync(new <YourRead>(<YourArguments>), context.Principal, ct); or take AcrossScopes off ….
```

## Plans

### Not composed

```text wrap
IPlans was asked …, and the app doesn't compose Levee.Plans, which keeps a tenant's plan, flags and settings. Fix: reference Levee.Plans from the Adapter project that declares the app's context (<PackageReference Include="Levee.Plans" />).
```

### Not declared

```text wrap
… isn't a […] record, so it names nothing to read. Fix: […("…")] public sealed record …; in Contracts (LEVEE240).
```

### Outside partition

```text wrap
IPlans.… was called …, and it reads the operation's own partition. Fix: call it from an operation in a partition's scope (IScopedOperation), its handler or one of its admissions.
```

### Outside platform write

```text wrap
IPlans.… was called …, and what the platform decides for a tenant is written by the platform alone. Fix: call it from the handler of a platform write, [Operation("<your.operation>", "<your.access>", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)].
```

### Read outside partition

```text wrap
IFlags.IsOnAsync was called …, and it reads the operation's own partition. Fix: call it from an operation in a partition's scope (IScopedOperation), its handler or one of its admissions.
```

### Settings unread

```text wrap
The partition …'s … (…) as kept doesn't read as … now: …. Fix: set them again from a platform write, IPlans.SetSettingsAsync("…", <YourSettings>, ct), or keep … reading what it was written as.
```

### Stored plan undeclared

```text wrap
The partition … is on the plan …, which no [Plan] declares now, so what it allows is unknown. Fix: put it on a declared plan from a platform write, IPlans.SetPlanAsync("…", "<your.plan>", ct), or declare [Plan("…")] again.
```

### Unanswered

```text wrap
IFlags was asked whether … is on, and nothing answers it: the app neither registers an IFlagSource nor composes Levee.Plans. Fix: register the app's own flag service in Composition, services.AddSingleton<IFlagSource, YourFlagSource>(), or reference Levee.Plans from the Adapter project that declares the app's context (<PackageReference Include="Levee.Plans" />).
```

## Postgres

### Account end not installed

```text wrap
… ends its caller's account, and …'s Levee schema can't end a subject's memberships (an installation from before 0.37.0), or the runtime role isn't granted what does (an earlier release's grants rerun since), so nothing is changed. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration) and LeveeSchema.Modules(LeveeComposition.Modules), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Across scopes not owner

```text wrap
LeveeOwner.AcrossScopesAsync was handed a transaction of a role that doesn't own …'s Levee schema: across scopes is the owner's bootstrap, never the app's. Fix: open the Tool's connection as the schema's owner, from LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner") (Postgres:Logins:owner); what the app's role does across scopes is a platform operation, sent through the Dispatcher.
```

### Backfill not across scopes

```text wrap
A claim is backfilled in a transaction that isn't held across scopes (…'s levee_platform() is off), so it would claim for a partition no scope chose. Fix: await LeveeOwner.AcrossScopesAsync(transaction, ct) first, as the owner, in the Tool's own transaction.
```

### Client adopted elsewhere

```text wrap
LeveeOwner.AdoptClientAsync was asked to adopt the client id '…', and … holds it, so it isn't adopted: an id is one client's for good. Fix: adopt each client once, under its own id and the row id it was first adopted with; a rerun with the same values keeps it as it is.
```

### Client adopted isolated

```text wrap
LeveeOwner.AdoptClientAsync was asked to adopt the client id '…' in a transaction above read committed, whose snapshot could miss the Tool's client of the same id committed while the adoption waited for it. Fix: adopt in a transaction at read committed, Postgres's default.
```

### Client adopted reserved

```text wrap
The client … would be adopted for '…', the access of Levee's own administration (its words under 'levee.'), which no key or client is issued. Fix: adopt it for the app's own operations' access words alone; staff reach Levee's administration signed in, or through a connector they consent to.
```

### Client adopted store older

```text wrap
The client … wasn't adopted: the identity provider's store in this database is from before 0.17.0, which can't say whether the id, or the subject its tokens would name it by, is already the provider's. Fix: set the store up as this release ships it first, LeveeIdentitySetup.MigrateAsync(owner, ct) in the Tool, then adopt again.
```

### Client adopted uninstalled

```text wrap
LeveeOwner.AdoptClientAsync was asked to adopt the client id '…' in …, where API access, which keeps registered clients, isn't installed, or is from before its version 5. Fix: reference Levee.ApiAccess from the Adapter project that declares the app's context, and run LeveeSchema.Modules(LeveeComposition.Modules) as the owner before adopting.
```

### Client unadoptable

```text wrap
LeveeOwner.AdoptClientAsync was given the client id '…', and …: an adopted id is the app's own, of letters, digits, '-', '.', '_' and '~', never starting with a lead of the app's credentials (LeveeSchema.CredentialLeads), so it's never read as a client Levee made. Fix: adopt it under the id its server already sends, if that's one; otherwise register a new client (IRegisteredClients.IssueAsync) and hand its server the id and secret that answers.
```

### Cursor of another feed

```text wrap
The cursor isn't one of …'s pages: its key isn't a …. Fix: hand AfterAsync the Next of …'s last page, or FeedCursor.Start.
```

### Directory not installed

```text wrap
… asked IMemberships for the membership directory, and …'s Levee schema can't list it (an installation from before 0.18.0, or Levee.Invitations' from before its version 3), or the runtime role isn't granted what does (an earlier release's grants rerun since). Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration) and LeveeSchema.Modules(LeveeComposition.Modules), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Disposition before upgrade

```text wrap
…("…") declares what the table's rows become once their partition ends, and …'s Levee schema can't end one yet (from before 0.37.0), so the migration stops here. Fix: call migrationBuilder.UpgradeLeveeSchema(…) before it, first in this migration's Up or in an earlier migration that hasn't been applied.
```

### Feed query shape

```text wrap
A page of …'s feed was asked of a query with … on it: only the set's own rows, filtered, are read once each in the feed's order (a join or SelectMany can repeat a row, a projection or GroupBy loses its key, an order or a Take is the feed's). Fix: <yourContext>.Set<…>().Where(x => <yourCondition>).AfterAsync(<yourCursor>, <yourTake>, ct), and map or join what it answers after.
```

### Feed unkeyed

```text wrap
… is made a feed, but isn't keyed by one column of a uuid, an integer or text, so a cursor can't name the row it's past. Fix: declare its key first, one column (e.HasKey(x => x.Id)), then e.HasFeed(); a typed id is converted to one (HasConversion(id => id.Value, value => new <YourId>(value))).
```

### Held keys not installed

```text wrap
… claimed an idempotency key holding …, and the schema … keeps no holder with its keys, so one holder's answer would be replayed to another sending the same key. Fix: run LeveeSchema.Upgrade as the owner (migrationBuilder.UpgradeLeveeSchema()), which keys each claim by its holder too (0.17.0).
```

### Hold factories

```text wrap
… has more than one design-time factory (…), so which configures the model its aggregates are held from is unknown. Fix: keep one IDesignTimeDbContextFactory<…> in its assembly, configured as AddDbContext configures it.
```

### Hold model unbuilt

```text wrap
…'s model couldn't be built to hold its aggregates. EF says: … With no design-time factory in its assembly, it's built on UseNpgsql() alone, not as the app configures its provider. Fix: where the mapping EF refuses needs a provider plugin (pgvector's Vector), beside … the factory dotnet ef makes it with, configured as AddDbContext configures it, plugins included: internal sealed class DesignTime… : IDesignTimeDbContextFactory<…> { public … CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<…>().UseNpgsql("Host=localhost", o => o.UseVector()).Options); }; otherwise, the mapping EF names, in …'s OnModelCreating.
```

### Hold unbuildable

```text wrap
… has no design-time factory in its assembly, nor a constructor that takes only its DbContextOptions<…>, so its model can't be read to hold its aggregates. Fix: beside …, the factory dotnet ef makes it with, configured as AddDbContext configures it and calling the constructor … has, with what else it takes: internal sealed class DesignTime… : IDesignTimeDbContextFactory<…> { public … CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<…>().UseNpgsql("Host=localhost").Options, <YourOtherArguments>); }
```

### Holder column type

```text wrap
… declares its holder in …, stored as …: a holder is text, so its column holds a string, or a Guid as a uuid, null for a row no holder holds. Fix: HasScopeHolderIsolation(e => e.<YourHolderProperty>) on a string property (a typed id converted to one), or a Guid.
```

### Isolation untargeted

```text wrap
EnableDeclaredIsolation(TargetModel) was given a target model that maps nothing: the migration has no Designer file, so what its tables declare as it was written isn't known. Fix: write the migration with dotnet ef migrations add, which writes its Designer beside it, or name each table its mapping declares: migrationBuilder.EnableScopeIsolation("<your_table>", "<YourScopeColumn>", schema: "…").
```

### Membership not installed

```text wrap
Work in … runs as …, a member (IMemberPrincipal), and …'s Levee schema can't hold it to its membership (an installation from before 0.8.0), or the runtime role isn't granted what does, so nothing is read. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Not a feed

```text wrap
… isn't a feed, so a page past a cursor could skip a row whose transaction commits after a later one's. Fix: e.HasFeed() in the context's model for …, and EnableFeed("<your_table>", "<YourKey>") in the migration EF writes for it.
```

### Not an identifier

```text wrap
"…" isn't a Postgres identifier Levee writes unquoted, as the …. Fix: name it in lowercase letters, digits and underscores, starting with a letter or an underscore, at most 63 characters (app_role, billing).
```

### Now on standby

```text wrap
A feed's cursor at now was asked of a standby, whose snapshot doesn't say which transactions are still running, so one open as it was made could be passed for good. Fix: ask <yourSet>.NowAsync(ct) on a connection to the primary, as the operation's own unit of work has.
```

### Outside an operation

```text wrap
The app's DbContext ran a command outside an operation's unit of work (…), so it's not authorized, scoped or audited. Fix: send an operation through the Dispatcher; a Tool's owner work runs inside LeveeOwner.Run().
```

### Owner partition ended

```text wrap
The owner's transaction writes into …, which was ended, and an ended partition is never written again, so nothing is changed. Fix: write into a partition that's live; an ended one's key never comes back.
```

### Owner write isolated

```text wrap
The owner's transaction writes into …, and it isn't at read committed, so it couldn't see the partition ended while it waited. Fix: begin it at read committed, the default: connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct).
```

### Parent admin not installed

```text wrap
… asked … to … the parent …, and …'s Levee schema can't do it for the platform (an installation from before 0.12.0), or the runtime role isn't granted what does (an earlier release's grants rerun since), so nothing is changed. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Parent end not installed

```text wrap
… asked IMemberships to end the parent …, and …'s Levee schema can't end one (an installation from before 0.20.0), or the runtime role isn't granted what does (an earlier release's grants rerun since), so nothing is changed. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration) and LeveeSchema.Modules(LeveeComposition.Modules), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Parent hold not installed

```text wrap
… runs as …, a caller held to a parent (IParentScopedPrincipal), and …'s Levee schema can't hold it to its parent (an installation from before 0.0.1-alpha.6.6), or the runtime role isn't granted what does, so nothing is read. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Parent membership not installed

```text wrap
Work at …'s level runs as …, a member (IMemberPrincipal), and …'s Levee schema can't hold it to its membership there (an installation from before 0.10.0), or the runtime role isn't granted what does, so nothing is read. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Partition end not installed

```text wrap
… ends its partition, and …'s Levee schema can't end one (an installation from before 0.37.0), so nothing is changed. Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration) and LeveeSchema.Modules(LeveeComposition.Modules), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### Partition fence ungranted

```text wrap
Work in … can't be held to its partition: …'s Levee schema ends partitions, and the runtime role isn't granted what holds a partition's work from its ending (an earlier release's grants rerun since), so it's refused rather than run unheld. Fix: as the schema's owner, run this release's grants for the runtime role (LeveeSchema.Grants, dotnet levee db grants).
```

### Partition kept uncleared

```text wrap
The rows of ended partitions kept in … past the period it's kept for weren't removed: …. Fix: where rows of another table reference them, that table's rows of the partition go first (declare it RemoveAtEnding, or KeepAfterEnding for no longer); where a table can't be swept (partitioned, inheriting, isolated by more than one column, under a policy of the app's own), declare it KeptFor.Ever and remove its rows yourself; otherwise what the database answered. Every sweep tries it again.
```

### Partition left behind

```text wrap
… ended the partition …, and rows of it are left in …, so the write is rolled back and the partition stays. Fix: remove them in …'s handler before it returns, or declare what each table's rows become in a migration, as the schema's owner: migrationBuilder.RemoveAtEnding("<your_table>") where Levee removes them, or migrationBuilder.KeepAfterEnding("<your_table>", "<why they're kept>", KeptFor.Days(<days>)) where they're kept (KeptFor.Ever for no end). A table declared removed whose rows another still references keeps them: declare or remove that one too.
```

### Quota uncounted

```text wrap
The quota … can't be counted: …'s Levee schema has no … the runtime role may run. Fix: migrationBuilder.UpgradeLeveeSchema() in a migration of the owner's (LeveeSchema.Upgrade), then Levee's grants again.
```

### Scope column type

```text wrap
… declares its scope in …, stored as …: a scope is text, so its column holds a string, or a Guid as a uuid. Fix: HasScopeIsolation(e => e.<YourScopeProperty>) on a string property (a typed id converted to one), or a Guid.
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

### Admin uninstalled

```text wrap
… administers the drains, and the installed events module is from before 0.18.0, which has no staff functions. Fix: as the owner, run LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs, then the grants, before the Hosts start.
```

### No cursor

```text wrap
The drain … has no cursor row in levee_event_cursor, though its run placed one: something removed it. Fix: leave the drains' cursors to their runs; to rewind one, update its row as the owner, never delete it.
```

### Not registered here

```text wrap
No drain named … is registered here: a job for it was enqueued by a process that registers it. Fix: declare every drain in the composition every process shares (o.Events(e => e.Drain(...)) in AddLeveeOperations).
```

### Prefix not a folder

```text wrap
An S3EventDrain's prefix is the folder its objects are keyed under, so it ends in '/' and doesn't start with one (or is empty, the bucket's root), and "…" doesn't. Fix: new S3EventDrain(<yourS3>, <yourBucket>, "…").
```

### Replay not granted

```text wrap
The drain …'s role may not run levee_event_replay_take and levee_event_replay_settle, so what the owner asks of its rejected events again waits, and the rest is drained as before. Fix: as the database's owner, run what dotnet levee db drain <your-drain-role> prints (LeveeSchema.DrainGrants), after the schema's upgrade.
```

### Tracked no event

```text wrap
… tracked a …, which isn't a product event, so nothing names it or redacts it. Fix: declare it a [ProductEvent] record in Contracts, its members in the contract language: [ProductEvent] public sealed record …(...).
```

### Unplaceable

```text wrap
The drain … filters by type, and … is neither an operation in the catalog nor an event the app declares (renamed or removed), so its filter can't place it: recorded in levee_event_rejected and counted, never left out unseen. Fix: keep the operation's name, or the event's [ProductEvent("...")] name, while its records may still be drained; once it's back, run what … prints as the database's owner, and the drain's next run delivers it.
```

## Providers

### Body unmatched

```text wrap
… …'s capture reads a …, and the action sent …, so under dotnet levee dev it's refused rather than sent. Fix: register its capture for the body the action sends, services.AddLeveeDelivery<…, …>(nameof(….…), ...).
```

### Mapped twice

```text wrap
….…'s capture is registered twice. Fix: register it once, where … is registered.
```

### Mapping failed

```text wrap
… …'s capture threw … reading the body it sent, so under dotnet levee dev it's refused rather than sent. Fix: make the capture read every body the action sends; one with nothing to name reads what the vendor would deliver to.
```

### No recipient

```text wrap
… …'s capture names … recipients for this send, so under dotnet levee dev it's refused rather than sent. Fix: map one to 16 recipients from what the body says it's sent to: new DevDelivery([body.<YourRecipient>]).
```

### Not a delivery

```text wrap
AddLeveeDelivery names ….…, which isn't one of …'s actions marked [Delivers]: only a declared delivery is captured, and nothing else is taken for one. Fix: mark it [Delivers(DeliveryChannel.<YourChannel>)] beside its [ProviderAction], or name the action that delivers: nameof(….<YourAction>).
```

### Not an action

```text wrap
….… is marked [Delivers] and isn't one of …'s actions: a delivery is an action the vendor is sent. Fix: mark it [ProviderAction("<your-action>", Acts.ByKey)] where the vendor takes an idempotency key, Acts.Once (with its landed read) where it takes none; or remove [Delivers].
```

### Sdk unsupported

```text wrap
… … is a delivery ([Delivers]) made through the vendor's SDK, whose request Levee can't read into the inbox, so under dotnet levee dev it's refused rather than sent. Fix: let … through to its vendor, dotnet levee dev --real …; or send the action as a typed request, ProviderRequest.Post("<your-path>", <yourBody>), and register its capture.
```

### Unmapped

```text wrap
… … is a delivery ([Delivers]) with no capture registered, so under dotnet levee dev it's refused rather than sent. Fix: where … is registered, services.AddLeveeDelivery<…, <YourBody>>(nameof(….…), body => new DevDelivery([body.<YourRecipient>]) { Subject = body.<YourSubject>, Text = body.<YourText> }); or let … through to its vendor: dotnet levee dev --real ….
```

## Search

### Enum searched

```text wrap
…'s search names …, an enum stored as a number: its words would be digits no one types. Fix: store it by its name, e.Property(x => x.…).HasConversion<string>(), to search it as words, or leave it out.
```

### Field not text

```text wrap
…'s search names …, stored as …, neither text nor a whole number: it has no words a person types, and a sealed value is never read. Fix: search a property stored as text or a whole number (a value object converted to either is), or leave it out.
```

### Field twice

```text wrap
…'s search names … twice as words, or as two identifiers (an email's name made words is its words). Fix: name a field at most once as words and once as one identifier: s.Words(x => x.…) and one of .Email(x => x.…), .Phone(x => x.…) or .Code(x => x.…); or .Email(x => x.…, nameAsWords: true) alone, the part before its @ its words.
```

### Not a field

```text wrap
…'s search names …, which isn't a property of it or of its complex value. Fix: s.Words(x => x.<YourProperty>), or x => x.<YourValue>.<YourProperty>.
```

### Not searched

```text wrap
… isn't searched, so there are no words of it to find. Fix: e.HasSearch(s => s.Words(x => x.<YourName>)) in the context's model for …, then dotnet ef migrations add, which writes migrationBuilder.EnableDeclaredSearch(TargetModel) into the migration's Up.
```

### Nothing searched

```text wrap
… declares a search of no field. Fix: e.HasSearch(s => s.Words(x => x.<YourName>)), and an identifier with .Email, .Phone or .Code.
```

### Number identified

```text wrap
…'s search names …, stored as …, as an identifier, which is matched as text. Fix: search the number by its words, s.Words(x => x.…), or name a property stored as text as the identifier.
```

### Search before audit

```text wrap
… is searched, but its search was declared before Levee's audit was mapped in …, so it would read Levee's search from another schema. Fix: call modelBuilder.AddLeveeAudit() first in OnModelCreating, then the entity's e.HasSearch(...).
```

### Search not a table

```text wrap
… is searched, but isn't mapped to a table of its own, whole (a view, an owned type, a hierarchy, a table shared with another entity, an entity split over tables, no table). Fix: search an entity mapped alone to its own table with e.ToTable("<your_table>").
```

### Search query shape

```text wrap
A search of … was asked of a query with … on it: only the set's own rows, filtered, are found and ranked (a join can repeat a row, a projection loses its key, an order or a Take is the search's). Fix: <yourContext>.Set<…>().Where(x => <yourCondition>).SearchAsync(<yourText>, <yourTake>, ct), and map what it answers after.
```

### Search unkeyed

```text wrap
… is searched, but isn't keyed by one column of a uuid, an integer or text, so a search can't name the row it found. Fix: declare its key first, one column (e.HasKey(x => x.Id)), its conversion with it, then e.HasSearch(...).
```

### Search untargeted

```text wrap
EnableDeclaredSearch was called in a migration with no Designer, so it has no target model to read the declared searches from. Fix: add the migration with dotnet ef migrations add, which writes its Designer, and call migrationBuilder.EnableDeclaredSearch(TargetModel, schema: "…") in its Up.
```

### Secret searched

```text wrap
…'s search names …, which is [Secret]: its words would be kept in Levee's search tables, readable by its search. Fix: search the fields a person may be found by, never a secret one; a [Personal] field may be searched.
```

## Security

### Address ending

```text wrap
The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an address the account … still holds as it ends, its finisher not done after it was run. Fix: run the Tool again once sign-in's sweep has finished that account's ending (select finished_at from identity.levee_account_endings where subject = '…' answers a time).
```

### Address held as

```text wrap
The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an email another account holds spelled otherwise, which Identity compares as the same and a mail server may deliver to someone else. Fix: seed the persona as the address that account holds, or a mailbox of its own, "<your-persona>@example.test".
```

### Address held by guest

```text wrap
The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an address the guest … holds confirmed, its promotion in place left unfinished by 0.14, so no one signs into it. Fix: settle that guest's promotion (its row in identity.levee_guests, an operator's), or seed the persona as another address, "<your-persona>@example.test".
```

### At parent write

```text wrap
… writes at its parent's level, which writes the parent's own rows and its memberships and nothing kept under a scope's key, and it …. Fix: ….
```

### Blank subject

```text wrap
A principal was made with the subject …, so the audit would record what it wrote as no one's, and every caller without one as the same caller. Fix: resolve a non-blank subject where the Host authenticates the caller, an opaque id that names no one (the token's sub, an API key's id), never an email or a name; a caller with none is answered as no one (return null: 401).
```

### Cached

```text wrap
… called … in a [Cached] read (…), and what verifies an address (a code redeemed, a provider's word) commits in no partition a kept answer is dropped by, so the answer would outlive it. Fix: take [Cached] off …, or read the address in an operation of its own that isn't kept.
```

### Cached

```text wrap
… lists IConsents from a [Cached] read, and a consent revoked on the sign-in pages moves no generation of the app's, so a kept answer would outlive it. Fix: take [Cached] off the read.
```

### Changed by join

```text wrap
… joins its caller by an invitation (Joins = Join.Invited) and asked to …: the accepting write joins and does nothing else, so no invitation grants more than it names. Fix: … from a member's own write, whose role there grants it.
```

### Claimed by unheld

```text wrap
… claimed … as …, which isn't held to a parent (IParentScopedPrincipal): a claim is a parent's, made by work its caller hands one of its partitions. Fix: send the write as the principal the Host made for the parent's credentials (an organization's webhook), in the partition it routes to.
```

### Claimed outside handler

```text wrap
IPartitionClaims was asked to … outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds a claim to its write. Fix: claim in the handler of the partition's write, awaited before it returns.
```

### Claimed outside partition

```text wrap
… claimed … …: a claim is a partition's, made in one partition's write. Fix: claim in the write the route sends to the partition (IScopedOperation, Effects.Write), and find a route from the parent-level read.
```

### Client led

```text wrap
The Tool registered the client …, whose id leads '…', which is Levee's own (an adopted client's subject), so a token issued to it could be taken for one of theirs. Fix: give the Tool's client an id of its own, <YourClientId>.
```

### Client registered

```text wrap
The Tool registered the client …, and a registered client's row holds it (IRegisteredClients, or LeveeOwner.AdoptClientAsync), so its row, not the Tool, holds it. Fix: give the Tool's client an id of its own, <YourClientId>.
```

### Column not sealed

```text wrap
AddLeveeSchemeSecrets names … as where the secret is sealed, which isn't one of …'s own Sealed<…> properties: Levee reads it from the row's own column, never a value computed from it. Fix: name the property itself, r => r.<YourSecretColumn>.
```

### Consent held

```text wrap
… asked IConsents to revoke consent …, and a call in flight spending under the staff connection it consents to holds it until its write commits, longer than a revocation from inside a call waits (5 seconds, none from a call another call's handler sent, since what it waits on may be waiting on it): nothing was revoked. Fix: revoke it from a call of its own, not sent from inside another, or send it again once the call holding it has returned.
```

### Consent sent

```text wrap
… sent …, a person's consent for a holder (Holders = Holders.Consent), from its handler: a holder's consent is sent by the signed-in person alone, from the browser's begin and its callback. Fix: map it with MapLeveeConsent, and send nothing else to it.
```

### Consenting sends

```text wrap
… consents for … (Holders = Holders.Consent), and sent … from its handler: a person consenting for a holder begins and finishes that holder's grant's consent alone, and sends, enqueues, starts and opens nothing as the holder's. Fix: send … from an operation of its own, by its own caller, once the consent has committed.
```

### Consenting uses

```text wrap
… consents for … (Holders = Holders.Consent), and asked to …: a person consenting for a holder begins and finishes that holder's grant's consent alone, and uses nothing of the holder's. Fix: … from an operation the holder itself calls (its caller an IHeldPrincipal), or one that manages every holder's (Holders = Holders.Any).
```

### Declared twice

```text wrap
AddLeveeSchemeSecrets is called twice, and a confidential scheme's secret is sealed in one place: its provider's row. Fix: call it once, in the Composition, services.AddLeveeSchemeSecrets<YourProviderRoot, YourClientCredential>(r => r.<YourSecretColumn>, c => c.<YourIssuer>, c => c.<YourSecret>).
```

### Directory outside platform

```text wrap
… asked IMemberships for the membership directory, every parent's, which is the platform's to read, from an operation across every scope (Platform = true). Fix: list the parents from a platform operation, [Operation(..., Platform = true)]; a member lists their own with MineAsync, from an unscoped read.
```

### End by held

```text wrap
… asked IMemberships to end its partition as …, a caller …, which reaches a part of it, never all of it. Fix: end it as a caller bound to the partition whole, a person who's its member or a credential issued at its own key with no holder.
```

### End outside partition

```text wrap
… asked IMemberships to end …: a partition is ended whole, from a write at its own key, never a mode or subscope of it (the part after the key's first ':'). Fix: send … with the partition's own key as its ScopeKey….
```

### End sent

```text wrap
… ends its partition, and it was sent from inside …, whose transaction may hold the partition until it commits, so the ending would wait on it. Fix: send … from the caller, as its own request, once … has committed.
```

### End undeclared

```text wrap
… asked IMemberships to end its partition without declaring it: the write that ends a partition holds it from every other write as its unit of work opens, which only its declaration does. Fix: declare it [Operation("…", "<your-access>", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true)], its input an IScopedOperation whose ScopeKey is the partition.
```

### Ending sends

```text wrap
… ended its caller's account, which holds their memberships and their subject until it commits, and it sends …, a write, which could wait on them. Fix: do what … does in …'s own handler, before the account is ended; anything after it is sent by someone else once … has committed.
```

### Ending sends

```text wrap
… ends its partition, which holds the partition from every other write until it commits, and it sends …, a write, which would wait on it. Fix: do what … does to the partition in …'s own handler, which shares its transaction; send … from the caller once … has committed where it's another partition's.
```

### Enqueued

```text wrap
… is destructive, so a person approves each call of it, and it was enqueued as a job, which runs with no one to approve it. Fix: send … as a call of its own once a person approves it (its receipt names it to them), never from a job.
```

### Found outside parent level

```text wrap
… looked up route … …: a route is found across the parent's partitions, by a read at the parent's level. Fix: find it from an operation declared [Operation(..., Level = ScopeLevel.Parent)], which the route sends before the write.
```

### Found parent outside platform

```text wrap
… asked IMemberships to found the parent … as …, and a parent's first member is made by the platform's write, the one that makes the parent's row (Platform = true). Fix: call FoundParentAsync from the platform operation that creates the parent; later members are granted and invited by its members, at its level.
```

### From read

```text wrap
… revokes a consent and declares no write. Fix: revoke from the person's write, [Operation(..., Effects = Effects.Write, Unscoped = true)].
```

### Grant held

```text wrap
… asked IStaff to revoke grant … from a call another call's handler sent, and a call in flight holds the grant (the one that sent it, spending under staff standing to its commit, or another): a revocation sent from inside a call never waits, since what sent it may be what it waits on, so nothing was revoked. Fix: revoke it from a call of its own, not sent from inside another, or send it again once the call holding the grant has returned.
```

### Holders unserved

```text wrap
… asked IAddressHolders who holds an address in a process that signs no one in: the accounts are the identity provider's, read where the Host activates Levee.Identity's Host side. Fix: serve the operation from the Host that serves sign-in, referencing Levee.Identity.Host, builder.AddLeveeHost(host => host.Identity(o => <YourSignIn>)); on another provider, register its own directory as IAddressHolders.
```

### Invitation by join

```text wrap
… joins its caller by an invitation (Joins = Join.Invited) and asked IInvitations to …: the accepting write joins and does nothing else. Fix: … from a member's own write, whose role there grants it.
```

### Invitation not the persons

```text wrap
… asked IInvitations to … as ……: a person's own invitations are read and declined by them, before they're in the partition. Fix: send it as the member the Host made from the token (LeveeSignIn.Principal), from an operation declared [Operation(..., Unscoped = true…)].
```

### Invitation outside handler

```text wrap
IInvitations was asked to … outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. Fix: invite in the handler of the partition's write, awaited before it returns.
```

### Invitation outside partition

```text wrap
… asked IInvitations to … …: an invitation is a partition's or, at its level, a parent's. Fix: ….
```

### Invitations cached

```text wrap
… asked IInvitations for … from a [Cached] read, and an invitation expires with no write, so a kept answer would outlive it. Fix: take [Cached] off the read.
```

### Invited role undeclared

```text wrap
… invited holding the role '…', which LeveeOptions.Membership doesn't declare, so accepting it would grant nothing of it. Fix: invite holding declared roles alone (…).
```

### Invited until past

```text wrap
… invited until …, which isn't after the operation's time, so no one could accept it. Fix: invite until a time ahead, context.Now.AddDays(<YourDays>).
```

### Issuer not a member

```text wrap
AddLeveeSchemeSecrets reads the issuer as …, which isn't one of …'s members, or is a [Secret]: the issuer the secret was entered for is read from the opened record by name and compared with the scheme's. Fix: name the member itself, c => c.<YourIssuer>, a positional parameter of … that isn't [Secret].
```

### List cached

```text wrap
… listed API keys from a [Cached] read, and a key's last use is recorded outside any write's generation, so a kept answer would go stale. Fix: take [Cached] off the read.
```

### List cached

```text wrap
… listed registered clients from a [Cached] read, and a client's activation is recorded outside any write's generation, so a kept answer would go stale. Fix: take [Cached] off the read.
```

### List cached

```text wrap
… listed staff from a [Cached] read, and a grant's match is recorded as someone signs in, outside any write's generation, so a kept answer would go stale. Fix: take [Cached] off the read.
```

### Mine cached

```text wrap
… asked IMemberships for its caller's own memberships from a [Cached] read, and no write's generation covers every partition a member is in, so a kept answer would outlive a grant. Fix: take [Cached] off the read; it costs one lookup by the caller's subject.
```

### Mine scoped

```text wrap
… asked IMemberships for its caller's own memberships from a scope: they're the caller's across every partition, read before it's in any. Fix: declare the read [Operation(..., Unscoped = true)], with no scope key.
```

### Mine unmembered

```text wrap
… asked IMemberships for its caller's own memberships as …, which isn't a member (IMemberPrincipal): only a person signed in has partitions of their own. Fix: send the read as the member the Host made from the token (LeveeSignIn.Principal), and grant other callers what they reach by the access policy.
```

### Named parent not installed

```text wrap
… asked … to … the parent …, and …'s Levee schema doesn't hold Levee's invitations (the module isn't installed, or from before 0.12.0), or the runtime role isn't granted their functions (an earlier release's grants rerun since), so nothing is changed. Fix: as the schema's owner, run LeveeSchema.Modules(LeveeComposition.Modules), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).
```

### No account

```text wrap
… asked for the ending of …, which is no account of the identity provider's, so nothing was ended. Fix: end the account of the person whose own write it is, context.Principal.Subject.
```

### No address

```text wrap
The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an address that's neither an email nor a phone number (+ and 8 to 15 digits), which no code signs anyone in by. Fix: seed an address sign-in sends a code to, "<your-persona>@example.test" or "+<YourNumber>", the Host declaring that code method (o.SignIn.EmailCodes(...) or SmsCodes(...)).
```

### No approver

```text wrap
… is destructive, so a person approves each call of it, and no one approves a call of this caller's, so none can be: nothing was done. Fix: send … as a caller the app's approval serves: with Levee.Identity's, a staff member of the platform's staff the app keeps (services.AddLeveeOperations(configuration, o => o.Staff()), a live grant matching them), or a client one connected; opened beyond staff (o.BeyondStaff), it's still approved for staff alone.
```

### No provider

```text wrap
… asked for an account's ending in a process without Levee.Identity's provider, which alone proves the app's transaction reaches its store. Fix: end the account from an operation of the Host that composes Levee.Identity's sign-in.
```

### No verified addresses

```text wrap
… needs the calling person's verified addresses, and no IVerifiedAddresses is registered. Fix: sign people in with Levee.Identity (builder.AddLeveeHost(host => host.Identity(o => <YourSignIn>)) registers it), or read them from the caller the Host makes from another provider's token, services.AddLeveeVerifiedAddresses<YourMember>(m => [m.<YourVerifiedEmail>]), its record carrying only addresses the provider verified.
```

### Not a person

```text wrap
… asked ICallerAddresses for its caller's addresses as …, which isn't a person: only a person has verified addresses of their own. Fix: send it as the member the Host made from the token (LeveeSignIn.Principal); for another subject's, the platform asks IAddressHolders from a platform operation.
```

### Not a person

```text wrap
… asked IConsents to … as …, which isn't a person signed in: a delegate, a key or a client manages no consents. Fix: send it as the member the Host made from a person's own token, [Operation(..., Unscoped = true)].
```

### Not the platform

```text wrap
… asked IAddressHolders who holds an address …: who holds an address is the platform's own to ask, never a person's or a tenant's client's, whatever the access policy grants. Fix: ask it from an operation declared [Operation(..., Platform = true, Internal = true)] that the system, staff ([SignedIn(Caller.Staff)]) or the platform's client ([SignedIn(Caller.Platform)]) sends.
```

### Not write

```text wrap
… asked ICallerAccount to end its caller's account without declaring a write, and the ending commits with the write it's part of. Fix: declare it [Operation("…", "<your-access>", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)].
```

### Not write

```text wrap
… asked for an account's ending without declaring a write, and an ending commits with the write it's part of. Fix: end the account from the person's own write (Effects = Effects.Write).
```

### Older

```text wrap
An account's ending needs module …'s schema at version … in …, which hasn't been installed there. Fix: run the Tool's migrations as the owner (ModuleSchemas installs the module's schema), then LeveeSchema.Grants(<YourAppRole>).
```

### Outside handler

```text wrap
ICallerAccount was asked to end an account outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. Fix: end the account in the handler of the person's own write, awaited before it returns.
```

### Outside handler

```text wrap
… was called outside an operation's handler (an access policy, an admission, a task left running), where no caller is the operation's. Fix: call it in the handler of the operation that needs the address, awaited before it returns.
```

### Outside handler

```text wrap
IConsents was asked to … outside an operation's handler, where no caller is known. Fix: ask it from the handler of the person's own unscoped operation, awaited before it returns.
```

### Outside handler

```text wrap
IMemberships was asked to … outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. Fix: change memberships in the handler of the partition's write, awaited before it returns.
```

### Outside handler

```text wrap
IApiKeys was asked to … outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. Fix: issue, revoke and list keys in the handler of the scope's operation, awaited before it returns.
```

### Outside handler

```text wrap
IRegisteredClients was asked to … outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. Fix: register, revoke and list clients in the handler of the scope's operation, awaited before it returns.
```

### Outside handler

```text wrap
An account's ending was asked for outside an operation's handler, where no unit of work holds it to a write. Fix: end the account in the handler of the person's own write, awaited before it returns.
```

### Outside handler

```text wrap
IStaff was asked to … outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. Fix: grant, revoke and list staff in the handler of the platform's operation, awaited before it returns.
```

### Outside partition

```text wrap
… asked IMemberships to … …: a membership is a partition's or, at its level, a parent's. Fix: ….
```

### Outside platform

```text wrap
… asked … to … at …, naming its target, which is the platform's to do, from an operation across every scope (Platform = true)…. Fix: ….
```

### Outside platform

```text wrap
… asked IStaff to … …: staff are the platform's to grant. Fix: ….
```

### Outside scope

```text wrap
… asked IApiKeys to … …: a key is a scope's. Fix: ….
```

### Outside scope

```text wrap
… asked IRegisteredClients to … …: a client is a scope's. Fix: ….
```

### Parent level job

```text wrap
… is enqueued, and it runs at a parent's level (Level = ScopeLevel.Parent), held to the parent by the unit of work as it's sent, which nothing keeps with a job. Fix: send it as the caller does, or enqueue a partition's operation instead.
```

### Parent named outside platform

```text wrap
… asked … to … the parent … by its key, which is the platform's to do, from an operation across every scope (Platform = true)…. Fix: ….
```

### Parent named sent

```text wrap
… asked … to … the parent …, and it was sent from inside …, whose transaction may hold the parent's turn until it commits, so the change could wait on it forever. Fix: make the change in …'s own handler, which shares its transaction, or send … from the caller as its own request.
```

### Parent turn held send

```text wrap
… changed a parent's membership or invitations by naming it, which holds the parent's turn and the rows it changed until … commits, and it sends …, a write, whose own transaction could wait on them forever. Fix: send … from the caller once … has committed, or before … names the parent.
```

### Parent write sent

```text wrap
… sends …, a write at a parent's level, from inside its own operation, which holds its caller's memberships until it commits, so the write could wait on it forever. Fix: send … from the caller, as its own request, before or after ….
```

### Password undeclared

```text wrap
A password was set, and the Host's sign-in declares no passwords, so none is hashed or stored. Fix: declare them where the Host composes sign-in, builder.AddLeveeHost(host => host.Identity(o => o.SignIn.Passwords())), or sign people in the ways it declares (a passkey, a code).
```

### Provider ungranted

```text wrap
… ends its caller's account, and the identity login lacks …, which the ending's proof, its finisher or its sweep needs, so nothing was ended. Fix: as the owner, run LeveeIdentitySetup.Grants("identity") (the Tool's grants) after sign-in's store is migrated.
```

### Scheme added as it runs

```text wrap
The sign-in scheme … was added to (or taken from) the Host's schemes as it runs, where sign-in's o.SignIn.ExternalLogins(...) supplies them: a scheme added on one replica is unknown to the others and gone after a restart, and the sign-in pages never offer it. Fix: supply it from the app's read, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)), or add it at start where the Host composes sign-in, builder.AddLeveeHost(host => host.Identity(o => o.SignIn.ExternalLogins(), auth => auth.Add<YourScheme>(<YourOptions>))).
```

### Scoped

```text wrap
… asked IConsents to … from a scope: a person's consents are theirs across every partition. Fix: declare the operation [Operation(..., Unscoped = true)], with no scope key.
```

### Secret not a member

```text wrap
AddLeveeSchemeSecrets reads the secret as …, which isn't one of …'s members: it's read from the opened record by name, never computed. Fix: name the member itself, c => c.<YourSecret>, one of …'s positional parameters.
```

### Secret not secret

```text wrap
AddLeveeSchemeSecrets reads the secret from ….…, which isn't [Secret]: a client secret is never printed, answered or audited. Fix: mark it, [property: Secret] string …, in …, the client's own [Credential] record.
```

### Sent once

```text wrap
… is destructive, so a person approves each call of it, and it was sent once by a claim, which a call a person approves keeps none of. Fix: send … as a call of its own once a person approves it, Idempotent or Conflicts so a retry does it once.
```

### Store older

```text wrap
An account's ending found the identity provider's store older than this release (…). Fix: run LeveeIdentitySetup.MigrateAsync(owner, ct) and LeveeIdentitySetup.Grants("identity") in the Tool, then end the account again.
```

### Tenant roles cached

```text wrap
… asked ITenantRoles for the roles here from a [Cached] read, and a role an organization edits reaches every partition under it, so a kept answer would outlive the edit. Fix: take [Cached] off the read; it costs one lookup.
```

### Tenant roles outside

```text wrap
… asked ITenantRoles to … …: a tenant's role is defined at a partition with no parent, or at its level, a parent's. Fix: ….
```

### Tenant roles outside handler

```text wrap
ITenantRoles was asked to … outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. Fix: change a tenant's roles in the handler of the write at their home's level, awaited before it returns.
```

### Tenant roles unassignable

```text wrap
… asked ITenantRoles to … a role, and LeveeOptions.Membership lets a tenant hand out no access word, so a role a tenant defines would grant nothing. Fix: declare the words a tenant's role may grant where the app composes, o.Membership(m => m.Role(...).Assignable("<YourAccess>", ...)).
```

### Uncomposed

```text wrap
… asked … to …, and the app doesn't compose Levee's API access, which keeps its keys and clients. Fix: reference the Levee.ApiAccess package from the project that declares the app's context, <PackageReference Include="Levee.ApiAccess" />, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.
```

### Uncomposed

```text wrap
… is destructive, so a person approves each call of it, and the app composes no approval, so none can be: nothing was done. Fix: compose the approval of Levee.Identity's Host side where staff sign in, so a person approves each call.
```

### Uncomposed

```text wrap
… …, and the app doesn't compose Levee's invitations, so there are none to reach. Fix: reference the Levee.Invitations package from the project that declares the app's context, <PackageReference Include="Levee.Invitations" />, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.
```

### Uncomposed

```text wrap
… asked IStaff to …, and the app doesn't compose Levee.Identity, which keeps the platform's staff. Fix: reference the Levee.Identity package from the project that declares the app's context, <PackageReference Include="Levee.Identity" />, declare o.Staff() where the app composes its operations, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.
```

### Undeclared

```text wrap
… was asked to issue a credential, and the app declares no lead for its kind (…), so it has no prefix of the app's to carry. Fix: declare the app's leads once, in a property the app composes with, o.CredentialLeads(<YourApp>Credentials.Leads), public static CredentialLeads Leads { get; } = new CredentialLeads { … = new("<your-lead>_") }; and the owner writes the same after migrating: its Tool, every run, from that one declaration, LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads), or, where the app's migrations write the leads instead, a migration of their own, migrationBuilder.Sql(LeveeSchema.CredentialLeads(new CredentialLeads { … = new("<your-lead>_") })), each lead written there as a literal, never the declaration, which a migration replayed later would read as it is then.
```

### Undeclared

```text wrap
… ran as … and asked for a partition's membership, and no membership roles are declared, so none grants anything. Fix: declare the roles once where the app composes, services.AddLeveeOperations(configuration, o => o.Membership(m => m.Role("<YourTopRole>", "<YourAccess>"))), the first the role no partition is left without.
```

### Undeclared

```text wrap
… asked IStaff to …, and AddLeveeOperations doesn't declare staff, so no grant would match anyone. Fix: declare it where the app composes its operations, builder.Services.AddLeveeOperations(builder.Configuration, o => o.Staff()).
```

### Undeclared role

```text wrap
… granted the role '…', which LeveeOptions.Membership doesn't declare, so it would grant nothing. Fix: grant one of the declared roles (…), or declare it with the access it grants.
```

### Unimplemented

```text wrap
… implements … without …, which names a credential's target from a platform operation: Levee's own is Levee.ApiAccess'. Fix: implement … in …, or take Levee.ApiAccess' … in place of the app's own.
```

### Unimplemented

```text wrap
… implements … without it: Levee's own is registered where the app composes its store (AddLeveePostgres). Fix: implement … in …, or take Levee's IMemberships in place of the app's own.
```

### Unproved

```text wrap
The account … wasn't ended, and nothing changed: the identity provider's proof wasn't in the store the app's transaction reaches. Either the app's login (Postgres:Logins:app) and the identity login (Postgres:Logins:identity) reach different databases or servers, or the write held the proof past its five minutes. Fix: point both logins at the one database that holds Levee's schema and the identity schema; where they already do, end the account in a write that doesn't wait that long before it.
```

### Unserved

```text wrap
… asked ICallerAccount to end its caller's account in a process that signs no one in: the account is the identity provider's, ended where the Host activates Levee.Identity's Host side. Fix: serve the operation from the Host that serves sign-in, referencing Levee.Identity.Host, builder.AddLeveeHost(host => host.Identity(o => <YourSignIn>)).
```

### Unserved

```text wrap
… asked IConsents to … in a process that doesn't serve third-party clients: a person's consents are the identity provider's, read where the Host activates Levee.Identity's Host side. Fix: serve the operation from the Host that calls builder.AddLeveeHost(host => host.Identity(o => o.ThirdPartyClients())), referencing Levee.Identity.Host, never from a worker.
```

### Vouched in parent write

```text wrap
…, a write at a parent's level, read its caller's verified addresses, and an address a supplied scheme vouches for is judged by sending its source's read and …, which a parent's write can't send: it could wait on a membership row the write holds until it commits. Fix: read the caller's verified addresses (ICallerAddresses.MineAsync) in an operation that can send: a read, or a partition's write, an IScopedOperation.
```

## Settings

### Key taken

```text wrap
… is …'s key (KeyOf = typeof(…)), and something took it from the container: a provider's key is read by its registration alone, and put only on the sends that reach the vendor, so Development, which answers … itself, never needs it. Fix: send it with the provider, services.AddLeveeProvider<…>(http => http.BaseAddress = <YourVendorUri>).AddLeveeKey(ProviderKey.Bearer<…>(key => key.<YourKey>)), and take what else the code needs (an address, a limit) from a settings record of its own.
```

## Sign-in

### Alone sends write

```text wrap
… moves a guest's work, and sent …, a write that would commit on its own: a move is one transaction, so a refusal of it is known to have left nothing. Fix: make …'s change in …'s handler, through its ports, or enqueue a job for it there.
```

### Unfinished merges

```text wrap
A guest's merge 0.14 decided isn't finished (…), and this release finishes none, so the upgrade stops before anything is migrated. Fix: run 0.14 until its sweep has finished them (select subject, member, decided_at from identity.levee_guests where member is not null and promoted_at is null and deleted_at is null returns none), then deploy again; one 0.14 logged at Error as too old to send is an operator's to settle under 0.14 first.
```

### Unvalidated

```text wrap
The request's claims name staff or a staff delegate, which only a credential Levee's own authentication validated makes: a token of Levee.Identity's (or Development's, AddLeveeDevelopment()), mapped by one of Levee's entry points (/ops, MapLeveeApi, MCP, MapLeveeConsent). Fix: authenticate staff with Levee.Identity's tokens and map the caller where Levee maps it, app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)), never of claims a scheme of the app's own makes, nor LeveeSignIn.Principal called in a route of the app's own.
```

## Subscriptions

### From read

```text wrap
… was raised by …, which declares no write: a signal says a write changed what it names. Fix: raise it from the operation that writes the change, which declares Effects.Write.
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

### Reset opening anew

```text wrap
…'s handler yielded Resumable.Reset as the stream opened anew, where there's no position to discard: a reset says a replay can't bring the reader's position forward. Fix: yield it from what ResumeAsync answered, as its replay finds a gap; opening anew, yield what is, then Resumable.At(<yourPosition>).
```

### Watch outside subscription

```text wrap
… is watched from a subscription's handler, which the dispatcher scopes: there's none streaming here. Fix: call WatchAsync from the ISubscriptionHandler's SubscribeAsync.
```

## Testing

### Clock backward

```text wrap
RunningClock.… would move the clock back …, and a clock the Host reads only moves ahead: a due time or a stamp it already took would come after what it caused. Fix: move it ahead, clock.Advance(<yourWait>), a TimeSpan of zero or more, or clock.AdvanceTo(<yourTime>), a time after clock.GetUtcNow().
```

### Clock moved in callback

```text wrap
RunningClock.… was called from a timer's callback, and callbacks run one at a time, in due order: one that moves the clock would fire the timers it passes inside itself, its own among them. Fix: move the clock from the test, once the callback has returned (await what it completes, then clock.Advance(<yourWait>)).
```

### Clock past range

```text wrap
RunningClock.… would move the clock … ahead, past what its timestamps hold. Fix: move it ahead as far as the test's waits need, clock.Advance(<yourWait>).
```

### Drain role taken

```text wrap
The drains' role would be …, which LeveePostgresOptions.… names too, and a drain reads every scope's audit, which no other connection of the app's may. Fix: a role of its own for the drains, LeveePostgresOptions.DrainRole = "<yourDrainRole>".
```

### Inbound uncomposed

```text wrap
The inbound source … was driven by a test in a Host that doesn't compose Levee's inbound module, so nothing would poll or hold it. Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include="Levee.Inbound" />, and install it in the test's database with Modules = LeveeComposition.Modules on LeveePostgresOptions.
```

### Jobs behind

```text wrap
Oxbow's queue public.…job is at schema version …, and Levee's functions call what version 4 installs (…job_insert, …job_cancel, …job_retry), so a job couldn't be enqueued, cancelled or retried. Fix: as the owner, before the grants, what dotnet levee db schema --jobs prints (LeveeJobsSchema.Create()), which applies Oxbow's migrations past the version installed; where the app's own migrations install Oxbow's tables, in a new migration of the app's: migrationBuilder.Sql(LeveeJobsSchema.Create()).
```

### Jobs without guard

```text wrap
Jobs is set, but Oxbow's tables aren't held to who enqueues after Migrate. Fix: in the migration that installs them, after OxbowSchema.GetMigrations, what dotnet levee db jobs-guard prints.
```

### Jobs without tables

```text wrap
Jobs is set, but Oxbow's tables aren't there after Migrate. Fix: leave JobsSchema on, or install them in the app's migrations (OxbowSchema.GetMigrations, then what dotnet levee db jobs-guard prints).
```

### Postgres too old

```text wrap
… runs Postgres …, and Levee's schema needs 16 or later. Fix: name an image on Postgres 16 or later (postgres:17-alpine; with pgvector, pgvector/pgvector:pg17) where the fixture's comes from: its LeveePostgresOptions.Image where it sets one, else the app's <LeveeDevPostgresImage>, which dotnet levee dev runs too.
```

### Refusal internal

```text wrap
LeveeRefusals.Of(LeveeErrors.Internal) would make a bug's answer without its trace. Fix: LeveeRefusals.Internal(), or LeveeRefusals.Internal("<yourTrace>") where the test reads the trace back.
```

### Refusal unknown

```text wrap
LeveeRefusals.Of("…") names no code of Levee's an operation fails with, so it has no kind Levee answers it as. Fix: a code of LeveeErrors (LeveeErrors.ProviderUnavailable); the app's own codes are its own to make, Error.Forbidden("…", "<your message>").
```

### Resolver unanswered

```text wrap
… was resolved for a tenant's endpoint, and the test's resolver has no answer for it. Fix: resolver.Resolves("…", "<your-address>"), an address the endpoint's host would answer.
```

### Shared named database

```text wrap
Shared gives each start a database of its own, named by Levee.Testing, and Database names it "…". Fix: where the app's owner SQL needs that name, leave Shared off, for a container of the fixture's own; otherwise leave Database unset and name the database as current_database(): do $$ begin execute format('grant connect on database %I to …', current_database()); end $$.
```

### Socket hold unknown

```text wrap
No inbound source … holds a socket in this Host; those that do: …. Fix: name one registered with o.HeldBy<YourSocketPort>(<YourTerm>, "<your-socket-queue>"), <yourSocket>.HoldAsync("<your-source>", <yourConnection>, ct).
```

### Socket hold unstarted

```text wrap
… was held through a fake vendor socket before the Host it's registered in started, so there's no Host to hold it in. Fix: start the Host first (a WebApplicationFactory's Services or CreateClient()), then <yourSocket>.HoldAsync("…", <yourConnection>, ct).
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

### Wire endpoint unresolved

```text wrap
…'s wire is faked, and it sends to tenants' endpoints, whose every host is resolved as it connects: the test hasn't said what … resolves to. Fix: services.AddLeveeEndpointResolver().Resolves("…", "<your-public-address>"), beside the faked wire.
```

### Wire every time of nothing

```text wrap
…'s wire was told to give its last answer every time, and has none queued. Fix: queue the answer first, wire.Answers(...).EveryTime().
```

### Wire poll unknown

```text wrap
No source named … is polled in this Host; those that are: …. Fix: name the source as its AddLeveeInbound<TSource, TRecord>("<your-source>", ...) does, one with o.PolledBy<TPoll>(every) or o.PollFrom<TRoot>(...).
```

### Wire poll unstarted

```text wrap
… was polled through …'s wire before the Host it's faked in started, so there's no Host to poll in. Fix: start the Host first (a WebApplicationFactory's Services or CreateClient()), then <yourWire>.PollAsync("…", <yourConnection>, ct).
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

### After confirm

```text wrap
… asked to … with …'s OAuth grant for a connection after confirming a consent of it in the same operation, whose transaction holds the grant until it ends. Fix: confirm last, after the consent's read of who consented, and send from an operation of its own once the confirm has committed: a job the confirming write enqueues, await <yourJobs>.EnqueueAsync(new <YourSend>(<yourConnection>.Id), ct), or, for a person's consent for a holder, which enqueues nothing of the holder's, the holder's own next call.
```

### At parent level

```text wrap
… reached …'s OAuth grant for a connection at a parent's level (Level = ScopeLevel.Parent), where no partition's grant is kept. Fix: send it from an operation in the connection's own partition.
```

### Authorize unregistered

```text wrap
…'s consent was begun, and its AuthorizationCodeClient names no authorization endpoint for Levee to send the user to. Fix: make the client with it, new AuthorizationCodeClient(<yourSettings>.AuthorizeUrl, <yourSettings>.TokenUrl, <yourSettings>.ClientId, <yourSettings>.ClientSecret, <yourSettings>.RedirectUrl).
```

### Begin before saved

```text wrap
…'s consent was begun for …'s OAuth grant before the connection was saved, so no row names it yet. Fix: load the connection and begin from the operation that does, or flush the one it made first, await <yourFlush>.FlushAsync(ct).
```

### Begin outside a write

```text wrap
…'s consent was begun …, and its attempt is written in the operation's own transaction. Fix: begin it from the operation that starts connecting (Effects.Write), return await <yourAuthorizationCode>.BeginAsync(<yourConnection>.Grant, ct) through the adapter's port.
```

### Billed at parent level

```text wrap
… … is billed, and was sent from …, which runs at its caller's parent's level: a send is recorded under a partition's scope, and this has none, so it's refused before anything is sent. Fix: send it from the partition's write the route hands the work to, which records it under that partition.
```

### Billed handed twice

```text wrap
… … is billed, and a handler of the provider's sent one attempt of it to the vendor twice: each is a charge, and one send is recorded. Fix: send each attempt once from the provider's handlers (base.SendAsync once); Levee's retries are the ones that send again, and a billed send only after an attempt that failed before the wire.
```

### Billed outside operation

```text wrap
… … is billed, and is sent outside any operation's handler or long step (an access policy, an admission, a hosted loop, a Tool's own work, work a step left running or that ended with it): there's no operation or process for its record to be held to, so it's refused before anything is sent. Fix: send it from the handler of the operation that needs it, through its port, or from a process's long step's adapter (context.LongStepAsync) where the call runs for minutes; scheduled work is an operation a periodic job sends. A test of the adapter alone registers Levee.Testing's recorder, services.AddLeveeBilledSendRecorder(), and asserts what it recorded.
```

### Billed unrecordable

```text wrap
… … is billed, and was sent from … where nothing records it: Levee.EntityFrameworkCore isn't composed. Fix: compose the app's database with AddLeveePostgres<TContext>(), which records each billed send.
```

### Bytes of a change

```text wrap
… … acts …, and its read took the answer as bytes: what an action that changes the vendor answers is what it did, which the app is held to as one of the vendor's records. Fix: read it as one, reply.Read<YourVendorRecord>(); a document the vendor keeps is fetched by an action of its own, [ProviderAction("<your-action>", Acts.Reads)].
```

### Bytes of a stream

```text wrap
… … is streamed, and its read took the answer as bytes, which are read whole within the provider's cap. Fix: send it whole, SendAsync(<yourRequest>, reply => reply.Bytes("<your/media-type>"), ct).
```

### Call entered twice

```text wrap
… … was handed to Levee's retries twice, by a handler put before them: each is a run of attempts of its own, of one send under one record. Fix: send each request once from the handler (base.SendAsync once); Levee's retries are the ones that send again.
```

### Connection client from an exchange

```text wrap
… …'s exchange answered a connection's own client (ProviderCredential.ClientCredentials), which an exchange can't have a token for. Fix: send it WithCredential(ProviderCredential.ClientCredentials(<yourConnection>.<YourClient>)) itself, its provider registered with AddLeveeConnectionClientCredentials.
```

### Connection client missing

```text wrap
… … was sent with no connection, but …'s calls are each authenticated by a connection's own client. Fix: send it WithCredential(ProviderCredential.ClientCredentials(<yourConnection>.<YourClient>)), the connection the call is for.
```

### Connection client of another kind

```text wrap
… … was sent with a connection's client sealed as a …, but …'s registration reads its id and secret from a …. Fix: keep the connection's client as the … its registration names.
```

### Connection client unregistered

```text wrap
… … was sent with a connection's own client (ProviderCredential.ClientCredentials), but … has no token endpoint for one. Fix: register it where the provider is, .AddLeveeConnectionClientCredentials<YourSettings, YourClient>(s => s.TokenUrl, c => c.ClientId, c => c.Secret).
```

### Consent after disconnect

```text wrap
… took a consent for …'s OAuth grant for a connection after disconnecting it in the same operation, whose transaction holds the grant until it ends. Fix: take the consent in an operation of its own, the callback's, once the disconnect has committed.
```

### Consent for another row

```text wrap
… consents for … (Holders = Holders.Consent), and asked … to … for …'s OAuth grant, …: a person consenting for a holder begins, finishes and disconnects that holder's own grant alone. Fix: load the connection held by …, and begin its consent from it; a connection that isn't the holder's is consented to by its own caller, or managed (Holders = Holders.Any).
```

### Consent outside external

```text wrap
…'s consent was exchanged …: it spends the user's code at the vendor. Fix: exchange it from the handler of the callback's operation, declared Effects.External, through the adapter's port.
```

### Continue uninstalled

```text wrap
… confirmed …'s pending consent as continuing the one it replaces, and Levee's schema in … has no such confirm yet (0.22's migration hasn't run): nothing was confirmed. Fix: as the schema's owner, add a new migration (dotnet ef migrations add Levee022) whose Up is migrationBuilder.UpgradeLeveeSchema(…), then run the Tool; until then, ConfirmAsync(pending, ct).
```

### Continues another grant

```text wrap
…'s pending consent for … was confirmed as continuing a generation of another grant (another provider's, row's, or a grant made again on the row): a consent continues only the one it replaces on its own grant. Fix: pass the ConsentGeneration the app kept with this connection's account (ConsentGeneration.Parse of what it stored when it last confirmed or read it), or ConfirmAsync(pending, ct) where it kept none.
```

### Credential changed

```text wrap
… …'s per-call credential, in …, was changed by a handler of the provider's before it was sent: the vendor would authenticate another connection than its record names. Fix: authenticate an action that sends a credential per call by its ProviderCredential alone; a handler of the provider's leaves … as the request carries it, and adds it only where it's missing.
```

### Credential header propagated

```text wrap
…'s credential names …, a header .NET writes the current trace into, which Levee takes off every request before it leaves: the vendor would never read it. Fix: name the header the vendor reads the credential from, ProviderCredential.Header(<yourConnectionId>, "<Your-Header>", <yourKey>).
```

### Credential header twice

```text wrap
…'s credential names … twice: a header of the credential's has one value, the one it's held to. Fix: name each header once, ProviderCredential.Headers(<yourConnectionId>, ("<Your-Account-Header>", <yourAccountId>), ("<Your-Key-Header>", <yourKey>)).
```

### Credential held to endpoint

```text wrap
… … was sent with …'s credential, which is held to that connection's tenant's endpoint, …, and the send isn't to it. Fix: keep a credential sent to a vendor on a connection of its own, one with no TenantEndpoint.
```

### Credential in actions place

```text wrap
… … sends …'s credential in …, where the action sends its …: the vendor would read one, and the record name the other. Fix: send the credential where the vendor reads it, apart from the action's …; if the vendor reads its … there, name another place in [ProviderAction].
```

### Credential is connection

```text wrap
A credential's connection is named by the credential itself, which a billed send's record and the call's span would keep. Fix: name the connection by the id the app keeps the credential under: ProviderCredential.Bearer(<yourConnectionId>, <yourToken>).
```

### Credential of its own

```text wrap
… … carries a credential of its own beside its OAuth grant (an Authorization header by WithHeader): the grant's token is Levee's to send. Fix: send the request without it.
```

### Credential of its own

```text wrap
… … carries a credential of its own (WithCredential, or an Authorization header by WithHeader), and … authenticates by client credentials: its token is Levee's to send. Fix: send the request without it.
```

### Credential path unplaced

```text wrap
… … sends …'s credential in the path, and its path doesn't name {credential} once, before any query: the key would go nowhere, or twice. Fix: name the segment the vendor reads the key from in the action's path, once, ProviderRequest.Get($"{ProviderCredential.InPath}/<your-path>").WithCredential(ProviderCredential.Path(<yourConnectionId>, <yourKey>)).
```

### Credential placeholder unfilled

```text wrap
… …'s path names {credential}, and it's sent with no credential in the path to put there: the placeholder would reach the vendor as it's written. Fix: send the key the vendor reads there as ProviderCredential.Path(<yourConnectionId>, <yourKey>), WithCredential(<yourCredential>); a segment that isn't a credential is written as it is.
```

### Credential set by hand

```text wrap
… … sets … by hand and sends its per-call credential there too: the vendor would read one, and the record name the other's connection. Fix: take the … set by hand off; WithCredential(<yourCredential>) sends it.
```

### Credential twice

```text wrap
A request was given …'s credential after …'s: a request is authenticated by one connection, the one its billed send's record names. Fix: send it WithCredential(<yourCredential>) once, the connection chosen for this call.
```

### Disconnect outside a write

```text wrap
…'s grant was disconnected …, and a disconnect is written in the operation's own transaction. Fix: disconnect it from an operation that writes (Effects.Write), the one that replaces the connection's grant or removes the connection.
```

### Drop sdk

```text wrap
… … is sent through its vendor's SDK, and … is dropped in Development (Dev = DevUses.Drop): the SDK reads its answer itself, and no answer Levee makes up is one it's held to read as sent. Fix: answer it with a stand-in, the SDK's answer as its vendor writes it (StandInAnswer.Body), or choose DevUses.Off or DevUses.Local.
```

### Elsewhere

```text wrap
A billed send's record would be written somewhere else than the operation's own transaction is (…): the record goes where the operation's data is, so nothing is sent. Fix: name the app's host, database, role and search path in its connection string, not a physical connection initializer or a list of hosts, so a connection made from it reaches what the operation's does.
```

### Endpoint credential unheld

```text wrap
… … was sent to …'s endpoint with …, which isn't held to it: a tenant who changed where the endpoint points would be handed it. Fix: keep the endpoint's credential on the same row as the endpoint, a [Credential] Sealed<YourSecret>, and send WithCredential(ProviderCredential.Signed([<yourConnection>.<YourSecret>], s => s.<YourSecretMember>)) or ProviderCredential.Bearer(<yourConnection>.<YourSecret>, s => s.<YourSecretMember>).
```

### Endpoint from no row

```text wrap
… … was sent to a tenant's endpoint read from no row (a query that selected the column alone). Fix: load the connection that keeps it (await <yourConnections>.FindAsync(<yourConnectionId>, ct)) and send to its endpoint.
```

### Endpoint header added

```text wrap
… … was sent to a tenant's endpoint with …, which its action didn't send (a default header of its client, a handler's): nothing of the platform's goes to a host the tenant chose. Fix: send what the endpoint reads from the action itself, WithHeader("<Your-Header>", <yourValue>), and configure nothing on its client.
```

### Endpoint moved

```text wrap
…'s token endpoint is registered at …, and its client would send to …: a configuration of its named client after AddLeveeClientCredentials moved it, and the client's secret would go there. Fix: set the token endpoint once, in the settings the ClientCredentials are made from, and configure no base address of its client.
```

### Endpoint outside its operation

```text wrap
… … was sent to …'s endpoint outside the operation that loaded it (kept past its operation, carried into another). Fix: load the connection in the operation that sends, and pass its endpoint down the port within that operation's handler.
```

### Endpoint queried

```text wrap
… … was sent to a tenant's endpoint with …, which would add to the endpoint's own query: a tenant's endpoint is its URL, whole. Fix: send what the action adds in its body or a header, WithHeader("<Your-Header>", <yourValue>).
```

### Endpoint to vendor

```text wrap
… … was sent to a tenant's endpoint, and … is registered for its vendor's own address: what a vendor's registration authenticates would go to a host the tenant chose. Fix: register the client that sends to tenants' endpoints on its own, services.AddLeveeEndpointProvider<YourEndpointClient>(), and send the endpoint through it.
```

### Endpoint transport unheld

```text wrap
… sends to tenants' endpoints, and …: each connection to a tenant's host is Levee's own, made to an address it vetted, carrying nothing of the platform's. Fix: configure nothing on its client (no ConfigurePrimaryHttpMessageHandler, AddHttpMessageHandler, proxy, certificate or cookie); a test fakes its wire with services.AddLeveeVendorWire("<your-provider>") and services.AddLeveeEndpointResolver() (Levee.Testing).
```

### Endpoint unsaved

```text wrap
… … was sent to a tenant's endpoint that hasn't been saved, so it names no row. Fix: send it from a job the operation that sets it enqueues (<yourJobs>.EnqueueAsync(new <YourFirstSend>(<yourConnection>.Id), null, ct)), which loads the connection once it has committed.
```

### Endpoint where it was set

```text wrap
… … was sent to …'s endpoint in the operation that set it, which may still roll back. Fix: send it from a job the operation enqueues (<yourJobs>.EnqueueAsync(new <YourFirstSend>(<yourConnection>.Id), null, ct)), which loads the connection once it has committed.
```

### Exchange had none

```text wrap
… …'s credential exchange answered success with no credential: there's nothing to authenticate the send with. Fix: answer the connection's credential, ProviderCredential.Bearer(<yourConnectionId>, <yourToken>), or the failure that kept it from being had.
```

### Forget from read

```text wrap
… forgets …'s kept answers from a read: a forget is a write, committed with the operation's. Fix: forget from the handler of an operation that writes.
```

### Forget unreached

```text wrap
… forgets …'s kept answers shared across scopes, …, and its operation reaches only its own scope's. Fix: ….
```

### Grant before saved

```text wrap
… … was handed …'s OAuth grant before it was saved, so no row names it yet. Fix: make the connection in an operation of its own (the consent's start), and consent and send from the operations that load it after it commits.
```

### Grant holder changed

```text wrap
….…, an OAuth grant, was saved with its row given another holder (…), and its tokens are sealed under the holder that consented, so they'd open for no one. Fix: disconnect it in the same operation first, await <yourAuthorizationCode>.DisconnectAsync(<yourConnection>.Grant, ct), give the row its holder, and have that holder consent again.
```

### Grant kept elsewhere

```text wrap
… reached …'s OAuth grant on … from scope '…', and the grant is kept under the scope its row was first consented in, spelled another way. Fix: name the operation's scope as the row's owner column holds it.
```

### Grant left connected

```text wrap
….…, an OAuth grant, was … without being disconnected, so a node that loaded the connection before would still send with its consent. Fix: disconnect it in the same operation first, await <yourAuthorizationCode>.DisconnectAsync(<yourConnection>.Grant, ct), through the adapter's port.
```

### Grant missing

```text wrap
… … carries no OAuth grant, and … authenticates by its users' grants. Fix: send it WithCredential(ProviderCredential.Granted(<yourConnection>.Grant)), the connection loaded by the operation that sends.
```

### Grant on unisolated root

```text wrap
… reached …'s OAuth grant on …, whose table isn't isolated by scope or by partition, and a user's consent is kept on a row one scope, or one partition, owns and writes: a partition's read-only table (EnableScopePartitionReadOnly) is the platform's to write, so it keeps none. Fix: keep the connection on a root isolated by EnableScopeIsolation or EnableScopePartitionIsolation.
```

### Grant outside its operation

```text wrap
… … was handed the OAuth grant of … outside the operation that loaded it. Fix: load the connection in the operation that sends, and hand its Grant down the port as it is.
```

### Grant stood in

```text wrap
… … is sent under a connection's OAuth grant, and Development answers … itself (…): the grant's token would be refreshed at the vendor first, spending a real refresh token for a send that never leaves. Fix: say what it uses instead, [Provider("…", Dev = DevUses.Sandbox)], or DevUses.Real with Because = "<why>"; a test fakes its wire, services.AddLeveeVendorWire("…").
```

### Grant unregistered

```text wrap
… … carries an OAuth grant, and … isn't registered to send with one. Fix: register it .AddLeveeAuthorizationCode<YourSettings>(s => new AuthorizationCodeClient(...)) on what AddLeveeProvider returns.
```

### Grant where it was made

```text wrap
… … was handed the OAuth grant of … in the operation that made it, which may still roll back. Fix: consent and send from an operation that loads the connection after this one commits.
```

### Handed twice

```text wrap
… … is never sent again once it may have reached the vendor, and a handler of the provider's sent one attempt of it to the vendor twice: nothing holds the vendor to acting on it once (no key, or what it carries spent by the first). Fix: send each attempt once from the provider's handlers (base.SendAsync once); Levee's retries send it again only after an attempt that failed before the wire.
```

### Identity not a read

```text wrap
….… reads who consented (ReadsWhoConsented = true) and acts as Acts.…, and a pending consent's token is sent only to a read, before the app decides on it. Fix: [ProviderAction("<your-action>", Acts.Reads, ReadsWhoConsented = true)] on the vendor's read of its own user.
```

### Kept by another overload

```text wrap
… … keeps its answer, and …. Fix: send it with a read that keeps: ….
```

### Kept keep for unkept

```text wrap
… … reads its answer with KeepFor, and isn't marked to keep it (LEVEE291). Fix: [ProviderAction("…", Acts.Reads, Keeps = true)], or answer without KeepFor.
```

### Kept open body

```text wrap
… … keeps its answer, and its body, …, is …: whether it holds a secret, which its key would be made of, can't be told from its type (LEVEE292). Fix: send a vendor's record whose every member is a sealed record or a value, or take Keeps = true off.
```

### Kept read captures

```text wrap
… … keeps its answer, and its read captures …: an answer kept from one call's read is every later call's, so what the read made of one caller would be answered to the next (LEVEE291). Fix: make the read static (static reply => reply.Status switch { ... }), and map what's the caller's after SendAsync.
```

### Kept secret body

```text wrap
… … keeps its answer, and its body, …, holds a secret at …: its key would be made of it (LEVEE292). Fix: send a secret only as the action's credential (WithCredential), or take Keeps = true off.
```

### Kept unkeyable

```text wrap
… … keeps its answer, and is sent with …: a kept answer stands for an account Levee names without its secret. Fix: ….
```

### Kept unstored

```text wrap
… … keeps its answer, and nothing registered here keeps it: …. Fix: compose the app with its store, AddLeveePostgres<YourDbContext>(...); in a test of an adapter alone, register its wire, services.AddLeveeVendorWire("…").
```

### Key header set by hand

```text wrap
… … sends its key in …, and was sent with that header set by WithHeader: a key has one value, the one it's held to. Fix: send the key WithIdempotencyKey(...) alone.
```

### Key member in document

```text wrap
… … sends its key in its body's member …, and its body is a document's bytes or parts (ProviderContent), which has no member to carry it: every send would be a new act at the vendor. Fix: send the key where the vendor reads it for an upload, [ProviderAction("…", Acts.ByKey, KeyHeader = "<Your-Key-Header>")] or KeyQuery = "<your_key_parameter>".
```

### Key member unheld

```text wrap
… … sends its key in its body's member …, and its body …: the vendor holds it to the key it reads there, so every send would be a new act, or another's. Fix: put the key the action is handed in the body's … too, as the wire names it, ProviderRequest.Post("<your-path>", new <YourRequest>(<yourFields>, <yourSendId>)).WithIdempotencyKey(<yourSendId>).
```

### Key missing

```text wrap
… … is held to its key, and was sent with none: every send of it (a retry, a job's, a run after a crash) would be a new act at the vendor. Fix: send it WithIdempotencyKey(sendId), the send id taken from what the operation was asked (its job's input), the same on every run.
```

### Key missing

```text wrap
… … is held to its key, and its SDK call was sent with none: every send of it (a retry, a job's, a run after a crash) would be a new act at the vendor. Fix: hand Levee the send id, and the SDK the key its call is handed as its idempotency key, <yourClient>.SendAsync<YourSdkResult>(async (key, t) => await <yourSdkCall>(key, t), <yourSendId>, ct), the send id taken from what the operation was asked (its job's input).
```

### Key moved

```text wrap
… … is addressed to …, and its key goes only to the address its registration made, …: a configuration of the client after its registration's moved it. Fix: set the address in AddLeveeProvider's own configure, or the settings record it reads, never on the client after.
```

### Key query set by hand

```text wrap
… … sends its key in the query's …, and was sent with … set by WithQuery or written into its path's query: a key has one value, the one it's held to. Fix: take … off the path and WithQuery, and send the key WithIdempotencyKey(...) alone: Levee puts it in the query.
```

### Key taken

```text wrap
… … carries the provider's key in …, and the request has it already (a handler's, or the action's own WithHeader or WithQuery): the vendor would read two. Fix: take the provider's key off what the handler or the action sets; it goes on every send that reaches the vendor.
```

### Key unexpected

```text wrap
… … acts …, and was sent with an idempotency key, which it has no place for. Fix: if the vendor holds it to the key, declare it [ProviderAction(..., Acts.ByKey)]; otherwise send no key.
```

### No answer

```text wrap
… … has no answer in …: either it's a delivery, answered by its capture, and none answered it, or it's another Levee platform's operation the stand-in doesn't answer. Fix: map the delivery where its provider is registered, or answer the action in the stand-in.
```

### No keyring

```text wrap
… … is keyed, and its key is made under the installation's secret, which nothing registered here reads, so it isn't sent. Fix: compose the app with its store, AddLeveePostgres<YourDbContext>(...); in a test of an adapter alone, register its wire, services.AddLeveeVendorWire("…").
```

### No stand in

```text wrap
… is answered by a stand-in in Development, and … has none…, nor anything recorded for this request. Fix: declare one beside it, [StandIn(typeof(…))] internal sealed class …StandIn : I…StandIn, a member per action; or say what it uses instead, [Provider("…", Dev = DevUses.Sandbox)] (Local, Off, Drop, or Real with Because = "<why>").
```

### No unit

```text wrap
… reached …'s OAuth grant for a connection from where no unit of work keeps it (a subscription's). Fix: send it from an operation's handler, declared Effects.External.
```

### No unit

```text wrap
… … is billed, and was sent from …'s handler, which runs in no unit of work Levee records beside (a subscription's). Fix: send it from an operation's handler: a subscription reads, and a lookup it needs is an operation it sends.
```

### No unit

```text wrap
… sends or forgets a kept action outside a unit of work, which its answers' tokens are read beside and forgotten in. Fix: send it from an operation's handler, through the port its adapter implements.
```

### Nothing recorded

```text wrap
… …'s stand-in answers what was recorded (Vendor.Recorded()), and nothing is recorded for this request. Fix: record it once, with a development credential: dotnet levee dev --record …, then send it; or answer it in the stand-in, a value or a Vendor failure.
```

### Once

```text wrap
… … acts once (Acts.Once), and its SDK call was made without the read that says whether an earlier send of its key landed: a run after a lost answer would send it again blind. Fix: hand Levee the send id and that read, <yourClient>.SendAsync<YourSdkResult>(async t => await <yourSdkCall>(t), <yourSendId>, ct => <yourLandedRead>(<yourSendId>, ct), ct), the read answering Landing<YourSdkResult>.Unknown where the vendor can't tell; if the SDK sends the vendor's idempotency key, declare it [ProviderAction("…", Acts.ByKey)] instead, <yourClient>.SendAsync<YourSdkResult>(async (key, t) => await <yourSdkCall>(key, t), <yourSendId>, ct).
```

### Once handed twice

```text wrap
… … acts once, and a handler of the provider's sent one attempt of it to the vendor twice: the vendor acts on each, and the marker holds one. Fix: send each attempt once from the provider's handlers (base.SendAsync once).
```

### Once unprobed

```text wrap
… … acts once (Acts.Once), and was sent without the read that says whether an earlier send of its key landed: a run after a lost answer would send it again blind. Fix: send it with its read, SendAsync(ProviderRequest.Post("<your-path>", <yourBody>).WithIdempotencyKey(<yourSendId>), ct => <yourLandedRead>(<yourSendId>, ct), ct).
```

### Once unrecordable

```text wrap
… … acts once, and was sent from …'s handler where nothing keeps its marker: Levee.EntityFrameworkCore isn't composed. Fix: compose the app's database with AddLeveePostgres<TContext>(); a test of the adapter alone registers services.AddLeveeOnceRecorder() (Levee.Testing).
```

### Origin moved

```text wrap
…'s token endpoint was at … as the Host started, and its settings now put it at …: the client's secret and every user's code and refresh token would go there. Fix: keep the token endpoint's origin as the Host started with it, and restart the Host to move it.
```

### Path to endpoint provider

```text wrap
… … was sent to a path, and … sends only to tenants' endpoints. Fix: send it to the endpoint on the connection the operation loaded, ProviderRequest.Post(<yourConnection>.Endpoint, <yourBody>).
```

### Pending decided twice

```text wrap
…'s pending consent for … was confirmed after it was …: a pending consent is decided on once. Fix: confirm or reject it once, in the handler that finished it.
```

### Pending elsewhere

```text wrap
… … was handed …'s pending consent outside the operation that finished it. Fix: read who consented, then confirm or reject it, in the handler that called FinishPendingAsync; keep what you learned, never the pending consent.
```

### Pending of another

```text wrap
… … was sent with the token of …'s pending consent at …, which is another provider's grant. Fix: read who consented with …'s own action, or a provider sharing its grant (AddLeveeGrantOf<YourOwnerApi>()).
```

### Pending outside a write

```text wrap
…'s pending consent was finished or decided on from …, which doesn't declare Effects.Write, and its confirm commits with the operation's own write. Fix: declare the callback's operation Effects = Effects.Write | Effects.External, and finish, confirm and reject in its handler.
```

### Pending read twice

```text wrap
… … was sent with the token of …'s pending consent, and …: each read of who consented is sent once, before the app decides on it. Fix: send each read once, keep what it answered, and confirm or reject after them.
```

### Pending required

```text wrap
… consents for a holder (Holders = Holders.Consent), and finished …'s consent with …, which keeps what the vendor answered at once: a holder's consent is the app's to confirm before anything is sent under it. Fix: finish it pending, var pending = await <yourAuthorizationCode>.FinishPendingAsync(<yourCallback>, ct), then await <yourAuthorizationCode>.ConfirmAsync(pending, ct) in the same handler once the app has checked it.
```

### Pending to another action

```text wrap
… … was sent with the token of …'s pending consent, which goes only to the reads of who consented. Fix: mark each such read [ProviderAction("<your-action>", Acts.Reads, ReadsWhoConsented = true)] and send the pending consent with them alone; send everything else once it's confirmed.
```

### Platform

```text wrap
… reached …'s OAuth grant for a connection, but it's a platform operation, whose scope is every tenant's, and a grant is kept in one scope. Fix: send it from an operation in the connection's own scope (an IScopedOperation whose ScopeKey is the connection's tenant), or Unscoped = true for a connection no tenant owns.
```

### Platform read

```text wrap
… … reads or asks for its answer as a Levee operation's (…), and … isn't declared another Levee platform, so nothing says its wire is the contract's. Fix: where it is one, [Provider("…", Platform = true)], its client written by dotnet levee connect <YourPlatform>; a vendor's answer is one of its records, reply.Read<YourRecord>().
```

### Platform unheld

```text wrap
… … reads its answer with …, which holds the platform to nothing of its own: … Fix: read it as the operation's contract has it (a positional record, a list or a scalar), as dotnet levee connect <YourPlatform> writes it.
```

### Platforms unheld across scopes

```text wrap
… … carries …'s credential, from a table whose policy …'s snapshot showed only the platform writes, but … read it held to a member or a parent, in a snapshot taken before its own lock on that table, and no read it was sent under held the table there since before then: …, the read kept AcrossScopes it's sent under, holds it only through its own connection settings and database, and … read elsewhere, so the policy may have changed in between, and it's refused before anything is sent. Fix: read the credential through the same connection settings as …, or in … itself or a Platform = true read it sends, which hold the table as they prove it.
```

### Primary propagates

```text wrap
…'s primary handler is an HttpClientHandler, which writes the current trace and its baggage (a caller's among them) into every request to the vendor, by .NET's propagator for the whole process, and can't be told not to for one client. Fix: configure it as a SocketsHttpHandler, ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { <YourSettings> }): a client certificate goes in its SslOptions, a proxy in its Proxy.
```

### Probed not once

```text wrap
… … acts …, and was sent with a read of whether it landed, which only an Acts.Once action is sent with. Fix: send it SendAsync(<yourRequest>, ct); if the vendor holds it to no key, declare it [ProviderAction("…", Acts.Once)].
```

### Reached transport

```text wrap
… is answered in Development without its vendor, and a send of it reached its transport, which sends nothing: it's refused. Fix: none in the app; report it, with the send's trace, as a bug of Levee's.
```

### Read outside operation

```text wrap
IBilledSends is read outside any operation (its handler or an admission's check), where no scope holds what it reads: an admission's ListsAsync is no operation's. Fix: read it in an operation's handler, or an IAdmission's AdmitAsync of it: a tenant's reads its own sends, a platform operation's every scope's.
```

### Reserved for signing

```text wrap
… … is signed, and sends its … in …, a header its signature takes. Fix: name another header the vendor reads it from, or, for a signed action's idempotency key, KeyHeader = "webhook-id", which carries both.
```

### Resource moved

```text wrap
… … would carry its client-credentials token to …, and … is registered at …: a configuration of its named client after AddLeveeProvider moved it, and the token would go there. Fix: set the provider's base address once, where AddLeveeProvider is, and configure no base address of its client after.
```

### Send id header set by hand

```text wrap
… … sends its send id in …, and was sent with that header set by WithHeader: the id is the one its record is kept under. Fix: take the WithHeader off; Levee sends the id.
```

### Sent again

```text wrap
… …'s SDK sent a second request in one call of the action, which isn't sent: a call is one send of its action, and Levee's retries are its attempts, so an SDK's own retry would send it again past what the action declares. Fix: set the SDK's own retries off (AWS: MaxErrorRetry = 0); an operation the SDK sends in several requests is one action per request.
```

### Sent from discard

```text wrap
… … …, and is sent from a job's discard (…): a discard records what became of its job, and what it does is its own unit's, so its record covers all of it. Fix: send nothing to a vendor from a discard; what the vendor must be told is a job of its own the discard's handler enqueues.
```

### Sent from filter

```text wrap
… … was sent from …'s filter: a filter decides before its delivery is kept, so it reaches no vendor, a lookup or a billed read included, and the delivery is kept. Fix: decide from the record or a read of the app's own data, await arrival.ReadAsync(new <YourLookup>(<YourArguments>), ct); ask the vendor from an operation the source's DeliverAsync sends once it's kept.
```

### Sent outside its attempt

```text wrap
… … was handed to the wire by a handler of the provider's after its attempt ended (a send it started and didn't await, or one it kept and sent later): the call's answer, record and retries are its attempts', and one sent past them reaches the vendor unrecorded and untimed. Fix: await base.SendAsync(request, cancellationToken) within the handler's SendAsync, and send nothing of the request after it returns.
```

### Sent synchronously

```text wrap
… … was sent synchronously through the provider's handlers (base.Send, or HttpClient.Send): a provider's sends are asynchronous, held at the wire as each attempt leaves. Fix: send it with await base.SendAsync(request, cancellationToken) from the handler, or the action's SendAsync.
```

### Signed by an unmarked member

```text wrap
A send was signed by ….…, which isn't marked a secret, so it would print. Fix: mark it on the record, [Credential] public sealed partial record …([property: Secret] string …);
```

### Signed header by hand

```text wrap
… … is signed, and was sent with … set by WithHeader: Levee sets each of a signed send's webhook-id, webhook-timestamp and webhook-signature. Fix: take the WithHeader off; a write's webhook-id is its key, WithIdempotencyKey(<yourSendId>).
```

### Signed id changed

```text wrap
… …'s webhook-id was changed by a handler of the provider's before it was sent: the tenant deduplicates on it, so each attempt would be another delivery. Fix: leave webhook-id as Levee sets it; a handler of the provider's never touches a signed send's headers.
```

### Signed unkeyed write

```text wrap
… … is signed and acts …: a signed write's webhook-id is the id the tenant deduplicates on, so it's the action's key, the same on every send of one act. Fix: declare it [ProviderAction("…", Acts.ByKey)] and send WithIdempotencyKey(<yourSendId>), the send id the operation that decided to send made.
```

### Stand in twice

```text wrap
… has two classes for …: … and another. Fix: keep one; a second answer is a scenario of its own, [StandIn(typeof(…), Scenario = "<your-scenario>")].
```

### Stream dropped

```text wrap
… …'s read opened its answer's events and answered something else: nothing reads them, and the call can't end as they do. Fix: answer what reply.Events(...) answers, and map its events in the adapter, outside the read: (await <yourApi>.<YourAction>(<yourArguments>, ct)).Map(stream => stream.Select(<yourMapping>)).
```

### Stream sent again

```text wrap
… …'s answer is streamed, and was sent to the vendor again after its first bytes arrived: the vendor has begun answering it, and would take the second as a request of its own. Fix: send each attempt once from the provider's handlers (base.SendAsync once); a streamed answer that opened is never sent again, by Levee's retries or after its credential is refused.
```

### Taken key other

```text wrap
… … is held to its key, and the request its vendor's SDK built carries another in … than the key it's sent under: a key the SDK made per call is a new act on every run, and the send id itself isn't the key the vendor is sent. Fix: hand the SDK the key its call is handed, <yourClient>.SendAsync<YourSdkResult>(async (key, t) => await <yourSdkCall>(key, t), <yourSendId>, ct), the send id taken from what the operation was asked.
```

### Tenants sent across scopes

```text wrap
… … carries … and was sent under …, a read kept AcrossScopes: its answer would be kept for every tenant, and a tenant's credential answers for that tenant alone, so it's refused before anything is sent. Fix: send it with the provider's own credential, as its registration authenticates it, or with one sealed on a connection the platform holds, its table migrationBuilder.ShareAcrossScopes("<your_table>"); or take AcrossScopes off …, so each scope's caller is answered its own.
```

### Token changed

```text wrap
… …'s client-credentials token was changed or added to by a handler of the provider's before it was sent: the token is Levee's. Fix: take the authentication handler off the provider's registration; AddLeveeClientCredentials sends its token.
```

### Transport unheld

```text wrap
…'s exchanges went through …, which isn't Levee's own transport for a token endpoint: one that reuses a connection, or answers a challenge, may write a refresh token twice. Fix: leave the token endpoint's transport to Levee; a test fakes it with AddLeveeVendorWire("…").
```

### Unacknowledged

```text wrap
… …'s record, send …, wasn't acknowledged by the database, so it isn't sent: something between Levee and its writer answered for it. Fix: let nothing intercept Levee's billed-send writer (levee_billed_send_begin), and run Levee's schema and grants as released.
```

### Undeclared

```text wrap
…'s SDK sent a … request outside any of its typed client's actions: nothing declares what it does at the vendor, and it isn't sent. Fix: make each SDK call in an action of its typed client, [ProviderAction("<your-action>", Acts.Reads)] (or Acts.Idempotently, Acts.ByKey, Acts.Once) public Task<Result<YourSdkResult>> <YourActionAsync>(CancellationToken ct) => <yourClient>.SendAsync<YourSdkResult>(async t => await <yourSdkCall>(t), ct); enumerate an SDK's paginator inside the action, and make an operation the SDK sends in several requests one action per request.
```

## Webhooks

### Admin uninstalled

```text wrap
… administers tenants' webhooks, and the installed webhooks module is from before 0.18.0, which has no staff functions. Fix: as the owner, run LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs, then the grants, before the Hosts start.
```

### Webhook delivery unset

```text wrap
… asked IWebhooks to subscribe an endpoint, and the app declares no operation that delivers to one, so nothing recorded for it would be sent. Fix: o.Webhooks(w => w.Deliver(d => new <YourDeliverWebhook>(d.Delivery, d.Scope))), its handler returning await <yourWebhooks>.SendAsync(operation.Delivery, ct).
```

### Webhook sent elsewhere

```text wrap
… asked IWebhooks to send a delivery, and only …, run by Levee's webhooks job for the delivery it was made for, sends one. Fix: send nothing from …; a tenant resends a delivery with IWebhooks.ReplayAsync(<yourDelivery>) from a write of its scope.
```

### Webhooks cached

```text wrap
… asked IWebhooks for … from a [Cached] read, and Levee's job changes them with no write of the tenant's, so a kept answer would outlive them. Fix: take [Cached] off the read.
```

### Webhooks outside handler

```text wrap
IWebhooks was asked to … outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to the scope. Fix: ask it in the handler of the scope's operation, awaited before it returns.
```

### Webhooks outside scope

```text wrap
… asked IWebhooks to … …: a tenant's webhooks are its scope's. Fix: ….
```

### Webhooks uncomposed

```text wrap
… …, and the app doesn't compose Levee's webhooks. Fix: reference Levee.Webhooks from the Adapter project that declares the app's context (<PackageReference Include="Levee.Webhooks" />), which the Tool installs with LeveeSchema.Modules(LeveeComposition.Modules), and declare its delivery, o.Webhooks(w => w.Deliver(d => new <YourDeliverWebhook>(d.Delivery, d.Scope))).
```

## Webs

### Image not built

```text wrap
<Picture> is given …, which isn't in the web's built images (…), so it has no file to show. Fix: publish the web again with dotnet publish, whose Vite build makes every component image of the web and the Web projects it references, and deploy wwwroot/dist whole; an image is named only by its component's generated member (<YourComponent>.Images.<YourImage>), never made by hand.
```

### Region rendered with content

```text wrap
<HxRegion> showing … is given Rendered and content: its first paint is its fragment, rendered with the page, so the content would never show. Fix: give it no content, <HxRegion Get="@<YourFragment>.For(<YourRouteValues>)" Rendered="true" />; or drop Rendered, and the content is its first paint; LEVEE179 refuses this in the build.
```
