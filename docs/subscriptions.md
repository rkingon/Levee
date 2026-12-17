# Subscriptions

## Levee decides

A live screen is a subscription: declared like an operation, scoped, authorized and admitted through the same pipeline as
it opens, and, over HTTP, rechecked by the projection while it streams, so a caller who loses access stops reading. What changed reaches it as a signal
raised in the writing operation's transaction and delivered only if that commits, carrying a kind and a key, never the
data, so the subscription reads again as its own caller.

## You write

A live screen is a subscription, and a signal raised by each write it follows
([Following changes](#following-changes)).

### The subscription

The contract, in Contracts:

<!-- snippet: subscription-contract -->
```csharp
[Operation("notes.watch", "member", Summary = "A tenant's notes, then each one as it changes.")]
public sealed record WatchNotes(string Tenant) : ISubscription<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

Its handler, in Application, which watches, reads, then follows (`dotnet levee generate operation notes.watch WatchNotes
--access member --summary "..." --scoped-by Tenant --subscription --result NoteView` writes both, the handler in this
shape, refusing until its reads are written):

<!-- snippet: subscription-handler -->
```csharp
internal sealed class WatchNotesHandler(IChangeSignals signals, Dispatcher dispatcher) : ISubscriptionHandler<WatchNotes, NoteView>
{
    public async IAsyncEnumerable<NoteView> SubscribeAsync(WatchNotes watch, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        // Watch first, then read, then follow: what commits between the read and the first signal isn't missed.
        var changes = await signals.WatchAsync("notes.changed", ct);
        foreach (var note in await ReadAllAsync(watch, context, ct))
        {
            yield return note;
        }
        await foreach (var change in changes.WithCancellation(ct))
        {
            // No key: what changed isn't known (signals were lost, or nothing listened for a while), so read it all again.
            var read = change.Key is null ? await ReadAllAsync(watch, context, ct) : await ReadOneAsync(watch, Guid.Parse(change.Key), context, ct);
            foreach (var note in read)
            {
                yield return note;
            }
        }
    }

    // As the subscription's caller, in its scope: a signal is a reason to read, never the data.
    private async Task<IReadOnlyList<NoteView>> ReadAllAsync(WatchNotes watch, SubscriptionContext context, CancellationToken ct)
    {
        var all = await dispatcher.SendAsync(new ListNotes(watch.Tenant), context.Principal, ct);
        return all.IsSuccess ? all.Value : throw Ended(all.Error);
    }

    private async Task<IReadOnlyList<NoteView>> ReadOneAsync(WatchNotes watch, Guid id, SubscriptionContext context, CancellationToken ct)
    {
        var one = await dispatcher.SendAsync(new GetNote(id, watch.Tenant), context.Principal, ct);
        return one.IsSuccess ? [one.Value] : one.Error.Kind == ErrorKind.NotFound ? [] : throw Ended(one.Error);
    }

    // A read that fails ends the stream rather than leave its reader with a screen that no longer follows the store: its
    // last event is an error, and the client opens it again.
    private static InvalidOperationException Ended(Error error) => new($"{error.Code}: {error.Message}");
}
```
<!-- end-snippet -->

**Held:** a subscription is declared whole ([LEVEE104](rules.md#levee104-operations-are-declared-whole)) and declares its
scope ([LEVEE106](rules.md#levee106-every-operation-declares-its-scope)); the dispatcher scopes, authorizes and admits it
as it opens, holds no transaction while it streams, and over HTTP rechecks it every `SubscriptionRecheck`; sent as if it
answered once, or enqueued as a job, it's refused. **You decide:** who may open it and keep it open (`IAccessPolicy`,
`IAdmission`), what it reads, and the recheck and keepalive intervals.

## Opening and rechecking

- **As it opens:** scoped, authorized by the access policy, and admitted by every `IAdmission` in a read-only unit of
  work of its own. It holds no transaction while it streams.
- **In process,** the dispatcher's `SubscribeAsync` answers an enumerator and rechecks nothing: the code that holds it
  owns how long it reads.
- **While it streams over HTTP:** every `LeveeOptions.SubscriptionRecheck` (30 seconds) the projection asks again: the
  caller's credentials (a revoked key, a signed-out session), the access policy and the admissions (a lost membership).
  When one no longer holds, the stream ends. So does a recheck that finds another subject, or the same one scoped
  elsewhere (a session switched to another tenant): the stream runs as the caller who opened it, in that scope. A busy
  stream doesn't put its recheck off.
- **Through a web,** the credential the platform rechecks is the one the web's stream opened with; the web rechecks the
  browser's own sign-in on the same interval, and ends the stream when it's someone else or no one
  ([Live pages](web.md#live-pages)).
- **A reader that stops** stops the handler: its cancellation reaches the handler, and its `finally` runs.
- **Traced:** its opening and each recheck are spans, saying what refused them ([Telemetry](telemetry.md#operation-spans)).

## Following changes

The operation that changes something raises a signal with its transaction; Postgres delivers it only when that commits:

<!-- snippet: post-note -->
```csharp
internal sealed class PostNoteHandler(INotes notes, IJobs jobs, IChangeSignals signals) : IOperationHandler<PostNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(PostNote operation, OperationContext context, CancellationToken ct)
    {
        var note = Note.Create(operation.Id, operation.Tenant, operation.Text, context.Now);
        await notes.AddAsync(note, ct);
        // Queued in this transaction: if the note rolls back, so does the job. The send id is made here, where the mail is
        // decided: followers hear of a note once, so the note names it.
        var queued = await jobs.EnqueueAsync(new NotifyFollowers(note.Id, note.Tenant, SendId: $"note-posted:{note.Id}"), new JobOptions(Queue: "mail"), ct);
        if (!queued.IsSuccess)
        {
            return queued.Error;
        }
        // Delivered to watchers when this commits, never if it rolls back.
        await signals.RaiseAsync("notes.changed", note.Id.ToString(), ct);
        return new NoteView(note.Id, note.Text, note.CreatedAt);
    }
}
```
<!-- end-snippet -->

- **A signal is a reason to read, never the data.** Its kind is lowercase segments joined by dots (`notes.changed`); its
  key names what changed, at most 200 characters. The handler reads again through an operation, as the subscription's
  caller, in its scope.
- **Raised in the operation's scope.** A platform operation has none of its own, so it names the scope whose rows it
  changed: `RaiseAsync(kind, key, scope, ct)`, once for each. An unscoped operation's signal is heard only by unscoped
  watchers. A signal raised outside an operation, or by one that declares no write (`Effects.Write`), is refused.
- **Watched in the subscription's scope:** `WatchAsync` is called from a subscription's handler and scoped by what the
  dispatcher authorized; nothing the handler passes widens it. A platform subscription hears every scope's.
- **Watch, then read, then follow.** `WatchAsync` returns once Levee is listening, so a change that commits between the
  read and the first signal is still heard. A watch opened while the listening connection is down waits until it's back.
- **A signal with no key means read everything again:** what changed isn't known. Every watcher gets one when the
  listening connection comes back (what committed meanwhile wasn't heard), and a watcher that fell behind gets one before
  the next signal it reads (it kept the newest 1,024 and lost the older ones).
- **One listening connection per process,** Levee's: an app opens none of its own (LEVEE018) and names Levee's channel in
  no SQL (LEVEE022). It waits for a notification a second at a time, so a stop never waits on it for longer; where its
  connection sets `KeepAlive`, it keeps the connection alive itself at that interval, and what commits meanwhile is still
  heard.

**Held:** a signal raised outside an operation, by one declaring no write, into another scope by an operation that isn't a platform one,
or by a platform one naming none, and a watch outside a subscription's handler, are thrown
([Run-time checks](reference/run-time-checks.md#subscriptions)); Postgres delivers a signal only when the transaction
that raised it commits, in its scope. **You decide:** each signal's kind and key, the writes that raise it, and what the
handler reads again.

## Over HTTP

`GET /ops/{name}/events?input={json}` streams server-sent events: each item a `message` event holding its JSON, a
`keepalive` event as it opens (so the status goes out at once) and every `LeveeOptions.SubscriptionKeepAlive` (15
seconds) while idle, one `following` event where the handler has sent what is and follows what changes, and one last
event: `error` when it fails, `completed` when the handler ended its stream on its own.

```text
event: keepalive
data:

data: {"id":"5f0c…","text":"Ship it","createdAt":"2026-11-29T09:00:00Z"}

event: following
data:

data: {"id":"9a2e…","text":"Written since","createdAt":"2026-11-29T09:05:00Z"}

event: error
data: {"title":"Forbidden","status":403,"code":"access.denied","kind":"forbidden","transient":false,…}
```

Every subscription's items are `message` events, one wire for all of them. `LeveeClient.SubscribeAsync` reads the stream as an
`IAsyncEnumerable` of the subscription's items, closed when it's disposed.

`following` divides what is from what changed: it comes once the handler first reads the signals it watches, so every
item before it is its opening read, and every item after it came from a change. A handler that watches no signals is
following from its first item. A reader that already shows what is (a web's page, rendered by the server) skips up to
it ([Live pages](web.md#live-pages)); a reader that doesn't know it skips it, as it does a keepalive.

`completed` tells a subscription that's done from a connection that closed, which ends the same way otherwise: it's sent
after the handler's last item, never for a failure, nor as the host stops, which ends every open stream then (a recheck
under way with it, and a stream still opening is answered `503`, `operation.cancelled`), so its server's drain isn't
held for the whole shutdown timeout. A live page's stream closes for good on `completed`, and otherwise opens again
([Live pages](web.md#live-pages)). `LeveeClient` ends the enumeration either way, so a reader of its own that means to
go on following opens it again, and reads what is from its opening items: a stream has no cursor to resume from.

## Failures mid-stream

The status went out as the stream opened, so a failure after that is the stream's last event, never a status code:

- **The handler throws, or yields an item its contract can't write:** the stream ends with `internal`, logged once with
  its trace, as any failed operation is. A read the handler can't make (the store unavailable, a refusal) ends it this
  way too, as the example does, rather than leave a screen that has stopped following the store. In process, that's an `OperationFailedException` from the enumerator; over HTTP,
  the last `error` event, sent after the items already queued, never dropped.
- **A recheck refuses:** the `error` event holds the refusal (`unauthenticated`, or the access policy's or an admission's
  code). When the host's own identity lookup fails, it's `caller.unconfirmed`, transient: open the stream again.
- **The connection breaks:** `LeveeClient` ends the enumeration with `OperationFailedException` holding
  `platform.unreachable`, transient; it reads the `error` event as the platform's own failure, and skips keepalives.

## What holds it

- **The build:** a subscription is declared whole, as an operation is (LEVEE104), and declares its scope (LEVEE106); the
  app opens no connection of its own to listen on (LEVEE018), and names Levee's channel in none of its SQL:

<!-- snippet: levee022-wrong -->
```csharp
// Whatever scope the payload names, every tenant's watchers trust it.
public Task ChangedAsync(string payload, CancellationToken ct) =>
    db.Database.ExecuteSqlAsync($"select pg_notify('levee_signals', {payload})", ct);
```
<!-- end-snippet -->

- **At run time,** each a bug, thrown with its fix ([Run-time checks](reference/run-time-checks.md#subscriptions)): a signal raised outside an operation, by one that declares no write, into
  another scope by an operation that isn't a platform one, or by a platform operation with no scope; a watch outside a
  subscription's handler; a kind that isn't dotted lowercase segments, or a key over 200 characters. A subscription sent
  as if it answered once, or an operation subscribed to, is `operation.streams` or `operation.answers_once`.
- **The database:** Postgres delivers a signal only when the transaction that raised it commits, in the scope that
  transaction runs in, or the one a platform operation names.

## Your choice

`LeveeOptions.SubscriptionRecheck` and `SubscriptionKeepAlive` set how often a stream is checked again and kept alive.
Who may open one, and keep it open, is the app's `IAccessPolicy` and `IAdmission`, asked as it opens and at each recheck.

## Not here

- [Named SSE events per item type](decisions/sse-items-as-message-events.md): the client reads `message` events; the
  item says what it is.
