# Product events

## Levee decides

Every operation the dispatcher runs is a product event, with nothing tracked by hand. Committed writes are read from the
audit their own transaction wrote, so none is lost, invented or sent for a rollback, and each drain reads them from its own
durable cursor, at least once. The rest is observed in the process, best effort: what overflows is counted while the
process lives, and a crash loses what was pending, uncounted; every event is redacted before it leaves, and Levee knows
nothing downstream (funnels, destinations, identity, consent).

## You write

Where every operation's events go, and the facts no operation says.

### Product analytics

Nothing to track for what an operation does: every operation the dispatcher runs is already its event, under its catalog
name, with its caller's subject and kind, its scope (and holder) and how it ended. What you write is where they go: the drains,
declared where the app composes its operations (`o.Events(e => e.Drain(...))`), each from where it starts, with a filter
of its own. They're Levee's events module, a module of Levee's own: `Levee.Events`, referenced from the project that
declares the app's context, its tables installed by the owner's `LeveeSchema.Modules(LeveeComposition.Modules)` with
every other module's ([A module of Levee's own](modules.md#a-module-of-levees-own)). The company's own staff are left out
by what their principal declares (`SubjectKind.Operator`), never a flag the app keeps on its own records.

A drain reads every scope's audit, so it connects as a role of its own, `Postgres:Logins:drain`, whose name is the app's.
Beside the module, that role is what composing drains asks: the Tool makes it with the app's roles
(`LeveeSchema.Roles(app, jobs, ..., drain)`) and grants the drains the app declares after Levee's grants,
`LeveeSchema.Drains(roles)` from `LeveeOwnerPlan.Of(registered).DrainLogins`, every deploy
([the drains' role](postgres.md#the-drains-role)); `dotnet levee dev` makes the role and grants it nothing itself,
since which drains the app declares is read by running its registration, the Tool's to do; and a pipeline test's
database makes and grants the drains its registration declares (`Plan = LeveeOwnerPlan.Of(services)`), its login in
`LeveePostgres.Settings` ([Testing](testing.md#what-the-database-holds)). A Host whose drain's login is unset, or whose
role lacks what a drain's grants give it, doesn't start, naming the step.

<!-- snippet: event-drains -->
```csharp
internal static class EventDrains
{
    public static EventsOptions Drains(this EventsOptions events, IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        // A deployment with no drain role drains nothing.
        if (!configuration.GetSection("Postgres:Logins:drain").Exists())
        {
            return events;
        }
        // Every operation and declared event, the audit's first record first: a warehouse's backfill, of what customers did,
        // the company's own operators left out as their principal declares them.
        events.Drain("warehouse", EventsFrom.Beginning, _ => new JsonLinesEventDrain(configuration["Events:Directory"] ?? "events"), d =>
        {
            d.Login = "drain"; // its role the Tool grants, read from this same declaration
            d.Filter.WithoutSubjects(SubjectKind.Operator);
        });
        // Only committed notes, from now: a receiver that acts on what it's sent is never sent history. Only where a bucket is
        // set, so a developer's machine drains to JSON Lines alone.
        if (configuration["Events:S3:Bucket"] is { Length: > 0 } bucket)
        {
            events.Drain("workflows", EventsFrom.Now, sp => new S3EventDrain(sp.GetRequiredService<IAmazonS3>(), bucket), d =>
            {
                d.Login = "drain";
                d.WakeOnCommit = true; // run as a note commits, not at its next Interval
                d.Filter.Committed().On<CreateNote>().On<NotesImported>();
            });
            services.AddScoped<IStartCheck, S3DrainAtStart>(); // its client composed, or the Host doesn't start
        }
        return events;
    }
}
```
<!-- end-snippet -->

`JsonLinesEventDrain`'s directory, relative, is resolved against the process's working directory: under
`dotnet levee dev`, the Host's project, where `dotnet watch` reloads the project for every batch it writes. Leave the directory out of the project's
items (`<DefaultItemExcludes>$(DefaultItemExcludes);events/**</DefaultItemExcludes>` in its `.csproj`), or set
`Events:Directory` to one outside it.

A drain is one method (`IEventDrain`), handed a batch whose id holds across retries, so an app may write its own.
Object storage is Levee's: `S3EventDrain` (`Levee.S3`) writes each batch as one JSON Lines object at
`{prefix}{source}/{batch id}.jsonl`, `prefix` `events/` unless it's given one, its lines as `JsonLinesEventDrain` writes
them (snake_cased, nulls left out). Keyed by the batch, a retry overwrites its object rather than writing it twice, and a
PUT that fails throws, so the batch is delivered again. The drain is handed the SDK's `IAmazonS3`, which the app registers
where it composes; a store that speaks S3's API (R2, MinIO) is reached through the client's own `ServiceURL` and
`ForcePathStyle`:

<!-- snippet: s3-client -->
```csharp
// The S3 drain's client: AWS's own endpoint, or a store that speaks S3's API (R2, MinIO) at its ServiceURL, addressed by path.
// Its credentials come from the SDK's own chain (the environment, a profile, the instance's role), never a setting of the app's.
internal static class EventStorage
{
    public static IServiceCollection AddEventStorage(this IServiceCollection services, IConfiguration configuration) =>
        configuration["Events:S3:Bucket"] is not { Length: > 0 } ? services
            : services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client(configuration["Events:S3:ServiceUrl"] is { Length: > 0 } url
                ? new AmazonS3Config { ServiceURL = url, ForcePathStyle = true }
                : new AmazonS3Config()));
}
```
<!-- end-snippet -->

An operation's events go by its catalog name, or the name `[ProductEvent("...")]` gives them; a poll or a history read
that would drown the rest is left out. An internal read (`Internal = true`) is no event unless it's marked
`[ProductEvent]`: the platform sends it itself (a credential checked before there's a caller, a lookup made on every
request), so it's no step of anyone's, and every request would add one. An internal write is an event as any write is.

<!-- snippet: event-ignored -->
```csharp
// Polled while a screen stays open: no product event, observed or committed.
[ProductEvent(Ignore = true)]
[Operation("notes.count", "member", Summary = "How many notes the tenant has.")]
public sealed record CountNotes(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

[Product events](reference/product-events.md) lists every field a drain is sent.

**Held:** a drain with no connection to the database (or two), one whose role lacks the drains' grants, two of one name,
one scheduled under a second or reading batches under one, and a filter naming what's never an event stop the Host as it starts
([startup checks](reference/startup-checks.md#product-events)); a caller's kind compared as text fails the build
([LEVEE119](rules.md#levee119-a-product-event-is-declared-never-improvised)); a committed event is read from the audit its
write's transaction wrote, by a drain's role of its own. **You decide:** each drain (`IEventDrain`), where it starts, its
filter, how often and how much it's sent, and which operations are renamed or left out (`[ProductEvent]`).

### A fact no operation says

`context.Track` is only for what no operation says (a trial converted, a quota crossed): a record in Contracts, its
members marked as an input's are, tracked from the handler. Never an event that restates its operation (`NoteCreated`
tracked beside `notes.create`), which every drain already has, and never a drain filtered to declared events alone
(`On<NotesImported>()` and nothing else) for a warehouse, which leaves every operation out of it.

A first is derived, never tracked: a subject's first note, first invoice sent or first import is its earliest event of
that kind, which the warehouse reads from the operation's own events (the earliest `notes.create` by that subject). So
no "First Note Created" is tracked beside `notes.create`, and no table of milestones is kept to know whether one came
before: the drain from the beginning already holds every event, the first included.

<!-- snippet: event-declared -->
```csharp
// A fact the operation itself doesn't say: a record in Contracts, its members in the contract language, marked as an input's are.
[ProductEvent("Notes Imported")]
public sealed record NotesImported(int Count, [property: Personal] string ImportedFrom);
```
<!-- end-snippet -->

<!-- snippet: event-track -->
```csharp
internal sealed class ImportNotesHandler(INotes notes) : IOperationHandler<ImportNotes, int>
{
    public async Task<Result<int>> HandleAsync(ImportNotes operation, OperationContext context, CancellationToken ct)
    {
        foreach (var line in operation.Lines)
        {
            await notes.AddAsync(Note.Create(context.NewId(), operation.Tenant, line, context.Now), ct);
        }
        // Commits with the write's audit record, so a rollback sends nothing.
        context.Track(new NotesImported(operation.Lines.Count, operation.ImportedFrom));
        return operation.Lines.Count;
    }
}
```
<!-- end-snippet -->

**Held:** what's tracked is a declared `[ProductEvent]` record, never a name, an anonymous type or an operation
([LEVEE119](rules.md#levee119-a-product-event-is-declared-never-improvised)), and anything else tracked is thrown
([run-time checks](reference/run-time-checks.md#product-events)); a write's event commits with its audit record, and
`dotnet levee diff` holds its name and members. Nothing refuses one that restates its operation, or a first.
**You decide:** the record, its name and members, and the handler that tracks it.

## Two sources

| `source` | Where it's read | What it holds | Guarantee |
|---|---|---|---|
| `committed` | the audit (`levee_audit`), written in the write's own transaction | every write that committed, and the events its handler tracked | complete: none lost, none invented, replayable from any point |
| `observed` | a buffer in the process | reads, refusals, failures, cancels, a stream's opening and close, a vendor's sends | best effort: an overflow is counted while the process lives; a crash loses the buffer's tail and its count |

The committed half is the analytics half: ten updates are ten records are ten events, intermediate states included, which
a sync of the tables (reverse ETL) never sees. The observed half is telemetry-grade: an overflow is counted (an
`events.dropped` event, and `levee.events.dropped`) while the process lives, and a crash loses both what was pending and
its count, so its loss is unquantified. `source` says which a fact is: count what happened by committed events, deduped
on `event_id`, and read observed ones as attempts.

A write that committed is read from its audit record and is never observed as well; one answered from its idempotency key
did nothing new and is neither; one that didn't commit has no record, so it's observed. An observed failure is what the
caller was answered: a commit whose answer was lost is observed failed and, if the database committed it, read from its
record as well ([Per operation](postgres.md#per-operation)). A declared event tracked in a write
commits with its record; in a read, it's observed once the read succeeds.

Product events are facts about operations, so an HTTP request isn't one: an operation sent over `MapLeveeOperations`
carries its route template and the status it was answered with on its own event, beside `entry: http`, and a request that
never reached the dispatcher is telemetry. A job's or a process's event says how its enqueuer was established
(`credential`), kept with the job as it's enqueued, and that it came by `job`, or by `process` for an operation a
process sent.

A call held inside its scope ([A holder inside a scope](postgres.md#a-holder-inside-a-scope)) carries its `holder`, opaque
as its scope is: what it ran holding, a committed write's read from its audit record, the platform's own work for a holder
its input's. It's null for a call holding none, one refused before it had a scope (a holder names no one outside it), one
reaching every holder's rows, and every record from before 0.17.0, which kept none. A drain's process from before 0.17.0
reads no holder, so a drain's events carry it consistently once every process draining it is upgraded.

An operation a web sent through `Levee.Client` carries the web, the page and the element it came from on its event's
`ui`: the web's application name (`web`, `IHostEnvironment.ApplicationName`, so an app's webs are told apart), the page's
route template (`/orders/{id}`, never its path or query, which carry what the user sent) and the htmx trigger's `id` and
`name` (`HX-Trigger`, `HX-Trigger-Name`), the same facts in every app. `Levee.Web` sets them for each request it serves,
and the client sends them as one header, `Levee-Ui`; a stream opened from a page carries them on its opening. They're
the client's word, which the platform can't check, so they're analytics alone: nothing authorizes, scopes or decides by
them. Each is bounded and checked as it arrives (a route that isn't a template drops the whole, a trigger or a web that
isn't a name drops that one), and what isn't well-formed is dropped, never the call's failure. A member the platform
doesn't know is ignored, so a newer web's header reaches an older platform without failing.
A committed write keeps them on its audit record (`ui`), so `ui` is null on every record from before alpha.6 and on any
call no web sent. `app_version` is the release that wrote the
event, kept on the audit record as a fact of when it happened: the event's schema version, so a consumer reading an old
event knows the contract it was written under after that contract has changed.

### A vendor's sends

Every attempt `Levee.Http` makes of a provider's action is an observed event of its own as it ends, `provider.attempt`,
named `<provider> <action>`: a provider's, a tenant's endpoint's and a client-credentials token endpoint's alike. It's
under the call whose handler sent it, as the dispatcher saw that call come in: its operation, scope, subject and kind,
`entry` and `credential` (a job's run is `job`, a stream's is how it was opened). Its `provider` says which action of
which provider, the connection its credential names, a tenant's endpoint's origin (never its path), which attempt of its
call it was, the status it was answered and its `outcome`: the status's class (`2xx`, `4xx`, `5xx`), or Levee's code for
how it failed unanswered (`provider.unavailable`). Its `call` is the call's id, a billed send's own, which its record
(`IBilledSends`) and the vendor's logs carry too. A token's exchange is metered as the send whose wait started it. A
kept read that answers a call ([Caching](caching.md#kept-for-every-tenant)) tells it one event per billed send its fill
made, `outcome: saved`, `saved_from` that send's id. Nothing is written to the database for any of them, and where no
drain takes observed events none is built.

### Usage an adapter reports

Every report an adapter makes through `IUsage` ([Usage an adapter meters](providers.md#usage-an-adapter-meters)) is an
observed event of its own, `usage`, named for its meter. It's under the call it was reported in, as a vendor's send is: its
operation (a step's process), scope, holder, subject and kind, `entry` and `credential`. Its `usage` says the meter, its unit
and the quantity, and, for a meter declared `Recorded`, the `record` id `IUsageRecords` reads it back by. A recorded
report's event is built once its record commits, never for one whose record couldn't be confirmed. Nothing is written to
the database for an observed meter, and where no drain takes observed events (nor a test's capture, `AddLeveeObservedEvents`) none is built.

## In the catalog

Every operation is a product event under its catalog name, and a `[ProductEvent]` record in Contracts is an event of the
app's own, tracked from a handler (LEVEE119). Downstream, a report is keyed by an event's name and reads its members, so the
catalog publishes both, and `diff` holds them as it holds an operation's result: the platform writes them, and what reads
them was built on the published catalog.

A number a warehouse reads by its unit (dollars, months, a rate) says it once, where the number is declared, and the
catalog publishes it there, on an event's members and an operation's alike: a description isn't data. On a member,
`[property: Unit("USD")]`, it's the member's (`"unit": "USD"`): the number's, or each item's of a list of numbers
(`"type": "list<decimal>", "unit": "USD"`). On a value object written as a number, `[Unit("cent")]`, it's the type's,
published with its scalar (`"kind": "value", "wire": "long", ..., "unit": "cent"`) and read wherever the type is carried:
a member, a list's items, a result. So a reader takes a number's unit from its member, else from its value object's type,
as it takes its scalar.

<!-- snippet: event-units -->
```csharp
// A list's unit counts its items; a value object's is its type's, so the member says none.
[ProductEvent("Invoice Paid")]
public sealed record InvoicePaid(Cents Total, [property: Unit("day")] IReadOnlyList<int> DaysLate);
```
<!-- end-snippet -->

The vocabulary is the app's; a unit names something and counts a number (an integer, a decimal, a floating point, or a
value object written as one) or a list of them. A member's unit that disagrees with its value object's is refused, and
one that agrees isn't published again. A unit that varies from one value to the next (an amount in its own currency)
isn't a type's: it's data, a record of the amount and its currency. Every JSON schema (`GET /ops`, OpenAPI, an MCP tool)
carries it where the number is, as `"x-levee-unit": "USD"`: on the member, on a list's `items`, on a value object's
schema wherever it's carried. The build, not the host's start, holds it.

An operation's entry carries `event` only where its event isn't its name: the name `[ProductEvent("Invoice Issued")]`
gives it, or `null` for one left out (`[ProductEvent(Ignore = true)]`). The events the app declares are listed under
`events`, each with its name (its attribute's, or its type's), its record and every type it reaches, described as an
operation's are; the generator writes each one's shape into its assembly (`LeveeEventAttribute`). A Host publishes the
events declared beside the operations it serves, not those of a Contracts project it only calls. A catalog that declares
no event of the app's own is the list of its operations, as every release before wrote it, an operation's renamed or
left-out event on its own entry; one that declares an event is an object of the two:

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
| A number's unit said where none was | no | |
| A number's unit changed, or no longer said | yes | A report reads the number by what it's counted in, so the same number now means something else: held at each number it counts, a member's, a list's items (`amounts[]`), and every place a value object's type is carried. Where it's said (the member, or its value object's type) is no change. |
| A declared event's members | as a result's | Written by the platform you're deploying and read by a reader built on the published catalog, tolerantly; and kept in the audit by the published platform, delivered after the deploy (a drain behind, or one reading from the beginning) to what reads it now. So what strands a result strands an event: a member added without a default, one removed (one with a default unless its name is retired), a value added to an enum, null taken now. |

The event's own fields (`scope`, `subject`, `holder`, ...) are Levee's, not the catalog's: Levee adds one as a result's
member is added, null wherever it's unknown and left out of the line while it is, so a reader built before reads past it
and an event written before reads as null; `diff` has nothing to hold.

**Held:** a declared event is a public sealed record in Contracts, in the contract language
([LEVEE119](rules.md#levee119-a-product-event-is-declared-never-improvised)); a `[Unit]` that names nothing, is on what
isn't a number, or disagrees with its value object's fails the build
([LEVEE104](rules.md#levee104-operations-are-declared-whole)); `dotnet levee diff` holds each change the table calls
breaking. **You decide:** the events' names, the vocabulary of units, and where each is said: the member, or the value
object's type.

## The cursor

Each record written from alpha.5 carries the transaction that wrote it (`txid`). A drain reads in passes, in `(txid, id)`
order: each pass reads up to the snapshot it took as it opened (`pg_current_snapshot()`), the records committed in it that
the last pass's snapshot didn't hold. A transaction still running then, one that took a lower id, a savepoint's or a
prepared one's, isn't waited for: the next pass reads its records once it's committed, never skipped. So no transaction
held open (a job's handler waiting on a vendor under its attempt's lock) holds a drain back.

The cursor keeps the open pass (its snapshot, its place, its batch in flight), the snapshot the last pass ended with
(`since`) and a floor just below that snapshot's oldest running transaction, which is how a drain read before 0.11.0: until
the owner runs 0.11.0's upgrade, a drain still reads only below the oldest transaction running. A worker from before
0.11.0 that takes a drain in the middle of a pass is refused before it delivers anything, and the job runs again; going
back to an earlier Levee, let a 0.11.0 worker end the pass first (a run that caught up has).

A drain from the beginning reads in two phases: first the records from before the audit kept each one's transaction, which
have none, by time and id (every one committed before the upgrade that began keeping it, so none is still to come), then
the rest by transaction; the cursor keeps which phase it's in. History is immutable: the upgrade adds the transaction to
what's written from then, and rewrites no record from before to fit a new reader.

### Order

Events aren't delivered in the order they committed. A transaction can take a lower id and commit later: one that writes
first, then waits (on a lock, a vendor) while another commits, is delivered after it, by a later pass. So no order is
promised. What's
ordered is each aggregate: every aggregate a committed event names carries its version as the write found it
(`version_from`, null when the write added it) and left it (`version_to`, null when it removed it), and each write's
`version_from` is the `version_to` of the write before it. A consumer orders one aggregate's events by that chain, never
by the numbers (Postgres's row versions aren't monotonic).

## Drains

Each drain's committed side is an Oxbow periodic job (`levee-events:{name}`), not a loop of its own: Oxbow's leader
enqueues each run once, whichever node it's on, unique while one is live, so two hosts never drain one drain at once, and a
per-drain lock holds whatever else might run it (a rescue, a manual run) to one at a time. A run reads a batch past the
drain's cursor, keeps it on the cursor as in flight, delivers it, and advances the cursor, until it's caught up or
`RunFor` is up. Its queue (`o.Queue`, `default` unless set) must be worked by some process. A job per event per drain,
enqueued from the write, isn't built: it would add a write to every write, a drain added later couldn't backfill, and a
job is gone once delivered, so nothing would replay.

The observed side stays in the process (a read can't enqueue, and a refused write rolls back): a bounded buffer per drain,
sent every `ObservedFlush` or as a batch fills, its drops told to that drain as an `events.dropped` event carrying the
count. As the process stops, what's buffered is sent, batch by batch, for up to five seconds.

Every process that composes the app has the same drains, declared once where it composes. One that works no queue
(`AddLeveeOxbow(jobs: null)`, or no Levee jobs at all) schedules no drain's job, which would need the jobs role it doesn't
hold, and sends what it observes on the drain's own role, so a worker of its own costs no coverage. The committed side is
drained by whichever process adds Levee's jobs and works a queue.

### Several drains

Each drain has its own cursor row, buffer, filter, losses and job: one that's slow, failing or blocked holds back no
other's committed or observed events, and replays or backfills on its own. A drain's committed and observed batches are
delivered independently, so it may be called for both at once. A second drain is another `Drain(...)`, its own name,
start and filter: here, a receiver that acts on what it's sent, so only what commits from now, of notes written and
imported:

<!-- snippet: event-drain-workflows -->
```csharp
// Only committed notes, from now: a receiver that acts on what it's sent is never sent history. Only where a bucket is
// set, so a developer's machine drains to JSON Lines alone.
if (configuration["Events:S3:Bucket"] is { Length: > 0 } bucket)
{
    events.Drain("workflows", EventsFrom.Now, sp => new S3EventDrain(sp.GetRequiredService<IAmazonS3>(), bucket), d =>
    {
        d.Login = "drain";
        d.WakeOnCommit = true; // run as a note commits, not at its next Interval
        d.Filter.Committed().On<CreateNote>().On<NotesImported>();
    });
    services.AddScoped<IStartCheck, S3DrainAtStart>(); // its client composed, or the Host doesn't start
}
```
<!-- end-snippet -->

**Held:** two drains of one name, and a filter naming what's never an event, stop the Host as it starts
([startup checks](reference/startup-checks.md#product-events)); a filter selects by type, never a name
([LEVEE119](rules.md#levee119-a-product-event-is-declared-never-improvised)), and a record it can't place is recorded
rejected, never left out unseen ([run-time checks](reference/run-time-checks.md#product-events)). **You decide:** each
drain's name, where it starts and what its filter takes.

### Filters

A drain's filter narrows, before anything is buffered for it, so what it doesn't take costs it nothing; what it leaves out
of the audit still moves its cursor.

- `On<T>()`: an operation's events (its call, a stream's opening and close) or a declared event's, by type, never a name,
  so a typo can't compile. An operation is found by its catalog name and a declared event by its declared name, the one the
  catalog holds steady, so its record may move namespace or be renamed. A record a type-filtered drain can't place (an
  operation no longer in the catalog, an event the app no longer declares) is recorded in `levee_event_rejected` and
  counted, never left out unseen, and [replayed](#replaying-what-a-drain-rejected) once its name is back. Several widen
  the selection to each.
- `Committed()` or `Observed()`: by source. A committed-only drain has no buffer at all.
- `Outcomes(ProductEventOutcome.Ok, ...)`.
- `WithoutSubjects(SubjectKind.Operator)`: not what the platform's own operators did (the company's staff, acting in a
  customer's scope), as their principal declares them (`Principal.Kind`, which the app's operator principal overrides);
  an event no principal ran is kept. A drain of the operators' work alone asks `Where(e => e.By(SubjectKind.Operator))`.
  Never `e.SubjectKind == "operator"`, which LEVEE119 refuses, and never a flag of the app's own on its records.
- `Where(e => ...)`: the app's own condition (a scope), asking `e.Is<CreateNote>()`, never comparing `e.Operation` to a
  name.

No filter widens anything: every event is redacted before it's built, so no drain sees what the audit doesn't keep.

### Woken as it commits

A drain runs every `Interval`, so what's downstream of it sees a commit anywhere from at once to a whole interval later.
`d.WakeOnCommit = true` starts its run as the write commits instead: tens of milliseconds, a wake, an insert and Oxbow's
fetch, on a quiet queue; about a tenth of a second where the drain's own wakes or other jobs keep it busy, since Oxbow
fetches a queue at most once a `FetchCooldown` (100 ms unless set), and longer while every worker the queue has is
taken. Off unless set, and nothing else changes: no app code, schema or catalog.

- **What wakes it:** a write whose audit record may hold an event the drain takes, decided in memory as it commits: by
  `On<T>()`, `Committed()`/`Observed()`, `Outcomes` and `WithoutSubjects`, never `Where`, which reads what the database
  writes, so a drain with one is woken by what its other selectors take
  ([the decision](decisions/a-drain-woken-as-its-events-commit.md)). Only a commit wakes it: a write rolled back, or refused
  at its COMMIT, sends nothing; one whose answer was lost may have committed, so it does.
- **How:** the writer's process sends the wake (`levee_drain_wake`) after the commit, on the drain's own data source, the
  app's database, where its queue is. A process working the drain's queue listens, on a connection of the jobs role's, and
  enqueues the drain's job (kind `levee_events`, the drain in its `args`) as its schedule does, so one is live at a time and Oxbow's queue pause, timeout and retries hold
  a woken run as any: a failing batch keeps its backoff however many commits wake it, and a paused `levee-events:{name}`
  enqueues nothing. A burst of commits costs one run, and one more behind a run already reading.
- **What commits as a run reads:** the run's pass took its snapshot before, so the wake waits for that run to end and
  enqueues the one after it. A run that stops at `RunFor` with more to read, or finds the drain held by another (a rescue,
  a run by hand) and still is when its time is up, wakes the drain again.
- **The schedule stays:** what a wake missed is delivered on the next scheduled run: a process that died between the commit
  and its wake, a worker that polls only (`o.PollOnly`, as one behind a transaction pooler must), a write
  from a release before this one, and an installation not yet upgraded to 0.11.0's passes, whose run reads only below the
  oldest transaction running. As it connects, at start and after its connection drops, a listener wakes every drain it
  listens for once, so a worker that restarts takes up what waited.
- **Replays:** a run takes up what the owner asked again at most once an `Interval` in each process, so a failing replay
  isn't sent again per commit, and a drain woken without pause still replays.
- **Cost:** a job row per woken run, never per event; every process working the queue tries the insert, all but one meeting
  the live job. Each listening process holds one more connection of the jobs role's pool, beside Oxbow's own LISTEN, so its
  pool is 3 at least (`Postgres:Logins:jobs:MaxConnections` 4, one kept beside), refused at start otherwise.
- **Upgrading:** turn it on once every worker runs this release. One from before takes a woken job as any and may end at a
  pass an earlier run opened, leaving what committed since to the schedule.

A woken drain's runs are counted on `levee.events.runs` by `levee.drain` and `levee.events.trigger` (`scheduled` or `wake`), and wakes that
started no run of their own, taken in by one already queued or about to be, on `levee.events.coalesced`.

### Where a drain starts

Its starting point is said where it's declared. `EventsFrom.Beginning` reads the whole audit, oldest first: a warehouse's
backfill. `EventsFrom.Now` keeps the snapshot taken as the drain first starts and skips every record whose transaction had
committed in it, so only what commits from then is sent, a transaction still running then included: a receiver that acts
on what it's sent must never be sent history. A drain that can't reach the database as it starts places its cursor on its
first run instead. Its cursor decides after that; a changed starting point doesn't rewind it. Rewinding is the owner's
update of `levee_event_cursor`, holding the drain's lock (`select pg_advisory_lock(hashtextextended('levee_event_cursor:'
|| '<drain>', 0))`): `txid` and `id` to resume after, `since` null, and the pass and the batch in flight cleared (`pass`,
`pass_txid`, `pass_id`, `pass_pending_txid`, `pass_pending_id`, `pending_txid`, `pending_id`, `pending_at`) in the one
update, since the table refuses a pass cleared by half; to the
audit's first record, `phase = 'before'`, `before_at = '-infinity'` and `id` all zeros too. A replay is at least once,
as every delivery is.

### Batches and retries

Delivery is at least once. A receiver dedupes on `event_id`, or keys what it writes by the batch: `EventBatch.Id` is the
drain's name, the source and the batch's first event. A retried batch may hold more than the one that failed, never less:
the batch in flight is kept on the cursor before it's delivered, and a retry delivers that range again, exactly, whatever
the batch size is now; the observed side holds a failed batch in memory and sends it again first, adding what arrived
since, for as long as the process lives.

A drain that throws is retried (Oxbow's backoff for the committed side, a growing delay in the process for the observed
one) until the batch is taken, and a transient failure never skips anything. A drain that will never take some events (a
payload its receiver refuses whatever it's sent) throws `ProductEventsRejectedException(eventIds, reason)`: those are
recorded in `levee_event_rejected` (the drain, the event as it was built, the reason), counted on
`levee.events.rejected`, and skipped, and the rest of the batch goes on.

### An event a drain always fails on

A drain needn't catch what it can never deliver. One that throws a refusal (an `OperationFailedException` whose error isn't
transient, the error `Error.Transient` says sending it again can't help: an operation the app's policy refuses,
`access.denied`, an input that doesn't validate, `input.invalid`), as a drain dispatching each event meets, has its batch
sent again an event at a time, at once: the event refused is rejected (its reason the error's code and message), the rest
are taken, and the events after it are never held back. A batch sent an event at a time and still failing (an event failing
transiently alone) is sent an event at a time again on its retry, each event under the id it had, never whole beside what was
taken alone. An effect that may have acted (`effect.may_have_acted`) is no refusal and is never rejected for its failure: it's
retried as it was sent, for an operator to settle.

A drain that sends each event as an operation has its failure as a result, not an exception: it rethrows the result's
error, `if (!sent.IsSuccess) throw new OperationFailedException(sent.Error);`, so a refusal rejects that event and a
transient failure retries the batch. `sent.Value` on a failed result throws `InvalidOperationException`, a bug's
exception, which retries the batch whole whatever the error.

A transient failure (anything else: a timeout, an unreachable receiver, `store.unavailable`) is retried whole, under the
batch's own id, however long, unless the drain caps its attempts, `d.Attempts = 10`. The batch in flight's failures in a
row are counted on its cursor (`failures`, `failure`, `failed_at`, and `alone` where it was last sent an event at a time),
reset as the next batch is read. At the cap, the batch
is sent an event at a time, and an event failing alone while another of its batch is taken alone is rejected, `Failed 10
times in a row` and the last failure. A batch none of whose events its receiver takes is the receiver's outage, never an
event's, so it's retried whole past the cap, and a batch of one event failing transiently is too: nothing tells it from an
outage. Cap a receiver that dedupes on `event_id` alone: an event sent alone is a batch of its own id
(`{drain}.{source}.alone.{event}`), never the whole batch's, so it may repeat what a whole batch whose answer was lost
already delivered, and a receiver recovering by halves may have an event rejected it would have taken later.

Every rejection is logged as a warning with its reason and counted on `levee.events.rejected` by `levee.drain` and what
rejected it, `levee.rejected_by` (`drain`, `refused`, `attempts`, `unplaceable`): alert on it, as on a job discarded.
`levee.events.drains` shows each drain's count of rejections, and the owner replays them once the cause is fixed. The
observed side does the same, counting in the process.

### Replaying what a drain rejected

A rejection is kept until the owner asks for it again, once its cause is fixed (the receiver takes the payload now, the
operation's name is back): every one the drain rejected, or each by its id, as the database's owner runs what this
prints (`LeveeSchema.ReplayRejected(drain, ids)` in the app's Tool):

```sh
dotnet levee db replay warehouse                      # every event the drain rejected
dotnet levee db replay warehouse --event 0193a7c4-...  # those named, an --event each
```

The drain's next run delivers each as it was kept (its id, its source and every member, observed ones included, which
nothing else could send again) to the drain as it is now: what its filter no longer takes is let go, and what it still
can't place is rejected again. A replay's batch is its own (`EventBatch.Id` is `{drain}.{source}.replay.{first}.{hash}`
of every event it holds), never an ordinary batch's key, and is kept as in flight before it's delivered: a retry after a
lost answer delivers exactly it again, whatever the batch size, the filter or what was asked since, so an object written
per batch is overwritten with the same events. Delivered, an event is no longer rejected, so a rewound cursor sends it as
any other; rejected again, it's back at rest with its new reason and counted again, until the owner asks again. A run
replays before it reads past its cursor, unless a batch is in flight there, which it delivers first, skipping what that
batch rejected, as it did. A replay that fails is sent again on the next run, and holds back nothing past the cursor. A replay's batch is kept whole
as it was taken, so only a batch of one event refused is told apart (rejected again, with the refusal): several refused
together wait, pending, and asking again doesn't split them; the owner drops the one refused from what was asked
(`delete from levee_event_replay where drain = '<drain>' and event_id = '<event>'`), and the rest go on the next run.
One run at a time holds the drain, so two never send a replay at once.

Staff ask too, from Levee's admin operations (`levee.events.replay`, one event by its id), the same request the owner's
makes; `levee.events.drains` shows each drain's place (the record its cursor names, a batch in flight, what it rejected and
was asked again) and `levee.events.rejected` which events it rejected, never why nor the event as kept. A cursor past a
record says the drain read it, not that its receiver took it.

The requests are the owner's and staff's alone (`levee_event_replay`): the drain's role takes and settles what was asked through two
functions run as the owner (`levee_event_replay_take`, `levee_event_replay_settle`), and can neither ask for a replay nor
erase a rejection nobody asked about. An installation not yet upgraded, or a role not yet granted them
(`dotnet levee db drain <role>` again), drains as before, the requests waiting and the drain's run saying why. Asked where
the events module isn't installed yet (an app's migration, run before the owner's deploy step), a request is kept where
the installation keeps rejections from before 0.17.0, its table made as the module makes it, and is nothing where it keeps
none.

## Lag

Each drain's lag is two gauges, by `levee.drain`: `levee.events.lag`, the age in seconds of its next undelivered committed
event (0 when it's caught up), and `levee.events.held`, 1 while that event is held back by a running transaction. Both are
sampled before each delivery, so a drain whose receiver keeps failing shows the backlog it's failing on. Reading by passes,
no running transaction holds a drain back, and `held` stays 0. An installation not yet upgraded to 0.11.0 still reads below
the oldest transaction running, cluster-wide: there, alert on `held` staying 1, and find the transaction in
`pg_stat_activity` (`state = 'idle in transaction'`, oldest `xact_start`).

## Redaction and erasure

An event is redacted as the audit is, before it leaves the process: a `[Secret]` value is `"[secret]"`, a `[Personal]`
one `"[personal]"`, in an input, a result and a declared event alike. A committed event's payload is its audit record's,
which never held them.

The subject is a surrogate id (a user's row id, never their email). A surrogate is still pseudonymous personal data, so the
mapping from surrogate to person lives only in the app's database, where it can be deleted: erasing a person deletes that
mapping, and every event already sent becomes facts about no one anyone can name. That holds as far as the marks are right:
a value that identifies a person and isn't marked `[Personal]` (a free-text field) is sent as it is, so mark it where the
contract declares it.

The holder is sent as it is, never `"[personal]"`, whatever marks the input that named it: it's the app's own key for an
agent or a source (`agent:42`), which Levee only compares and can't tell from a person's address. So key it by a row id,
never a person's name or address, and erasing the row behind it leaves the events about no one anyone can name, as the
subject's does.

## What holds it

- **The build:** an event is a declared record, tracked as one, and never named by a string ([LEVEE119](rules.md#levee119-a-product-event-is-declared-never-improvised)): no
  `Track("x", new { ... })`, no anonymous type, no `e.Operation == "..."`. `dotnet levee diff` holds a declared event's
  name and shape, and an operation's event name, as it holds an operation's result.
- **Startup and run time:** a drain with no connection to the database (or two), one whose role lacks the drains' grants, one scheduled under a second, one reading batches under one, one woken on commit on a jobs pool under 3, two drains of one name, and a
  filter naming what's never an event are refused as the app starts ([startup checks](reference/startup-checks.md#product-events));
  tracking what isn't a declared event, and a record a filtered drain can't place, are refused or recorded as it runs
  ([run-time checks](reference/run-time-checks.md#product-events)); an event its drain refuses, or fails on alone at its
  cap, is rejected and the rest goes on ([an event a drain always fails on](#an-event-a-drain-always-fails-on)).
- **The database:** the audit is append-only and written in the write's own transaction, so a committed event is exactly
  what committed; each record carries the transaction that wrote it, and a drain reads what each pass's snapshot holds
  committed, a transaction running then once it has. Its cursor refuses a worker from before 0.11.0 in the middle of a pass.
  A drain connects as a role of its own (`dotnet levee db drain <role>`), reset to every scope's audit and what the events
  module declares for it (its cursor: read, add, move; its rejections: read, add) and nothing else, and never the runtime
  role or the jobs role ([Postgres & RLS](postgres.md#the-drains-role)).
  A replay is the owner's to ask: the drain's role settles what was asked and asks nothing.

## Your choice

The drains: what each is (`IEventDrain`), where it starts (`EventsFrom`), what it takes (`d.Filter`), how often and
how much it's sent (`Interval`, `BatchSize`, `ObservedFlush`, the latency downstream sees), whether a commit starts its run
at once (`WakeOnCommit`), and whether a transient failure
gives up on an event (`Attempts`, never unless set). Which operations are events,
and under what name (`[ProductEvent]`), and the events of the app's own. Who a caller is, as the events record them:
`Principal.Kind` (an app's operator principal says `SubjectKind.Operator`) and `Principal.Credential` (one of Levee's
`CredentialKind`s).

## Not here

- [A drain per vendor (Segment, PostHog, Inngest)](decisions/vendor-drains-are-not-levee-packages.md): one drain to the
  app's own store, fanned out outside the app.
- [An event by name and a bag of properties](decisions/a-string-named-track.md): a `[ProductEvent]` record.
- [An event per HTTP request](decisions/http-requests-as-product-events.md): the route and status on the operation's event.
- [Events from the page, and the `ui` field](decisions/ui-events-and-the-ui-field.md): the page and element on the
  operation's event, never a fact of its own; a page's event is tracked by the operation it sends.
