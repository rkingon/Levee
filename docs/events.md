# Product events

Every operation the dispatcher runs is a product event, with nothing tracked by hand: a screen nobody remembered to
instrument is counted anyway, and an event can't fire for a write that rolled back. Levee emits correct, redacted facts to
a drain and knows nothing downstream: funnels, destinations, identity resolution and consent are the receiver's.

```csharp
// Composition: drains run on Oxbow, so they hang off AddLeveeOxbow
services.AddLeveeOxbow(o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 })
    .AddLeveeJobs()
    .AddLeveeEvents("warehouse", EventsFrom.Beginning, sp => new MyObjectStoreDrain(...), o =>
    {
        o.ConnectionString = configuration["Events:Drain"];   // the drain role's, never the app's
        o.Interval = TimeSpan.FromSeconds(5);                 // with BatchSize and ObservedFlush: the latency downstream sees
    });
```

`IEventDrain.DeliverAsync(EventBatch batch, CancellationToken ct)` is the one hook. `JsonLinesEventDrain(directory)` is the
reference implementation: a file per batch, for development and tests. A drain's committed and observed batches are delivered independently,
so it may be called for both at once.

## Two sources, one shape

| `source` | Where it's read | What it holds | Guarantee |
|---|---|---|---|
| `committed` | the audit (`levee_audit`), written in the write's own transaction | every write that committed, and the events its handler tracked | complete: none lost, none invented, replayable from any point |
| `observed` | a buffer in the process | reads, refusals, failures, cancels, a stream's opening and close | best effort: a crash loses the buffer's tail |

The committed half is the analytics half: ten updates are ten records are ten events, intermediate states included, which
a sync of the tables (reverse ETL) never sees. The observed half is telemetry-grade: what it loses is counted, never
hidden (`events.dropped`, below), but it can be lost. `source` says which a fact is, so a report that must be exact reads
`committed` alone.

A write that committed is read from its audit record and is never observed as well; one answered from its idempotency key
did nothing new and is neither. A write that didn't commit has no record, so it's observed.

Product events are facts about operations, so an HTTP request isn't one: an operation sent over `MapLeveeOperations`
carries its route template and the status it was answered with on its own event, beside `entry: http`, and a request that
never reached the dispatcher (unauthenticated, an unknown operation, a body that won't bind) is telemetry, not an event.
Pageviews are the pages' own, once Levee serves them.

## The shape

| Field | |
|---|---|
| `event_id` | The dedupe key: a committed operation's audit id; the `n`th event its handler tracked, `{id}:{n}`; a new UUIDv7 for an observed fact. |
| `source` | `committed` or `observed`. |
| `kind` | `operation`, `custom` (declared by the app), `subscription.open`, `subscription.close`, `events.dropped`. |
| `event` | What it's called downstream: the operation's catalog name or its `[ProductEvent("...")]`; a declared event's name. |
| `at` | When: the transaction's time for a committed one, the call's start for an observed one. |
| `operation` | The catalog name of the operation that ran, or that a declared event was tracked in. |
| `scope`, `subject` | Where it ran, and the principal's subject: a surrogate id. |
| `subject_kind` | `user`, `anonymous`, `system` or `operator`: `Principal.Kind`. An app's staff principal overrides it with `SubjectKind.Operator`. |
| `credential` | How the principal was established: `none`, `session`, `api_key` or `token` (`Principal.Credential`, a `CredentialKind`), null where the app doesn't say. A closed set, so it means the same in every app: no proof; a person's interactive session; a key issued to a client or a tenant; a token an identity provider or a link minted. A job's or a process's is its enqueuer's, kept with it as it's enqueued, whoever it runs as; neither `JobPrincipal` nor `IJobPrincipals` decides it, and `entry` says it came by `job`. |
| `entry` | What dispatched it: `http`, `mcp`, `job`, `process`, `operation` (another's handler), `subscription` (a stream's handler), `check`, `app` (the app's own code). |
| `outcome` | `ok`, `refused` (the platform said no: a policy, an admission, validation, a conflict, the handler's declared error), `failed` (a bug, the store unavailable), `cancelled`. |
| `error_kind`, `error_code` | When it didn't end `ok`. |
| `input`, `result` | Redacted. A committed write's result is its audit record's; a read's is observed. |
| `properties` | A declared event's members, redacted; an `events.dropped`'s `count`. |
| `aggregates` | The aggregates a committed write saved: `schema`, `table`, `id`, `version_from`, `version_to`. |
| `trace_id` | The call's trace. |
| `duration_ms` | How long an observed call took. |
| `http` | For an operation sent over Levee's own endpoints: `route` (the template, never the path), `method`, `status`. |
| `app_version` | The release that wrote it (`LeveeOptions.AppVersion`, the entry assembly's version by default), kept on the audit record as a fact of when it happened: it's the event's schema version, so a consumer reading an old event knows the contract it was written under after that contract has changed. |
| `ui` | Reserved, null: the page and element a request came from, once Levee serves pages. |

It maps onto Segment's spec without a Segment drain in Levee: `event_id` is `messageId`, `subject` `userId`, `scope`
`groupId`, `event` `event`.

## Declaring your own

What the operation itself doesn't say (a first invoice sent, a trial converted) is a declared event: a record in
Contracts, tracked from the handler.

```csharp
// Contracts
[ProductEvent("First Invoice Sent")]
public sealed record FirstInvoiceSent(Guid Invoice, [property: Personal] string Customer, int Lines);

// Application
context.Track(new FirstInvoiceSent(invoice.Id, invoice.Customer, invoice.Lines.Count));
```

In a write it's stored on the audit record (`events`) and commits with it, so a rollback sends nothing; in a read it's
observed once the read succeeds. Its type is what makes it one: a name and a bag of properties (`Track("x", new {...})`)
would compile with a typo and couldn't be redacted, so there's no such overload, and LEVEE119 refuses tracking anything but
a `[ProductEvent]` record, a malformed one, and comparing an event's `Operation` or `Event` to a string. The catalog lists
declared events, and `dotnet levee diff` holds a change to one as it holds an operation's result: a removed or renamed
event, or a member removed without `[Retired]`, strands what's downstream.

On an operation, `[ProductEvent("Invoice Created")]` names its events, and `[ProductEvent(Ignore = true)]` leaves them out
altogether, for a poll or a history read that would drown the rest.

## In the catalog

Every operation is a product event under its catalog name, and a `[ProductEvent]` record in Contracts is an event of the
app's own, tracked from a handler (LEVEE119). Downstream, a report is keyed by an event's name and reads its members, so the
catalog publishes both, and `diff` holds them as it holds an operation's result: the platform writes them, and what reads
them was built on the published catalog.

An operation's entry carries `event` only where its event isn't its name: the name `[ProductEvent("Invoice Issued")]`
gives it, or `null` for one left out (`[ProductEvent(Ignore = true)]`). The events the app declares are listed under
`events`, each with its name (its attribute's, or its type's), its record and every type it reaches, described as an
operation's are; the generator writes each one's shape into its assembly (`LeveeEventAttribute`). A Host publishes the
events declared beside the operations it serves, not those of a Contracts project it only calls. A catalog with no event
renamed, left out or declared is the list of its operations, as every release before wrote it; one with events is an
object of the two:

```json
{
  "operations": [ ... ],
  "events": [
    {
      "name": "Trial Converted",
      "type": "Acme.Billing.Contracts.TrialConverted",
      "types": { ... }
    }
  ]
}
```

| Change | Breaking | Why |
|---|---|---|
| An operation's event renamed | yes | A report keyed by the old name stops counting it, and counts the new one as another event. |
| An operation's event left out now | yes | A report keyed by it stops counting it, and a receiver acting on it is never sent it again. |
| An operation's event no longer left out | no | |
| A declared event renamed (its record under a new name) | yes | As an operation's. |
| A declared event removed | yes | As one left out. |
| A declared event added | no | |
| A declared event's members | as a result's | Written by the platform you're deploying and read by a reader built on the published catalog, tolerantly; and kept in the audit by the published platform, delivered after the deploy (a drain behind, or one reading from the beginning) to what reads it now. So what strands a result strands an event: a member added without a default, one removed (one with a default unless its name is retired), a value added to an enum, null taken now. |

## Drains

Drains require Oxbow (`AddLeveeOxbow`, and `AddLeveeJobs` for the app's own jobs): `AddLeveeEvents` is an extension of its
builder, so without it there's nothing to call. Each drain's committed side is an Oxbow periodic job
(`levee-events:{name}`), not a loop of its own: Oxbow's leader enqueues each run once, whichever node it's on, unique while
one is live, so two hosts never drain one drain at once; a transient failure is retried with Oxbow's backoff and visible as
the job's errors. A run reads a batch past the drain's cursor, delivers it, and advances the cursor in the same transaction
of the drain's own role, until it's caught up or `RunFor` is up; a per-drain advisory lock holds whatever else might run it
(a rescue, a manual run) to one at a time. Its queue (`o.Queue`, `default` unless set) must be worked by some process.

A job per event per drain, enqueued from the write, was the alternative and isn't built: it would add a write to every
write, a drain added later couldn't backfill, and a job is gone once delivered, so nothing would replay.

The observed side stays in the process (a read can't enqueue, and a refused write rolls back): a bounded buffer per drain,
sent every `ObservedFlush` or as a batch fills. What doesn't fit is dropped, counted per drain on `levee.events.dropped`,
and told to that drain as an `events.dropped` event carrying the count. As the process stops, what's buffered is sent,
batch by batch, for up to five seconds.

### Several drains

```csharp
.AddLeveeEvents("warehouse", EventsFrom.Beginning, _ => warehouse, o => o.ConnectionString = drainRole)
.AddLeveeEvents("workflows", EventsFrom.Now, _ => workflows, o =>
{
    o.ConnectionString = drainRole;
    o.Filter.Committed().On<CreateInvoice>().On<FirstInvoiceSent>();
});
```

Each drain has its own cursor row, buffer, filter, losses and job: one that's slow, failing or blocked holds back no
other's committed or observed events, and replays or backfills on its own.

### Filters

A drain's filter narrows, before anything is buffered for it, so what it doesn't take costs it nothing; what it leaves out
of the audit still moves its cursor.

- `On<T>()`: an operation's events (its call, a stream's opening and close) or a declared event's, by type, never a name,
  so a typo can't compile. An operation is found by its catalog name and a declared event by its declared name, the one the
  catalog holds steady, so its record may move namespace or be renamed. A record a type-filtered drain can't place (an
  operation no longer in the catalog, an event the app no longer declares) is recorded in `levee_event_rejected` and
  counted, never left out unseen. Several widen the selection to each.
- `Committed()` or `Observed()`: by source. A committed-only drain has no buffer at all.
- `Outcomes(ProductEventOutcome.Ok, ...)`.
- `Where(e => ...)`: the app's own condition (a subject kind, a scope). Ask `e.Is<CreateInvoice>()`, never `e.Operation ==
  "invoices.create"`, which LEVEE119 refuses.

A drain naming a type that's neither an operation in the catalog nor a `[ProductEvent]` record, or an operation that's
`[ProductEvent(Ignore = true)]`, is refused with a fix as its drains are first made. No filter widens anything: every event
is redacted before it's built, so no drain sees what the audit doesn't keep.

### Where a drain starts

Its starting point is said at registration: `EventsFrom.Beginning` reads the whole audit, oldest first (a warehouse's
backfill), in two phases: first the records from before the audit kept each one's transaction, which have none, by time and
id (every one committed before the upgrade that began keeping it, so none is still to come), then the rest by transaction;
the cursor keeps which phase it's in, and a batch in flight in either is delivered again exactly. History is immutable: the
upgrade adds the transaction to what's written from then, and rewrites no record from before to fit a new reader. `EventsFrom.Now` keeps the snapshot taken as the drain first starts (`levee_event_cursor.since`) and skips every
record whose transaction had committed in it, so only what commits from then is sent, a transaction still running then
included: a receiver that acts on what it's sent must never be sent history. A drain that can't reach the database as it
starts places its cursor on its first run instead. Its cursor decides after that; a changed
starting point doesn't rewind it. Rewinding is the owner's update of `levee_event_cursor`, and a replay is at least once, as
every delivery is.

### Batches and retries

Delivery is at least once. A receiver dedupes on `event_id`, or keys what it writes by the batch: `EventBatch.Id` is the
drain's name, the source and the batch's first event, stable across retries, so a drain that writes an object per batch
(an object store) overwrites it after a crash rather than adding another. A retried batch may hold more than the one that
failed, never less: the batch in flight is kept on the cursor (`pending_txid`, `pending_id`) before it's delivered, and a
retry delivers that range again, exactly, whatever the batch size is now; the observed side holds a failed batch and sends
it again first, adding what arrived since.

### Order

Events aren't delivered in the order they committed. The audit is read in the order transactions took their ids, and a
transaction can take a lower id and commit later: one that writes first, then waits (on a lock, a vendor) while another
commits, is delivered before it. So no order is promised. What's ordered is each aggregate: every aggregate a committed
event names carries its version as the write found it (`version_from`, null when the write added it) and left it
(`version_to`, null when it removed it), and each write's `version_from` is the `version_to` of the write before it. A
consumer orders one aggregate's events by that chain, never by the numbers (Postgres's row versions aren't monotonic).

### A batch the drain rejects

A drain that throws is retried: Oxbow's backoff for the committed side, a growing delay in the process for the observed
one, until the batch is taken. A transient failure never skips anything. A drain that will never take some events (a
payload its receiver refuses whatever it's sent) says so: `throw new ProductEventsRejectedException(eventIds, reason)`. Those
are recorded in `levee_event_rejected` (the drain, the event as it was built, the reason), counted on
`levee.events.rejected`, and skipped; the rest of the batch goes on, and a range delivered again doesn't send them again. Anything else, however often it fails, holds the
cursor where it is, and Oxbow's job shows it failing.

### Lag

The audit is read only below the oldest transaction still running anywhere in the cluster (its snapshot's xmin), since
one that took a lower id may still commit; so one long transaction, or a session idle in one, holds back every drain. Each
drain's lag is two gauges, by `levee.drain`: `levee.events.lag`, the age in seconds of its next undelivered committed event
(0 when it's caught up), and `levee.events.held`, 1 while that event is held back by a running transaction rather than
waiting for the next run. Both are sampled before each delivery, so a drain whose receiver keeps failing shows the backlog
it's failing on. Alert on `held` staying 1, and find the transaction in `pg_stat_activity`
(`state = 'idle in transaction'`, oldest `xact_start`); Postgres's `idle_in_transaction_session_timeout` bounds the worst
case.

## Redaction and erasure

An event is redacted as the audit is, before it leaves the process: a `[Secret]` value is `"[secret]"`, a `[Personal]`
one `"[personal]"`, in an input, a result (where `[Personal]` on a result now means something) and a declared event alike.
A committed event's payload is its audit record's, which never held them.

The subject is a surrogate id (a user's row id, never their email). A surrogate is still pseudonymous personal data, so the
mapping from surrogate to person lives only in the app's database, where it can be deleted: erasing a person deletes that
mapping, and every event already sent becomes facts about no one anyone can name. That holds as far as the marks are right:
a value that identifies a person and isn't marked `[Personal]` (a free-text field) is sent as it is, so mark it where the
contract declares it.

## The drain's role

The drain reads every scope's audit, which the runtime role, held to one scope at a time, never can: it's a role of its
own, granted `dotnet levee db drain <role>` (`LeveeSchema.DrainGrants`), and nothing else ([postgres.md](postgres.md#the-drains-role)).
