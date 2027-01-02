# Outbound webhooks

## Levee decides

A tenant's endpoints are sent the events its committed writes carry, and who gets which is decided as each write commits,
in its own transaction: a write that rolls back sends nothing, and a subscription changed afterwards doesn't change what was
owed. Levee sends each after the commit, signed as Standard Webhooks by the endpoint's own secret, retries it, logs every
attempt, replays it on the tenant's word, turns off an endpoint that keeps failing, and never sends to a private address.

## You write

The tenant's operations, each calling `IWebhooks`, the delivery operation Levee's job sends each event through, and one line
where the app composes. The module is `Levee.Webhooks`, referenced from the Adapter project that declares the app's context
and installed by the Tool's `LeveeSchema.Modules(LeveeComposition.Modules)`
([A module of Levee's own](modules.md#a-module-of-levees-own)).

### Subscribing an endpoint

The tenant subscribes an endpoint of its own to the events it wants, by the names the catalog publishes: a write
operation's (its catalog name, or its `[ProductEvent("...")]`), or an event the app declares and a write tracks. The URL is a
credential (a catch-hook's path is), so it's taken `[property: Secret]`, its path and query sealed on the endpoint's row, and
its signing secret is answered this once:

<!-- snippet: webhooks-subscribe-contract -->
```csharp
// A member points one of the tenant's endpoints at the events it wants: its id the caller's, so the write is never two
// endpoints; its URL a credential, kept out of the audit; its secret answered once.
[Operation("hooks.subscribe", "member", Summary = "Subscribes an endpoint of the tenant's to the platform's events.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts, Errors = [LeveeErrors.ProviderEndpointRefused, LeveeErrors.WebhookEventUnknown])]
public sealed record SubscribeEndpoint(Guid Endpoint, string Tenant, [property: Secret] string Url, IReadOnlyList<string> Events)
    : IOperation<SubscribedEndpoint>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record SubscribedEndpoint(Guid Endpoint, [property: Secret] string Secret); // whsec_..., answered this once
```
<!-- end-snippet -->

<!-- snippet: webhooks-subscribe-handler -->
```csharp
internal sealed class SubscribeEndpointHandler(IWebhooks webhooks) : IOperationHandler<SubscribeEndpoint, SubscribedEndpoint>
{
    public async Task<Result<SubscribedEndpoint>> HandleAsync(SubscribeEndpoint operation, OperationContext context, CancellationToken ct)
    {
        var subscribed = await webhooks.SubscribeAsync(operation.Endpoint, operation.Url, operation.Events, ct);
        return subscribed.IsSuccess ? new SubscribedEndpoint(subscribed.Value.Id, subscribed.Value.Secret) : subscribed.Error;
    }
}
```
<!-- end-snippet -->

Each delivery is sent through an operation of the app's, which Levee's job sends as the platform, in the scope the event was
recorded in, and the policy's one arm for its sender:

<!-- snippet: webhooks-deliver-contract -->
```csharp
// Each delivery Levee recorded, sent by Levee's job as the platform in the scope it was recorded in: internal, so no caller of
// the app's sends it, and it writes nothing.
[Operation("hooks.deliver", "webhooks", Summary = "Sends one recorded event to its endpoint.", Internal = true, Effects = Effects.External,
    Idempotency = Idempotency.Idempotent)]
public sealed record DeliverEvent(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}
```
<!-- end-snippet -->

<!-- snippet: webhooks-deliver-handler -->
```csharp
internal sealed class DeliverEventHandler(IWebhooks webhooks) : IOperationHandler<DeliverEvent, Unit>
{
    public Task<Result<Unit>> HandleAsync(DeliverEvent operation, OperationContext context, CancellationToken ct) =>
        webhooks.SendAsync(operation.Delivery, ct);
}
```
<!-- end-snippet -->

<!-- snippet: webhooks-composition -->
```csharp
.Webhooks(w => w.Deliver(due => new DeliverEvent(due.Delivery, due.Scope))) // each tenant's events sent to its endpoints (Levee.Webhooks)
```
<!-- end-snippet -->

<!-- snippet: webhooks-grant -->
```csharp
_ when request.ModuleGranted => null, // what a module grants: its own words, its sender's deliveries; an arm above refuses what it grants
```
<!-- end-snippet -->

**Held:** a name the catalog doesn't publish to a tenant (an unknown one, a read's, an internal write's, or a write whose
record is never one tenant's whole scope: the platform's, no one's, at a parent's level, or reaching every holder's rows) is refused
(`webhooks.event_unknown`), and a URL the platform doesn't send to (`provider.endpoint_refused`); `IWebhooks` is held to a
handler of the scope's own operation that no holder sends, a write (`Effects.Write`; the delivery operation's `Effects.External`
alone changes no endpoint) for a change and never a `[Cached]` read
([run-time checks](reference/run-time-checks.md#webhooks)); a delivery operation that isn't internal, in its input's scope and
`Effects.External`, that reaches every holder's rows (`Holders = Holders.Any`) or is made held to one, or is declared where no
process adds Levee's jobs, refuses the start, as does an app that takes `IWebhooks` and declares no delivery operation at all
([startup checks](reference/startup-checks.md#webhooks)), and one made held to a
holder for a delivery is recorded unsent without running; only the delivery operation,
run by Levee's job for the delivery it was made for, sends one; the app's SQL reaching webhooks' functions fails the build
([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits)). **You decide:** who may subscribe (the operations'
access), the names each endpoint takes, and whether the policy accepts the module's grant of its delivery to `WebhookSender`
(`_ when request.ModuleGranted => null`) or vetoes it in an arm above.

### Managing them

The rest are the tenant's too, each from an operation in its scope: its endpoints listed with what they take and whether
they're off, a secret rotated, an endpoint turned back on, each endpoint's deliveries read, one replayed, an endpoint
unsubscribed:

<!-- snippet: webhooks-manage-contract -->
```csharp
[Operation("hooks.list", "member", Summary = "The tenant's endpoints, each with what it's sent and whether it's off.")]
public sealed record ListEndpoints(string Tenant) : IOperation<IReadOnlyList<EndpointView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Turned off by Levee after failing too often in a row; on again by the tenant, once it's fixed.
[Operation("hooks.turn_on", "member", Summary = "Turns an endpoint back on.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record TurnEndpointOn(Guid Endpoint, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Both secrets sign while the tenant moves to the new one.
[Operation("hooks.rotate", "member", Summary = "Issues an endpoint a new signing secret.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record RotateEndpointSecret(Guid Endpoint, string Tenant) : IOperation<RotatedSecret?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record RotatedSecret([property: Secret] string Secret);

[Operation("hooks.deliveries", "member", Summary = "What was sent to an endpoint, the latest first, and how each went.")]
public sealed record ListDeliveries(Guid Endpoint, string Tenant) : IOperation<IReadOnlyList<DeliveryView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The same event, under the same webhook-id, as it was recorded.
[Operation("hooks.replay", "member", Summary = "Sends a delivery again.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReplayDelivery(Guid Delivery, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("hooks.unsubscribe", "member", Summary = "Unsubscribes an endpoint: nothing written from now on is sent to it.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record UnsubscribeEndpoint(Guid Endpoint, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

Staff reach every tenant's from Levee's admin operations (`levee.webhooks.list`, `levee.webhooks.replay`): each
delivery by its endpoint's origin alone, never its body or a secret, and a replay named with its tenant, made as the
tenant's own replay is; an unsubscribed endpoint's is left as it is, and one turned off waits until the tenant turns it on.

## Recorded with the write

Levee's install puts a trigger on the audit. As each write's record lands, in its transaction, the endpoints of its exact
scope (a mode is its own) subscribed to an event the record carries are each owed one delivery: the operation's own event,
under the name this release publishes it by (a renamed, ignored or internal operation's own records nothing for a
subscription to its old name), and each event its handler tracked. The body is fixed then, from what the audit keeps:

```json
{"type": "notes.create", "timestamp": "2026-12-14T09:30:00.123456Z", "data": {"input": {...}, "result": {...}}}
```

A tracked event's `data` is its members. Both are redacted as the audit is, a `[Secret]` member `"[secret]"` and a
`[Personal]` one `"[personal]"`. Its `webhook-id` is the event's own id, the one a drain's `event_id` is: the audit record's
id for the operation's event, `{id}:{n}` for the nth event it tracked. A write at the platform's scope, in no one's, or at a
parent's level is no tenant's, and records nothing; nor does a holder's write inside the scope
([A holder inside a scope](postgres.md#a-holder-inside-a-scope)), or one reaching every holder's rows, since what it carries
may be what the scope's own callers can't read. Endpoints are the whole scope's: a held caller manages none.

## Sent after the commit

Levee's job (`levee_webhooks_send`, every `Every`, 5 seconds unless set) runs where a process works a queue, on the first
of its queues, as Levee's own upkeep does. It claims each delivery due as it's about to send it, under a lease, sends each through the delivery operation in its
scope, through Levee.Http's provider for tenants' endpoints (`levee_webhooks`): the endpoint's host judged as each
connection is made, a private address refused (`provider.destination_refused`), and each attempt an observed
`provider.attempt` event. The send is signed by the endpoint's newest secret, and the one before it while a rotation's
`Overlap` lasts (24 hours unless set). An endpoint answering 2xx has it; anything else, or no answer, is an attempt that
failed, logged with its outcome (Levee's code), and tried again after `RetryAfter`, doubled each time to six hours at most,
until `Attempts` (8) have failed. A delivery sent twice (a crash after the POST, a replay) carries the same `webhook-id`: the
tenant deduplicates on it. A replay asked for while an attempt is on the wire waits for it: that attempt is recorded with what
its endpoint answered, then the delivery is sent again with its whole `Attempts`; so is one whose sender was lost, once its
lease has lapsed.

An endpoint whose sends fail `TurnOffAfter` times in a row (20) is turned off, when and why on the tenant's list. What its
writes owe it is still recorded while it's off, and sent once the tenant turns it on. A failure that's the platform's (its
policy refusing the delivery operation, a key ring that won't open) is logged and retried, and never counts against the
endpoint.

A partition ended ([A partition ended](security.md#a-partition-ended)) retires its endpoints and ends each delivery still
to send unsent, its outcome `scope.ended`: a claimed one opens nothing after, one on the wire finishes and records nothing
after, and a replay is refused `scope.ended`.

An app adopting the module upgrades every process that writes first: a writer from before this release says no event name,
so its writes' own events record nothing for any subscription.

## Testing it

Under `dotnet levee dev` each delivery is captured, never sent: it lands in the inbox (`dotnet levee dev inbox --channel
webhook`), to the endpoint's origin alone, the event's name its subject and its data its text, and the job records it sent
([the inbox](dev.md#inbox)).

A pipeline test fakes the endpoints' wire (`AddLeveeVendorWire("levee_webhooks")`) and answers their hosts
(`AddLeveeEndpointResolver()`), and waits for Levee's job, which runs on the Host's queue, never inside the write.
`SignedWith(secret)` checks the signature; a tenant's receiver checks it from what was sent, which the send reads back as
it arrived: its `webhook-id`, `webhook-timestamp` and `webhook-signature` (`Header(name)`) and the body's bytes (`Bytes`):

<!-- snippet: webhooks-test -->
```csharp
[Fact]
public async Task A_note_reaches_the_tenants_endpoint_signed_by_its_secret()
{
    var ada = NewMember();
    var endpoint = Guid.CreateVersion7();
    pipeline.Endpoints.Resolves("hooks.acme.example", "93.184.216.34");
    pipeline.Outbound.Reset();
    pipeline.Outbound.Answers(HttpStatusCode.NoContent).EveryTime();

    var subscribed = await Dispatcher.SendAsync(new SubscribeEndpoint(endpoint, ada.Tenant, "https://hooks.acme.example/in/n-17", ["notes.create"]), ada, Ct);
    var note = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Ship it"), ada, Ct);

    Assert.True(subscribed.IsSuccess, subscribed.Error?.Message);
    Assert.True(note.IsSuccess, note.Error?.Message);
    // Sent by Levee's job, after the note committed: waited for, never part of the write.
    await Owner.Until(async () => (await Dispatcher.SendAsync(new ListDeliveries(endpoint, ada.Tenant), ada, Ct)).Value is [{ State: "Sent" }], Ct);
    var sent = Assert.Single(pipeline.Outbound.Sent, s => s.Body.Contains("Ship it", StringComparison.Ordinal));
    Assert.True(sent.SignedWith(subscribed.Value!.Secret));
    Assert.Contains("\"type\":\"notes.create\"", sent.Body, StringComparison.Ordinal);
    // As the tenant's receiver checks it, by Standard Webhooks' own steps: v1, and the base64 HMAC-SHA256 of
    // "{webhook-id}.{webhook-timestamp}." and the body's bytes as sent, under the whsec_ secret's bytes.
    var key = Convert.FromBase64String(subscribed.Value.Secret["whsec_".Length..]);
    byte[] signed = [.. Encoding.UTF8.GetBytes($"{sent.Header("webhook-id")}.{sent.Header("webhook-timestamp")}."), .. sent.Bytes.Span];
    Assert.Contains($"v1,{Convert.ToBase64String(HMACSHA256.HashData(key, signed))}", sent.Header("webhook-signature")!.Split(' '));
}
```
<!-- end-snippet -->

## What holds it

- **Recorded by the database:** a trigger on the audit, in the write's transaction; the module's tables are reached through
  its functions alone, each held to the caller's scope (Levee's job's to its sender at the platform's), and the Host doesn't
  start where the trigger is missing, disabled or not as the module makes it (a replica's alone, another function or event, a
  condition, deferred), or the app's role holds a table ([startup checks](reference/startup-checks.md#webhooks)).
- **Sealed as a row's credential is:** the endpoint's path and each secret sealed under the endpoint's row and origin, opened
  only by the delivery operation that loaded them, never in the unit that sealed them
  ([A tenant's endpoint](connections.md#a-tenants-endpoint)).
- **Only names a tenant is published:** `webhooks.event_unknown` for any other.
- **Only Levee's job sends:** the delivery operation sends the delivery it was made for, under its live claim, as the
  platform's sender, in its scope, or nothing ([run-time checks](reference/run-time-checks.md#webhooks)).
- **The app's SQL doesn't reach them** ([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits)).

## Your choice

The delivery operation's name and access, which the module grants to `WebhookSender` alone and the policy may veto; who may subscribe and
manage endpoints; and the timing: `o.Webhooks(w => { w.Every = ...; w.Attempts = ...; w.RetryAfter = ...; w.TurnOffAfter = ...; w.Overlap = ...; })`.

## Not here

None yet.
