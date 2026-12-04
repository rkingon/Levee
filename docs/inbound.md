# A vendor's deliveries

## Levee decides

A vendor's delivery (an inbound text, a payment's event) is kept before the vendor is answered, then processed: verified
over its raw body with its connection's secrets, kept with its processing in one transaction, answered 2xx only once that
commits, and processed after as the connection it came for, through the pipeline, at least once. So what's answered is
never lost, a vendor's retry is a duplicate, and a burst or a slow write never has the vendor give up on the endpoint.

## You write

The source, in a Projection: which event a delivery is, how it's verified, and what it does in the platform.

<!-- snippet: inbound-source -->
```csharp
// The vendor's texts: verified over the raw body with the connection's secrets, named by the event id the signed body carries,
// then routed and written as the organization's connection.
public sealed class TextsInbound : IInboundSource<VendorText>
{
    // From the body the signature covers, never the bound record, so a payload that won't bind is still named.
    public string? EventId(InboundEnvelope envelope)
    {
        try
        {
            using var body = JsonDocument.Parse(envelope.Body);
            return body.RootElement.TryGetProperty("eventId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The vendor signs "{timestamp}.{body}", hex HMAC-SHA256; any of the connection's secrets verifies it while one rotates out.
    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now)
    {
        var sent = envelope.Header("Webhook-Timestamp");
        if (!InboundSignatures.Fresh(sent, now, TimeSpan.FromMinutes(5)))
        {
            return false;
        }
        var verified = false;
        foreach (var key in material.Keys)
        {
            var expected = Convert.ToHexStringLower(InboundSignatures.HmacSha256(key, Encoding.ASCII.GetBytes($"{sent}."), envelope.Body));
            verified |= InboundSignatures.Equal(expected, envelope.Header("Webhook-Signature"));
        }
        return verified;
    }

    // The route is decided once, and read back on every attempt after: a text with no project yet is tried again later.
    // Each write is a step, answered what it committed if the delivery runs again.
    public async Task<Result<Unit>> DeliverAsync(VendorText text, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var route = await send.DecideAsync("route", new RouteText(text.Line, text.Phone, text.Keyword), r => r.Project is not null, ct);
        if (!route.IsSuccess)
        {
            return route.Error;
        }
        var received = await send.WriteAsync("receive", Receive(route.Value.Project!), ct);
        // Begun in another project since the route was decided: the write's claims rolled back, and it goes where the conversation is.
        if (received.Error is { Code: "routing.elsewhere", Fields: { } held } && held["project"] is [var elsewhere])
        {
            received = await send.WriteAsync("receive-elsewhere", Receive(elsewhere), ct);
        }
        return received.IsSuccess ? Unit.Value : received.Error;

        ReceiveText Receive(string project) => new(project, delivery.Connection, delivery.EventId, text.Line, text.Phone, text.Body);
    }
}
```
<!-- end-snippet -->

Its registration where the app composes, reading the connection a delivery names: who it runs as, where, and what
verifies it, from one lookup.

<!-- snippet: inbound-registration -->
```csharp
// The vendor's texts, kept before they're answered, then processed as the organization's connection. Connect reads the
// connection once as a delivery is accepted, and again as it's processed: one moved to another organization since is
// another namespace, so its deliveries aren't processed there.
public static IOxbowBuilder AddTextsInbox(this IOxbowBuilder oxbow)
{
    oxbow.AddArgsEncryption(_ => { }); // seals what a delivery keeps, over the key ring every node shares
    oxbow.Services.AddLeveeInbound<TextsInbound, VendorText>("texts", o => o.Connect = async (services, connection, ct) =>
        await services.GetRequiredService<TextWebhook.ITextConnections>().FindAsync(connection, ct) is ({ } organization, { } secret)
            ? new InboundConnection(new TextConnection($"connection/{connection}", organization),
                InboundBinding.UnderParent($"{connection}@{organization}", organization), new InboundMaterial(secret))
            : null);
    return oxbow;
}
```
<!-- end-snippet -->

Its route, in the Host:

<!-- snippet: inbound-map -->
```csharp
app.MapLeveeWebhook<TextsInbound>("/webhooks/texts/{connection}"); // kept, answered, then processed as the connection
```
<!-- end-snippet -->

## Answered once it's kept

The route reads the body once, under the source's cap (`MaxBytes`, 413 over it, as it arrives too), reads the connection
the route names, verifies the delivery with that connection's material, names it from what the signature covers, and keeps
it, sealed, with the job that processes it. Then it answers:

- **2xx:** kept, or a duplicate of one kept (the same event under the same connection's namespace, for as long as
  `Retain` after it was last received).
- **401:** no such connection, or a signature that doesn't verify (a stale timestamp included). Nothing is kept.
- **413:** a body over the cap.
- **503:** the connection's store or the inbox unavailable: the vendor retries.

Never 4xx for the payload's shape: a payload that doesn't read as the source's record is kept and rejected, not refused
back to a vendor that would retry it or give up on the endpoint. The record is read tolerantly, so a member the vendor adds
reaches the hook.

A delivery's event id comes from what its signature covers (a signed header, a member of the signed body), never the
bound record. One that names no event is kept and rejected, unless the source identifies deliveries by their body's hash
(`IdentifyByBody`): then two identical events are one delivery, and one event encoded twice is two.

## Processed as the connection

The delivery is processed by Levee's jobs, as the connection's principal. Connect is read again first: a connection gone,
or bound otherwise than when the delivery was accepted (another namespace, another scope or parent, another subject), is
refused `inbound.binding_changed`, never processed as whoever holds it now. A connection reassigned to another owner gets
a new namespace, so an event id its last owner's vendor account used is another delivery under the new one.

Every operation the hook sends is held to the binding the delivery was accepted under, before its handler reads anything:
its scope, or a partition of its parent, which the unit of work pins; so is every job its handlers enqueue and every
stream they open, whatever the policy would let the caller reach. A payload naming another tenant is refused
`scope.violation`.

- **`WriteAsync(step, write)`**: a write, kept under the delivery, the step and what it is, in the write's own transaction,
  so a run that dies after it committed is answered what it committed on the next attempt, its handler not run again. Its
  operation is one that may run again: one declaring `Idempotency.None` is a bug.
- **`DecideAsync(step, read, decides)`**: a read whose answer decides what follows (where a text is routed), recorded once
  it decides and read back on every attempt after, so a rerun takes the same route. One that doesn't decide yet answers
  `inbound.undecided`, recording nothing, and the delivery is tried again later.
- **`ReadAsync(read)`**: a read sent now, whose answer may differ on every attempt.

## How a delivery ends

- **Processed:** the hook succeeded. Its payload and what it decided are dropped.
- **Refused:** the hook answered a refusal (`Error.Transient` false), kept with its code.
- **Failed:** a failure that may pass, every time, until the source's `MaxAttempts` are spent (`inbound.attempts_spent`,
  the last failure's code beside it). A failure's own wait (`RetryAfter`) is honoured, and spends an attempt.
- **Rejected:** a payload that doesn't read as the record, or names no event.

A delivery that didn't process keeps its payload for `ReplayFor`, sealed. A delivery whose job Oxbow ended before it
settled (cancelled, discarded, pruned) is given a job again, its attempts carried, until they're spent: none is left
pending.

## Sealed

A delivery's payload, what it decided and what its writes answered are sealed by Oxbow's args protector
(`AddArgsEncryption`, from the `Oxbow.DataProtection` package), over the key ring every node that accepts or processes
deliveries shares. A Host with a source and
no protector doesn't start.

## Looked at, and replayed

`IInboundDeliveries`, from an operation's handler, in its own transaction and scope: `ListAsync` reads what a source
received and how each ended, never a payload; `ReplayAsync`, from a write's handler, processes one that failed, was
refused or was rejected again, with a new budget of attempts and what its writes committed and what it decided kept, so
it resumes where it was. A tenant's operation reaches its own; a delivery bound under a parent is replayed by a platform
operation, since a parent's own level writes nothing.

<!-- snippet: inbound-replay-contract -->
```csharp
// An operator's look at the texts that didn't process, and a replay once the cause is fixed: platform operations, since an
// organization's deliveries are bound under its parent, whose own level writes nothing.
[Operation("texts.deliveries", "platform-admin", Summary = "The texts received since a time, and how each ended.", Platform = true)]
public sealed record ListTextDeliveries(DateTimeOffset Since) : IOperation<IReadOnlyList<TextDelivery>>;

[Operation("texts.replay", "platform-admin", Summary = "Processes a text that didn't process again.", Platform = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["texts.not_replayable"])]
public sealed record ReplayText(Guid Delivery) : IOperation<Unit>;
```
<!-- end-snippet -->

<!-- snippet: inbound-replay -->
```csharp
internal sealed class ListTextDeliveriesHandler(IInboundDeliveries deliveries) : IOperationHandler<ListTextDeliveries, IReadOnlyList<TextDelivery>>
{
    // Never a payload: what was received, and how each ended.
    public async Task<Result<IReadOnlyList<TextDelivery>>> HandleAsync(ListTextDeliveries operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<TextDelivery>>.Success([.. (await deliveries.ListAsync("texts", operation.Since, 200, ct))
            .Select(d => new TextDelivery(d.Id, d.EventId, d.State.ToString(), d.Code, d.Replayable))]);
}

internal sealed class ReplayTextHandler(IInboundDeliveries deliveries) : IOperationHandler<ReplayText, Unit>
{
    // Processed again where it was: what its writes committed is answered, not written twice.
    public async Task<Result<Unit>> HandleAsync(ReplayText operation, OperationContext context, CancellationToken ct) =>
        await deliveries.ReplayAsync(operation.Delivery, ct) switch
        {
            InboundReplay.Replayed or InboundReplay.Unfinished => Unit.Value,
            var other => Error.Conflict("texts.not_replayable", $"The text can't be processed again: {other}."),
        };
}
```
<!-- end-snippet -->

A replay answers `Replayed`, `NotFound` (none this operation may reach), `Unfinished` (still processing), `Processed`,
or `Expired` (its payload gone, past `ReplayFor`). Replayed from a read, it's refused: a replay queues the delivery again.

## Testing it

A test posts what the vendor would, through the Host's own route, so the signature is verified and the delivery kept and
processed as in production: `LeveeStandardWebhook.Delivery(path, key, body, eventId)` (`Levee.Testing`) for a Standard
Webhooks source, sent with the Host's test client; then it waits for what processing committed, as a job's test does
([Testing](testing.md#jobs-and-processes)). A source signed another way is posted as its vendor documents, its `Verify`
held to a vector the vendor publishes, never one signed by the code under test.

## Observed

`levee.inbound.deliveries` counts each delivery as the webhook answered it (`accepted`, `duplicate`, `unknown`,
`unverified`, `unavailable`) and as its processing settled it (`processed`, `refused`, `failed`, `rejected`), tagged
`levee.inbound.source` and `levee.inbound.outcome`: the names the app registered, never a connection's, so the series stay
few. A connection gone quiet (an endpoint its vendor disabled) is the app's to watch, from its own rows.

## Polled, or held open

Webhooks only, for now. A vendor polled into the same inbox under the same event keys, as a backstop for deliveries a
webhook dropped or for a vendor with none, is [open](decisions/a-vendor-polled-into-the-inbox.md), and so is
[a connection held open](decisions/a-vendors-held-connection.md) (a socket a vendor pushes over).

## What holds it

- **The database:** the inbox is Levee's table, reached only through its functions. A job that processes a delivery is
  made by the inbox's accept alone, as its owner, so no caller queues processing of a delivery it didn't accept. A
  delivery's write is held to its job's attempt and to the subject and scope it was accepted under, so a superseded worker's
  write rolls back. [LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits) refuses the inbox's functions and
  its mark (`levee.inbound`) to the app's SQL.
- **Startup:** a source with no `Connect`, options out of bounds, or a source registered twice stop the app as it composes;
  a Host with a source and no args protector doesn't start ([startup checks](reference/startup-checks.md)).
- **At run time:** a read sent as a write, a write sent as a read, a decision that can't be recorded, a connection
  bound under a parent its principal isn't held to, deliveries read or replayed outside a handler, a replay from a read,
  and a send from a delivery's handler as anyone but the delivery's caller (a record a Composition class sends as the system) ([run-time checks](reference/run-time-checks.md)).

## Your choice

How a delivery is verified and named (the source's `Verify` and `EventId`, with `InboundSignatures` for Standard
Webhooks and the primitives), where the app keeps its connections and their secrets (`Connect`), what a delivery does
(`DeliverAsync`), and each source's `MaxAttempts`, `Retain`, `ReplayFor`, `MaxBytes` and `Queue`. A vendor that needs an
operation's result in its answer is a hand-written route ([A webhook](clients.md#a-webhook)), answered synchronously.

## Not here

None yet.
