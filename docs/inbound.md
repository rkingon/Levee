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
    public string? EventId(InboundEnvelope envelope) => Member(envelope, "eventId");

    // The vendor signs "{timestamp}.{body}", hex HMAC-SHA256; any of the line's keys verifies it while one rotates out. One key
    // signs every profile of the vendor's account, so the profile the signed body names must be the line's own.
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
        return verified && Member(envelope, "profile") is { } profile && profile == material.Account;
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

    private static string? Member(InboundEnvelope envelope, string name)
    {
        try
        {
            using var body = JsonDocument.Parse(envelope.Body);
            return body.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
```
<!-- end-snippet -->

Its registration where the app composes, from the connection a delivery names: the app's own aggregate, its webhook keys
sealed on it, which Levee reads, binds and opens itself ([From a connection](#from-a-connection)).

<!-- snippet: inbound-registration -->
```csharp
// An organization's texts, read from its line: Levee binds each under the organization the line's row names, verifies it
// with the line's sealed keys and the profile it is, and processes it as the line. A line moved to another organization is
// another namespace, so what was accepted as the first's isn't processed as the second's.
public static IServiceCollection AddTextsInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<TextsInbound, VendorText>("texts", o => o.ConnectFrom<TextLine, TextsWebhookKey>(
        [l => l.WebhookKeyA, l => l.WebhookKeyB], k => k.Secret, where: l => l.Enabled, account: l => l.Profile));
```
<!-- end-snippet -->

Its route, in the Host:

<!-- snippet: inbound-map -->
```csharp
app.MapLeveeWebhook<TextsInbound>("/webhooks/texts/{connection}"); // kept, answered, then processed as the connection
```
<!-- end-snippet -->

## From a connection

A vendor's webhook key is a credential like its API key, so it's kept the same way: a `[Credential]` record of its own on
the connection's root, sealed as the unit of work saves it ([A tenant's vendor connection](connections.md)), and rotated
apart from the API key, since vendors rotate signing secrets on their own. The source connects from the root
(`o.ConnectFrom<TRoot, TKey>(keys, secret, ...)`), and the app writes nothing that opens it.

The root holds two slots of the key's record while a rotation overlaps: a rotation writes the slot that isn't the newest,
so the old key verifies until the vendor stops signing with it, and the app's own job clears it after the vendor's window.
No sealed value changes column, and Levee keeps no expiry of its own.

<!-- snippet: connection-webhook-keys -->
```csharp
// Acme's events for the account, signed with a secret Acme rotates apart from the key: two slots, so the old secret verifies
// until Acme stops signing with it. A rotation writes the slot that isn't the newest, so nothing sealed changes column.
public sealed partial class TenantConnection
{
    public Sealed<AcmeWebhookKey>? WebhookKeyA { get; private set; }

    public Sealed<AcmeWebhookKey>? WebhookKeyB { get; private set; }

    public bool NewestWebhookKeyIsB { get; private set; }

    public void RotateWebhookKey(AcmeWebhookKey next)
    {
        NewestWebhookKeyIsB = WebhookKeyA is not null && !NewestWebhookKeyIsB;
        if (NewestWebhookKeyIsB)
        {
            WebhookKeyB = Sealed.Of(next);
        }
        else
        {
            WebhookKeyA = Sealed.Of(next);
        }
    }

    // The app's own job, once Acme stops signing with the old secret: only the newest verifies from here.
    public void EndWebhookKeyOverlap()
    {
        if (NewestWebhookKeyIsB)
        {
            WebhookKeyA = null;
        }
        else
        {
            WebhookKeyB = null;
        }
    }
}
```
<!-- end-snippet -->

The registration names the slots and the member that's the key, each a selection, never computed; `where` is which roots
take deliveries (one it leaves out answers 401); `text` is how the member's text is the key's bytes (`Utf8`, the default,
for an HMAC secret; `Base64` for a key issued encoded, an Ed25519 public key; `StandardWebhooks` for a `whsec_` secret):

<!-- snippet: inbound-scope-registration -->
```csharp
// Acme's events for a tenant's account, read from its connection: bound in the tenant's scope, its keys a secret Acme
// issues as Standard Webhooks do (whsec_), apart from the account's key.
public static IServiceCollection AddAcmeEventsInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<AcmeEventsInbound, AcmeEvent>("acme-events", o => o.ConnectFrom<TenantConnection, AcmeWebhookKey>(
        [c => c.WebhookKeyA, c => c.WebhookKeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: c => c.Enabled));
```
<!-- end-snippet -->

The route's `{connection}` is the root's key, the id its sealed keys are bound to, so the vendor's webhook URL names it
(`/webhooks/acme/3f6c…`); any other spelling of the route is no connection.

### How Levee reads the root

As a delivery is accepted, and again as it's processed, Levee reads the root in a read-only transaction of its own, as the
platform, one snapshot throughout: the route names only the row's key, not its owner, so the row can't be read "under its
own isolation" before it's found. In that transaction it:

- **finds the row** by its key, and asks the app's `where` of it;
- **proves the table's isolation** from its policies, once per database: row-level security forced, and exactly the
  policies one of Levee's installers writes (their commands, roles, predicates as Postgres prints them, and dependencies on
  Levee's own functions and the owner's column). `EnableScopeIsolation` binds the delivery `InScope` the row's owner;
  `EnableScopePartitionIsolation` the same, in the partition, never one of its subscopes; `EnableScopeParentIsolation`
  `UnderParent` the owner; `ShareAcrossScopes` to the platform. A table isolated any other way doesn't start;
- **reads the owner** as the database holds it, the column the policy names, as text: what the policy compares, whatever
  the model makes of it;
- **makes the caller:** a `ConnectionInScope` or a `ConnectionUnderParent` (each naming the source and the row, sealed,
  so nothing outside Levee makes or derives one), or, for a root every scope shares, a `SystemPrincipal` named the same
  way. The app's access policy grants it by its source. Each is no one's account, so its writes are recorded as the
  platform acting (`SubjectKind.System`), and a [drain](events.md) counts none of them as a customer's; a scope's or a
  parent's connection is recorded as established by a key (`api_key`), the platform's as the system's own (`none`). A job
  one of its writes enqueues is recorded the same, and runs with no authority of the system's;
- **opens the keys**, as a delivery is accepted and never as it's processed, each under its own row's slot, and hands only
  their bytes to the source's `Verify`, which is trusted with them as a provider's own handlers are with what's on the
  wire; Levee clears its buffers once `Verify` returns.

The namespace is the row and its owner (`public.tenant_connections/3f6c…@scope:acme`): the same through a rotation, another
once the root's owner changes.

### What a vendor is answered

- **401:** no row, one `where` leaves out, no key set, or no key that opens under its own row (its ciphertext changed, or
  copied from another row), each logged as its connection; or a signature none of the keys verifies.
- **503:** the key ring can't reach a key now (its store, or the KMS protecting it, doesn't answer), so the vendor tries
  again: one key that can't be reached may be the one that signed, so it's 503 even when the other opens.

As it's processed, a root gone, left out by `where`, with no key set, or bound otherwise than when its delivery was
accepted is refused `inbound.binding_changed`; nothing is opened, so a delivery accepted before an outage of the key's KMS
still processes in it.

### Three levels

**A scope's** (a tenant's or a project's connection): the source's hook sends operations its caller's scope runs
(`CallerScoped`), never a scope the vendor's payload names.

<!-- snippet: connection-event-contract -->
```csharp
// An event Acme sent for the tenant's account, kept as a note: run in its caller's scope, the tenant's connection the delivery
// came for, never a scope the vendor's payload names.
[Operation("acme.event", "acme-events", Summary = "Keeps an event Acme sent for the tenant's account.", Internal = true, CallerScoped = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepAcmeEvent(Guid Note, string Message) : IOperation<Unit>;
```
<!-- end-snippet -->

**An organization's** (its texting line, a profile of the platform's vendor account): bound under the organization, its
texts written into its projects. Where one vendor key signs every profile, the root's own account is selected
(`account: l => l.Profile`), and `Verify` compares it with the profile the signed body names
(`InboundMaterial.Account`), so one line's delivery replayed to another's route doesn't verify.

<!-- snippet: text-line -->
```csharp
// An organization's texting line: a messaging profile of the platform's vendor account, its webhook key sealed on this row
// and its texts routed into the organization's projects. The organization's own row, so only the platform writes it.
public sealed class TextLine : IAggregateRoot
{
    private TextLine(Guid id, string organization, string profile)
    {
        Id = id;
        Organization = organization;
        Profile = profile;
        Enabled = true;
    }

    public Guid Id { get; private set; }

    public string Organization { get; private set; }

    /// <summary>The vendor's profile the line is: the vendor signs every profile with its account's key, so a delivery names the profile it's for.</summary>
    public string Profile { get; private set; }

    public Sealed<TextsWebhookKey>? WebhookKeyA { get; private set; }

    public Sealed<TextsWebhookKey>? WebhookKeyB { get; private set; }

    public bool NewestWebhookKeyIsB { get; private set; }

    public bool Enabled { get; private set; }

    public uint Version { get; private set; }

    public static TextLine Connect(Guid id, string organization, string profile, TextsWebhookKey key)
    {
        var line = new TextLine(id, organization, profile);
        line.RotateWebhookKey(key);
        return line;
    }

    public void RotateWebhookKey(TextsWebhookKey next)
    {
        NewestWebhookKeyIsB = WebhookKeyA is not null && !NewestWebhookKeyIsB;
        if (NewestWebhookKeyIsB)
        {
            WebhookKeyB = Sealed.Of(next);
        }
        else
        {
            WebhookKeyA = Sealed.Of(next);
        }
    }

    public void EndWebhookKeyOverlap()
    {
        if (NewestWebhookKeyIsB)
        {
            WebhookKeyA = null;
        }
        else
        {
            WebhookKeyB = null;
        }
    }

    public void Disable() => Enabled = false;
}
```
<!-- end-snippet -->

<!-- snippet: webhook-accounts-migration -->
```csharp
// An organization's lines are its own rows, read by its projects and written by the platform; the platform's accounts
// are every scope's, written by the platform alone. Each table's isolation is where its deliveries are bound.
migrationBuilder.EnableScopeParentIsolation(ConnectionModel.TextLinesTable, "Organization");
migrationBuilder.ShareAcrossScopes(ConnectionModel.PlatformAccountsTable);
```
<!-- end-snippet -->

**The platform's** (its CMS, its scheduler): each vendor's account a row of a table every scope shares, each source
selecting its own by `where`. The CMS's deliveries run as the system, at no tenant's level, so what they send is a
`Platform` operation:

<!-- snippet: platform-account -->
```csharp
// A vendor account the platform itself holds (its CMS, its scheduler): no tenant's, so its table is shared across scopes and
// only the platform writes it. Each vendor's is a row, its webhook key sealed on it.
public sealed class PlatformAccount : IAggregateRoot
{
    private PlatformAccount(Guid id, string vendor)
    {
        Id = id;
        Vendor = vendor;
        Enabled = true;
    }

    public Guid Id { get; private set; }

    public string Vendor { get; private set; }

    public Sealed<PlatformWebhookKey>? WebhookKeyA { get; private set; }

    public Sealed<PlatformWebhookKey>? WebhookKeyB { get; private set; }

    public bool NewestWebhookKeyIsB { get; private set; }

    public bool Enabled { get; private set; }

    public uint Version { get; private set; }

    public static PlatformAccount Connect(Guid id, string vendor, PlatformWebhookKey key)
    {
        var account = new PlatformAccount(id, vendor);
        account.RotateWebhookKey(key);
        return account;
    }

    public void RotateWebhookKey(PlatformWebhookKey next)
    {
        NewestWebhookKeyIsB = WebhookKeyA is not null && !NewestWebhookKeyIsB;
        if (NewestWebhookKeyIsB)
        {
            WebhookKeyB = Sealed.Of(next);
        }
        else
        {
            WebhookKeyA = Sealed.Of(next);
        }
    }

    public void EndWebhookKeyOverlap()
    {
        if (NewestWebhookKeyIsB)
        {
            WebhookKeyA = null;
        }
        else
        {
            WebhookKeyB = null;
        }
    }
}
```
<!-- end-snippet -->

<!-- snippet: inbound-cms-registration -->
```csharp
// The platform's CMS account, its row of the accounts every scope shares: its deliveries run as the system, bound to the
// platform. The CMS signs with its secret as written, so the key is its UTF-8.
public static IServiceCollection AddCmsInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<CmsInbound, CmsDocument>("cms", o => o.ConnectFrom<PlatformAccount, PlatformWebhookKey>(
        [a => a.WebhookKeyA, a => a.WebhookKeyB], k => k.Secret, where: a => a.Vendor == "cms" && a.Enabled));
```
<!-- end-snippet -->

<!-- snippet: cms-source -->
```csharp
// The platform's CMS: it signs "{t}.{body}" with its secret, base64 HMAC-SHA256, in "Cms-Signature: t=<seconds>,v1=<signature>".
// What it signs is the body alone, so the event is named from the body (the document's revision), never from a header a replay
// could change. A published document is recorded as the system, at no tenant's level.
public sealed class CmsInbound : IInboundSource<CmsDocument>
{
    public string? EventId(InboundEnvelope envelope)
    {
        try
        {
            using var body = JsonDocument.Parse(envelope.Body);
            return body.RootElement.TryGetProperty("revision", out var revision) && revision.ValueKind == JsonValueKind.String ? revision.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now)
    {
        var parts = (envelope.Header("Cms-Signature") ?? "").Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        if (!parts.TryGetValue("t", out var sent) || !parts.TryGetValue("v1", out var signature) || !InboundSignatures.Fresh(sent, now, TimeSpan.FromMinutes(5)))
        {
            return false;
        }
        var verified = false;
        foreach (var key in material.Keys)
        {
            verified |= InboundSignatures.Equal(Convert.ToBase64String(InboundSignatures.HmacSha256(key, Encoding.ASCII.GetBytes($"{sent}."), envelope.Body)), signature);
        }
        return verified;
    }

    public async Task<Result<Unit>> DeliverAsync(CmsDocument document, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var recorded = await send.WriteAsync("record", new RecordContentPublished(document.Id, document.Type), ct);
        return recorded.IsSuccess ? Unit.Value : recorded.Error;
    }
}
```
<!-- end-snippet -->

<!-- snippet: cms-contract -->
```csharp
// A document the platform's CMS published: a fact of no tenant's, so a Platform operation, recorded as the product event it is.
[Operation("content.published", "system", Summary = "Records a document the platform's CMS published.", Internal = true, Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordContentPublished(string Document, string Type) : IOperation<Unit>;

[ProductEvent("Content Published")]
public sealed record ContentPublished(string Document, string Type);
```
<!-- end-snippet -->

### Moved, and from settings

Moving a root moves its vendor account and whoever holds its keys: a delivery signed with them after the move is the new
owner's, and one accepted as the old owner's isn't processed as the new one's. Between owners that don't trust each other,
the new owner rotates to a key of its own and ends the overlap before the root is enabled, or connects a new root. An event
processed under the old owner, posted again after the move, is another delivery under the new owner's namespace.

A key the app's settings hold, not a connection's, stays `o.Connect`'s: read from its `[Settings]` record, made into
its `InboundConnection` where the app composes. Switching a source from `Connect` to `ConnectFrom` changes its
deliveries' namespace and caller, so those still pending are refused `inbound.binding_changed`: let them settle first.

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

Every operation the hook sends through its `InboundSender` is held to the binding the delivery was accepted under,
before its handler reads anything: its scope, a partition of its parent, which the unit of work pins, or, bound to the
platform, no tenant's scope; so is every job its handlers enqueue and every stream they open, whatever the policy would
let the caller reach, and a handler that sends or opens a stream as anyone but the delivery's caller is refused. A payload
naming another tenant is refused `scope.violation`. Not yet held: a send the hook itself makes as another principal (a
Composition service that dispatches as its own), and each item of a stream as it's read, which runs as the stream's
caller; [for 0.9.0](decisions/a-deliverys-caller-through-its-hook-and-its-streams.md).

- **`WriteAsync(step, write)`**: a write, kept under the delivery, the step and what it is, in the write's own transaction,
  so a run that dies after it committed is answered what it committed on the next attempt, its handler not run again. Its
  operation is one that may run again: one declaring `Idempotency.None` is a bug.
- **`DecideAsync(step, read, decides)`**: a read whose answer decides what follows (where a text is routed), recorded once
  it decides and read back on every attempt after, so a rerun takes the same route. One that doesn't decide yet answers
  `inbound.undecided`, recording nothing, and the delivery is tried again later.
- **`ReadAsync(read)`**: a read sent now, whose answer may differ on every attempt.

## A vendor account the platform holds

A vendor account no tenant or organization holds (the platform's own CMS, its scheduler, its own payments account) binds
its deliveries to the platform: a root every scope shares (`ShareAcrossScopes`) is bound `InboundBinding.Platform`, its
caller a `SystemPrincipal` Levee names for the source and the row ([From a connection](#from-a-connection)). Its deliveries run as the system at no tenant's level, so the hook sends only operations that are `Platform`
(across every scope) or `Unscoped` (only what every scope shares): one in a tenant's scope is refused `scope.violation`,
whatever the policy lets the system do, and one at a parent's level `scope.caller`, since the system is held to no parent.

<!-- snippet: inbound-platform-source -->
```csharp
// The platform's own scheduler account, a Standard Webhooks vendor: its tick starts the nightly digests, as the system.
public sealed class SchedulerInbound : IInboundSource<SchedulerTick>
{
    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    // A tick names no tenant: starting every tenant's digest is the platform's to do, so it's a Platform operation.
    public async Task<Result<Unit>> DeliverAsync(SchedulerTick tick, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        if (tick.Job != "nightly-digests")
        {
            return Unit.Value;
        }
        var started = await send.WriteAsync("start", new StartNightlyDigests(tick.Day), ct);
        return started.IsSuccess ? Unit.Value : started.Error;
    }
}
```
<!-- end-snippet -->

<!-- snippet: inbound-platform-registration -->
```csharp
// The platform's scheduler account, one row of the accounts every scope shares: its ticks run as the system, bound to the
// platform, and send only Platform or Unscoped operations. The CMS's account is another row, selected by its own `where`.
public static IServiceCollection AddSchedulerInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<SchedulerInbound, SchedulerTick>("scheduler", o => o.ConnectFrom<PlatformAccount, PlatformWebhookKey>(
        [a => a.WebhookKeyA, a => a.WebhookKeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: a => a.Vendor == "scheduler" && a.Enabled));
```
<!-- end-snippet -->

The binding holds the level an operation runs at, not which rows its handler reaches: a `Platform` operation reads and
writes any tenant's rows, as every platform operation may, and only a platform transaction writes a table every scope
shares (`LeveeSchema.Shared`), which an `Unscoped` one only reads. The jobs its handlers enqueue are held to that level as
they're enqueued; each runs after as any platform or unscoped job does. A connection bound to the platform whose caller
isn't the system is the app's bug, thrown as it's accepted; one whose caller is no longer the system by the time its
delivery is processed is refused `inbound.binding_changed`. Its deliveries are the platform's to list and replay: no
tenant's operation sees them.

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
webhook dropped or for a vendor with none, is [for 0.9.0](decisions/a-vendor-polled-into-the-inbox.md);
[a connection held open](decisions/a-vendors-held-connection.md) (a socket a vendor pushes over) is held.

## What holds it

- **The database:** the inbox is Levee's table, reached only through its functions. A job that processes a delivery is
  made by the inbox's accept alone, as its owner, so no caller queues processing of a delivery it didn't accept. A
  delivery's write is held to its job's attempt and to the subject and scope it was accepted under (no tenant's, as the
  system, for the platform's), so a superseded worker's
  write rolls back. [LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits) refuses the inbox's functions and
  its mark (`levee.inbound`) to the app's SQL.
- **The build:** a `Connect` that reaches Data Protection itself, opening a key the app keeps protected by hand
  ([LEVEE126](rules.md#levee126-a-webhook-key-the-connection-keeps-is-opened-by-levee)).
- **Startup:** a source with no `Connect` or `ConnectFrom`, or both, a `ConnectFrom` whose keys, key member or account
  aren't selections of the root's own members (or whose key member isn't `[Secret]`), options out of bounds, or a source
  registered twice stop the app as it composes; a Host with a source and no args protector, over an inbox from before
  0.0.1-alpha.6.9, or with a root its context doesn't map, a column it names unmapped, or a table not isolated as one of
  Levee's installers isolates one, doesn't start ([startup checks](reference/startup-checks.md)).
- **At run time:** a read sent as a write, a write sent as a read, a decision that can't be recorded, a connection
  bound under a parent its principal isn't held to, a connection bound to the platform whose caller isn't the system, deliveries read or replayed outside a handler, a replay from a read,
  and a send from a delivery's handler as anyone but the delivery's caller (a record a Composition class sends as the system) ([run-time checks](reference/run-time-checks.md)).

## Your choice

How a delivery is verified and named (the source's `Verify` and `EventId`, with `InboundSignatures` for Standard
Webhooks and the primitives), the connection's aggregate (who owns it, its slots, when an overlap ends, which roots take
deliveries), or a key from settings (`Connect`), what a delivery does
(`DeliverAsync`), and each source's `MaxAttempts`, `Retain`, `ReplayFor`, `MaxBytes` and `Queue`. A vendor that needs an
operation's result in its answer is a hand-written route ([A webhook](clients.md#a-webhook)), answered synchronously.

## Not here

- [A vendor's connection held open](decisions/a-vendors-held-connection.md): a socket a vendor pushes over is the
  app's own hosted service, each envelope sent through the dispatcher as the connection.
