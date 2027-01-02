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
public sealed partial class TextsInbound : IInboundSource<VendorText>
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

        ReceiveText Receive(string project) => new(project, delivery.EventId, text.Line, text.Phone, text.Body);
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

What the hook sends names no connection: its handler takes the one the delivery came for from its caller,
`context.PrincipalAs<ConnectionInScope>().Connection` (`ConnectionUnderParent`, for a parent's, as here), the root's key the
route named. The database holds the write to the connection's scope or parent, but not the connection a row names: a foreign
key is checked across every tenant's rows, so one an input named could be another tenant's.

<!-- snippet: parent-handed-write-handler -->
```csharp
internal sealed class ReceiveTextHandler(IPartitionClaims claims, IInbox inbox) : IOperationHandler<ReceiveText, TextReceived>
{
    public async Task<Result<TextReceived>> HandleAsync(ReceiveText operation, OperationContext context, CancellationToken ct)
    {
        // The line is the caller's, never an input's: the database holds the write to the organization, but a foreign key
        // finds any organization's line.
        var line = context.PrincipalAs<ConnectionUnderParent>().Connection;
        // Once per delivery across the organization: a redelivery is answered, and written nowhere.
        if (!(await claims.ClaimAsync(ClaimKind.Dedup, $"event:{line}:{operation.EventId}", ct)).Acquired)
        {
            return new TextReceived(Duplicate: true);
        }
        // The conversation stays where it began: begun in another project since the route was read, this write fails, its
        // claims rolled back with it, and the route sends it there.
        var route = await claims.ClaimAsync(ClaimKind.Route, $"conversation:{operation.Line}:{operation.Phone}", ct);
        if (route.Partition != context.Scope.Partition)
        {
            return Error.Conflict("routing.elsewhere", "The conversation began in another project.")
                with { Fields = new Dictionary<string, IReadOnlyList<string>> { ["project"] = [route.Partition] } };
        }
        await inbox.AddAsync(context.NewId(), operation.Project, $"{line}", operation.EventId, operation.Line, operation.Phone, operation.Body, ct);
        return new TextReceived(Duplicate: false);
    }
}
```
<!-- end-snippet -->

The inbox is a module of Levee's own: `Levee.Inbound`, referenced from the Adapter project that declares the app's context
([LEVEE210](rules.md#levee210-a-module-of-levees-own-is-referenced-where-the-apps-context-is)) and installed by the owner's
`LeveeSchema.Modules(LeveeComposition.Modules)`, after the migrations and before the grants
([A module of Levee's own](modules.md#a-module-of-levees-own)); its webhook route is its Host side, `Levee.Inbound.Host`,
referenced by each Host that maps one (below). A Host with a source and no module doesn't start.

Its registration where the app composes, from the connection a delivery names: the app's own aggregate, its webhook keys
sealed on it, which Levee reads, binds and opens itself ([From a connection](#from-a-connection)). Beside the module, what
a source takes, each the app's for its reason:

1. **The source, in a Projection.** It reads a vendor's wire and writes only through the pipeline (`send.WriteAsync`), so
   it sees Contracts alone, never the app's data or adapters ([Roles](shape.md#roles)); an app with no Projection yet adds
   one, as for [a public API](clients.md#a-public-api).
2. **Its registration, in the Composition** (`AddLeveeInbound`, below), which references that Projection, and its route
   in each Host that maps it (`o.Webhook<TSource>(pattern)` in its `AddLeveeHost`, mapped by `MapLeveeHost`): which processes accept and process deliveries is the app's.
3. **Oxbow's args protector, `.AddArgsEncryption(...)` on `AddLeveeOxbow(...).AddLeveeJobs()`**, over the key ring every node
   shares ([Deploying](deploying.md#every-replica)): what a source accepts is kept sealed ([Sealed](#sealed)), and only
   the app knows where its key ring lives and how it's protected ([Operations](operations.md#you-write) shows it whole).
   `Levee.Inbound` brings `Oxbow.DataProtection` at the version of Oxbow it takes, so the app pins nothing for it. Without
   the protector, the Host doesn't start, and nor does a pipeline test's.

```xml
<!-- the Adapter project that declares the app's context -->
<PackageReference Include="Levee.Inbound" />
<!-- each Host that maps a webhook -->
<PackageReference Include="Levee.Inbound.Host" />
```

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
.Webhook<TextsInbound>("/webhooks/texts/{connection}") // kept, answered, then processed as the connection
```
<!-- end-snippet -->

**Held:** the route reads the body once under its cap, verifies it with the connection's keys, keeps it with its
processing and answers 2xx only once that commits, never 4xx for the payload's shape; the inbox is Levee's table, reached
only through its functions ([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits)); a Host with a source and
no args protector, or without the inbound module, doesn't start ([startup checks](reference/startup-checks.md#inbound)).
**You decide:** how a delivery is verified and named (`Verify`, `EventId`), what it does (`DeliverAsync`), and the route's
path, apart from the operations' `POST {name}` and any route of the app's that takes the same requests: a route with
`{connection}` is left to routing, never compared as the Host starts
([one check for every route Levee maps](decisions/one-check-for-every-route-levee-maps.md)).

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

The registration is Composition's: it names the Domain root the connection is kept in, which a Host never names
([LEVEE013](rules.md#levee013-the-host-reaches-the-application-only-through-the-dispatcher), whose section has the steps
for an app made without a Composition project). It names the slots and the member that's the key, each a selection, never
computed; `where` is which roots take deliveries (one it leaves out answers 401); `text` is how the member's text is the key's bytes (`Utf8`, the default,
for an HMAC secret; `Base64` or `Hex` for a key issued encoded, an Ed25519 public key; `StandardWebhooks` for a `whsec_`
secret):

<!-- snippet: inbound-scope-registration -->
```csharp
// Acme's events for a tenant's account, read from its connection: bound in the tenant's scope, its keys a secret Acme
// issues as Standard Webhooks do (whsec_), apart from the account's key. Polled too, for what the webhook drops.
public static IServiceCollection AddAcmeEventsInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<AcmeEventsInbound, AcmeEvent>("acme-events", o =>
    {
        o.ConnectFrom<TenantConnection, AcmeWebhookKey>([c => c.WebhookKeyA, c => c.WebhookKeyB], k => k.Secret, InboundKeyText.StandardWebhooks,
            where: c => c.Enabled);
        o.PolledBy<AcmeEventsPoll>(TimeSpan.FromMinutes(15));
    });
```
<!-- end-snippet -->

The route's `{connection}` is the root's key, the id its sealed keys are bound to, so the vendor's webhook URL names it
(`/webhooks/acme/3f6c…`); any other spelling of the route is no connection.

**Held:** a `Connect` that opens a key through Data Protection itself fails the build
([LEVEE126](rules.md#levee126-a-webhook-key-the-connection-keeps-is-opened-by-levee)); a `ConnectFrom` whose keys, key
member or account aren't selections of the root's own members, or whose key member isn't `[Secret]`, stops the app as it
composes ([run-time checks](reference/run-time-checks.md#inbound)), and a root's table not isolated as one of Levee's
installers isolates one doesn't start ([startup checks](reference/startup-checks.md#inbound)); the keys are opened by
Levee alone, as a delivery is accepted. **You decide:** the connection's aggregate, its two slots and when an overlap
ends, `where`, the key's text, and the access policy granting `ConnectionInScope` or `ConnectionUnderParent`.

### How Levee reads the root

As a delivery is accepted, and again as it's processed, Levee reads the root in read-only transactions of its own, as the
platform, each one snapshot throughout: the route names only the row's key, not its owner, so the row can't be read "under its
own isolation" before it's found. An unheld root is read in one; a held one in three as it's accepted (whether its table is
held, the read that finds the row, the one that opens its keys), each its own snapshot. In them it:

- **finds the row** by its key, through the model's own query of its entity (its query filters, then the app's `where`,
  if any), as listing the roots does;
- **proves the table's isolation** from its policies, once per database: row-level security forced, and exactly the
  policies one of Levee's installers writes (their commands, roles, predicates as Postgres prints them, and dependencies on
  Levee's own functions and the owner's column). `EnableScopeIsolation` binds the delivery `InScope` the row's owner;
  `EnableScopePartitionIsolation` to the owner's partition, its own key or any of its subscopes, since the row is every
  subscope's, and `EnableScopePartitionReadOnly` the same, the row written by the platform alone; `EnableScopeParentIsolation` `UnderParent` the owner; `ShareAcrossScopes` to the platform. A table isolated
  any other way doesn't start;
- **reads the owner** as the database holds it, the column the policy names, as text: what the policy compares, whatever
  the model makes of it; and, where the table is held by holder, the row's holder the same way
  ([An agent's own connection](#an-agents-own-connection));
- **makes the caller:** a `ConnectionInScope` (its scope the partition, for a partition's root) or a `ConnectionUnderParent` (each naming the source and the row, sealed,
  so nothing outside Levee makes or derives one), or, for a root every scope shares, a `SystemPrincipal` named the same
  way. The app's access policy grants it by its source. Each is no one's account, so its writes are recorded as the
  platform acting (`SubjectKind.System`), and a [drain](events.md) counts none of them as a customer's; a scope's or a
  parent's connection is recorded as established by a key (`api_key`), the platform's as the system's own (`none`). A job
  one of its writes enqueues is recorded the same, and runs with no authority of the system's;
- **opens the keys**, as a delivery is accepted and never as it's processed, each under its own row's slot, and hands only
  their bytes to the source's `Verify`, which is trusted with them as a provider's own handlers are with what's on the
  wire; Levee clears its buffers once `Verify` returns.

The namespace is the row and its owner (`public.tenant_connections/3f6c…@scope:acme`), and its holder where it has one
(`public.agent_connections/3f6c…@holder:8f629dcb…@scope:acme`, the holder named by its SHA-256, since the namespace keys the
inbox's indexes, which a long holder would overflow; the receipt keeps the holder itself): the same through a rotation, another
once the root's owner or holder changes.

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

**A partition's** (a tenant whose live and test modes share one connection, its root isolated by the tenant): the hook
sends into whichever scope of the partition the event belongs to, named from `InboundDelivery.Partition` (a poll's read,
from `InboundPoll.Partition`), and Levee refuses any other partition `scope.violation`. Which subscope is "live" is the
app's: name it from the record, so every attempt names the same one, or record it with `DecideAsync` when it's read from
state that may change, since a write sent to another scope on a later attempt is another write. The access policy grants
the connection where `request.Scope.Partition == c.Scope`. A delivery accepted before 0.10.0 stays bound to the
partition's own key, as it was accepted, and its `Partition` is null.

<!-- snippet: connection-partition-contract -->
```csharp
// A payment Acme made for a tenant's account, kept in the mode it was made in: the scope the hook names, one of the tenant's
// own, which Levee holds the tenant's connection to.
[Operation("acme.payment", "acme-payments", Summary = "Keeps a payment Acme made for the tenant's account.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepAcmePayment(string Scope, Guid Payment, decimal Amount) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}
```
<!-- end-snippet -->

<!-- snippet: inbound-partition-source -->
```csharp
// Acme's payments for a tenant whose live and test modes share one connection, its root isolated by the tenant: each kept in
// the mode Acme made it in, named from the event, so every attempt names the same one. Levee holds it to the tenant.
public sealed class AcmePaymentsInbound : IInboundSource<AcmePayment>
{
    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(AcmePayment payment, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        // Null only for a delivery kept before its root bound the tenant whole: held, as it was accepted, to the tenant's own key.
        if (delivery.Partition is not { } tenant)
        {
            return Error.Forbidden("acme.unbound", "The payment was accepted for the tenant's own key, not one of its modes.");
        }
        var kept = await send.WriteAsync("keep", new KeepAcmePayment(WorkScope.Partitioned(tenant, payment.Live ? "live" : "test"), payment.Id, payment.Amount), ct);
        return kept.IsSuccess ? Unit.Value : kept.Error;
    }
}
```
<!-- end-snippet -->

**An organization's** (its texting line, a profile of the platform's vendor account): bound under the organization, its
texts written into its projects, each project's own key or any of its subscopes (`WorkScope.Partitioned(project, "live")`),
and refused `scope.parent` in a project of another organization. Where one vendor key signs every profile, the root's own account is selected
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

### Several roots

A vendor whose connections the app keeps in more than one table (an organization's lines and a tenant's own accounts) is one
source over each, every root named where the app composes (`o.ConnectFrom<TRoot, TKey>("<your-root>", ...)`,
`o.PollFrom<TRoot>("<your-root>", where)`), so a webhook's route, a poll and a hook can say which root a connection is a row
of: two tables may hold one Guid, and each is its own connection, its own namespace and cursor. Polled, each root is
polled whole unless a `PolledPer` names it, and the poll reads which it's reading from `InboundPoll.Root`.

<!-- snippet: inbound-roots-registration -->
```csharp
// A partner whose connections are kept in two tables, an organization's lines and a tenant's own accounts: one source over
// both, each root named, so its webhook's route, its poll and its hook say which a connection is.
public static IServiceCollection AddPartnerTextsInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<PartnerTextsInbound, VendorText>("partner-texts", o =>
    {
        o.ConnectFrom<TextLine, TextsWebhookKey>("lines", [l => l.WebhookKeyA, l => l.WebhookKeyB], k => k.Secret, InboundKeyText.StandardWebhooks,
            where: l => l.Enabled);
        o.ConnectFrom<TenantConnection, AcmeWebhookKey>("tenants", [c => c.WebhookKeyA, c => c.WebhookKeyB], k => k.Secret, InboundKeyText.StandardWebhooks,
            where: c => c.Enabled);
    });
```
<!-- end-snippet -->

<!-- snippet: inbound-roots-source -->
```csharp
// A partner's texts, to an organization's line or to a tenant's own account: signed alike (Standard Webhooks), so verified as
// one, then processed by the root the connection is a row of.
public sealed class PartnerTextsInbound : IInboundSource<VendorText>
{
    private readonly TextsInbound _texts = new();

    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(VendorText text, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        if (delivery.Root == "lines")
        {
            return await _texts.DeliverAsync(text, delivery, send, ct);
        }
        var kept = await send.WriteAsync("keep", new KeepAcmeEvent(delivery.Id, text.Body), ct);
        return kept.IsSuccess ? Unit.Value : kept.Error;
    }
}
```
<!-- end-snippet -->

Each root takes webhooks on a route of its own, which names it; a route kept from before the second root was added is mapped
again as it was, with its first root's name, so the URLs the vendor holds don't change. A route naming no root, on a source
with several roots that take webhooks, stops the app as it's mapped; one root with a key beside roots only polled still takes
its plain route.

<!-- snippet: inbound-roots-map -->
```csharp
// A route per root of a source over two tables: the lines' route kept as it was, the tenants' a route of its own.
public static LeveeHostOptions PartnerTexts(this LeveeHostOptions host) => host
    .Webhook<PartnerTextsInbound>("/webhooks/partner/{connection}", "lines")
    .Webhook<PartnerTextsInbound>("/webhooks/partner/tenants/{connection}", "tenants");
```
<!-- end-snippet -->

`InboundDelivery.Root` and `InboundPoll.Root` name the root (null for a source's only one), as the hook above routes by it. A delivery is processed against
the root its kept namespace names, never whichever table holds its Guid now; a Host whose configuration hasn't that root
leaves the delivery, its attempts counting, for one that has. A source's roots are changed as a deploy of their own: every
Host running the source switches together, or its queue isn't worked across the switch, since a Host on the older
configuration sweeps the cursors of a root it doesn't know (each read again from the start, what was kept answered as its
duplicate while the inbox keeps it) and spends its deliveries' attempts. A held socket's source keeps one root: its adapter
opens one root's credential.

**Held:** several roots any of them unnamed or two named alike stop the app as it composes, and two roots of one source
in one table stop the Host's start ([startup checks](reference/startup-checks.md#inbound)); a route naming no root, on a
source with several that take webhooks, or a root it doesn't have, stops the app as it's mapped
([run-time checks](reference/run-time-checks.md#inbound)). **You decide:** each
root's name, the route each takes webhooks on, and how the hook tells them apart (`InboundDelivery.Root`).

### An agent's own connection

Inside a project, an app's agents (a source, a destination) may each hold their own vendor account: the root's table is held
by holder over its scope's isolation ([A holder inside a scope](postgres.md#a-holder-inside-a-scope)), each row naming its agent.
Nothing changes in the source's registration: `ConnectFrom`, `PollFrom` and `HoldFrom` read such a root as any other, and its
key is sealed as the agent's own row's, connected by the agent itself or by an operation reaching every holder.

<!-- snippet: holder-migration -->
```csharp
// Each agent's connections in its project: the project's scope first, then the holder inside it. A row with no holder is the project's.
migrationBuilder.EnableScopeIsolation("agent_connections", "Project");
migrationBuilder.EnableScopeHolderIsolation("agent_connections", "Holder");
```
<!-- end-snippet -->

- **Its caller holds the row's holder:** a `ConnectionInScope` whose `Holder` is the row's, an `IHeldPrincipal`, so what the
  hook sends runs as that agent in the project, sees its own rows and the project's unheld ones, never a sibling agent's; a job
  it enqueues runs holding it, and the access policy grants it by its `Source` as ever. A row with no holder is the project's,
  its caller holding none.
- **Each agent's deliveries are its own:** the same event id sent to two agents' connections is two deliveries; a poll keeps a
  cursor, a held socket a claim, per agent; a child polled per root is polled only where its holder is its root's.
- **Its keys are opened only as its agent:** the row is found in a read reaching every holder, which opens nothing, then read
  again and its keys opened holding only the row's holder. A row given to another agent between the two is no connection.
- **Listed and replayed by its agent:** `IInboundDeliveries` shows a held delivery to its holder, or an operation reaching every
  holder, alone.
- **Moved to another agent,** a row is another connection: what its last agent's connection kept and hadn't processed is refused
  `inbound.binding_changed`, and its key is sealed again under its new agent as the row is saved. **Given back** to an agent it
  had before, it's that agent's connection again: what it kept then and hadn't processed is processed, and an event id it saw is
  a duplicate. A different vendor account for that agent is a new row, with a key of its own, never the old row given back.

Holding an existing root's table by holder is a deploy of its own: once every Host runs a release that binds held roots, run
the migration, then restart every Host, which proves each root's table as it starts. A root's table isolated by partition
isn't held by holder: a holder acts in its own scope's key alone, so it couldn't write in the partition's subscopes, and the
Host doesn't start.

### Moved, and from settings

Moving a root moves its vendor account and whoever holds its keys: a delivery signed with them after the move is the new
owner's, and one accepted as the old owner's isn't processed as the new one's. Between owners that don't trust each other,
the new owner rotates to a key of its own and ends the overlap before the root is enabled, or connects a new root. An event
processed under the old owner, posted again after the move, is another delivery under the new owner's namespace.

A key the app's settings hold, not a connection's, stays `o.Connect`'s: read from its `[Settings]` record, made into
its `InboundConnection` where the app composes. Switching a source from `Connect` to `ConnectFrom` changes its
deliveries' namespace and caller, so those still pending are refused `inbound.binding_changed`: let them settle first. One whose
connection the settings named by a Guid is read as a root's row whose namespace no root begins with, which Levee can't tell
from a root a Host from before hasn't configured yet: it's tried again as a rolling deploy's would be, and ends
`inbound.attempts_spent`.

## Signed with Ed25519

Some vendors sign with a key pair rather than a shared secret: Telnyx signs `{timestamp}|{body}` with Ed25519, Discord's
interactions `{timestamp}{body}`. The connection keeps the vendor's public key as it would a secret, sealed in its slots
and opened by Levee, `InboundKeyText.Base64` for a key issued base64 (Telnyx's), `Hex` for one issued as hex (Discord's),
and the source verifies with `InboundSignatures.Ed25519`: the timestamp's header and its window (5 minutes unless it's
given another), the signature's header and how the vendor writes it, and what separates the timestamp from the raw body.
Any of the keys verifies it, so a key rotates as a secret does; a key that isn't one (a key's text read as `Utf8`)
verifies nothing, so the delivery answers 401.

<!-- snippet: inbound-ed25519-source -->
```csharp
// The platform's number on Telnyx, which signs "{timestamp}|{body}" with Ed25519: verified with the account's public keys, either
// while one rotates, and named by the event id the signed body carries. Its texts are routed as the short code's are.
public sealed class TelnyxInbound : IInboundSource<TelnyxMessage>
{
    public string? EventId(InboundEnvelope envelope)
    {
        try
        {
            using var body = JsonDocument.Parse(envelope.Body);
            return body.RootElement.TryGetProperty("data", out var data) && data.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                ? id.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) =>
        InboundSignatures.Ed25519(envelope, material, now, "telnyx-signature-ed25519", InboundSignatureText.Base64, "telnyx-timestamp", separator: "|");

    public async Task<Result<Unit>> DeliverAsync(TelnyxMessage message, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        // Telnyx posts an outbound text's status to the same webhook, in the same shape: only a received one is a text to route.
        if (message.Data.EventType != "message.received")
        {
            return Unit.Value;
        }
        var text = message.Data.Payload;
        var route = await send.DecideAsync("route", new RouteShortCodeText(text.Text.Split(' ', 2)[0]), r => r.Project is not null, ct);
        if (!route.IsSuccess)
        {
            return route.Error;
        }
        var project = route.Value.Project!;
        var handed = await send.HandToAsync(project, ct);
        if (!handed.IsSuccess)
        {
            return handed.Error;
        }
        var received = await send.WriteAsync("receive",
            new ReceiveShortCodeText(WorkScope.Partitioned(project, "live"), delivery.Connection, delivery.EventId, text.From.PhoneNumber, text.Text), ct);
        return received.IsSuccess ? Unit.Value : received.Error;
    }
}
```
<!-- end-snippet -->

<!-- snippet: inbound-ed25519-registration -->
```csharp
// The platform's Telnyx account, another row of the accounts every scope shares: its keys are Telnyx's public keys, issued
// base64, sealed and opened as any webhook key is. Telnyx names members snake_case.
public static IServiceCollection AddTelnyxInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<TelnyxInbound, TelnyxMessage>("telnyx", o =>
    {
        o.ConnectFrom<PlatformAccount, PlatformWebhookKey>([a => a.WebhookKeyA, a => a.WebhookKeyB], k => k.Secret, InboundKeyText.Base64,
            where: a => a.Vendor == "telnyx" && a.Enabled);
        o.Naming = JsonKnownNamingPolicy.SnakeCaseLower;
    });
```
<!-- end-snippet -->

.NET has no Ed25519 of its own, so Levee verifies with its own, verification alone, held to RFC 8032's vectors and to
Wycheproof's corpus, and as strict as libsodium: no signature that can be altered and still verify, no key of small order.
`InboundSignatures.Ed25519(publicKey, signature, parts)` is the same check over a message a vendor builds otherwise.
Discord wants an interaction's response in the answer to it, so an interaction is a hand-written route
([A webhook](clients.md#a-webhook)), its caller made by the same check.

## Answered once it's kept

The route reads the body once, under the source's cap (`MaxBytes`, 413 over it, as it arrives too), reads the connection
the route names, verifies the delivery with that connection's material, names it from what the signature covers, and keeps
it, sealed, with the job that processes it. Then it answers:

- **2xx:** kept, or a duplicate of one kept (the same event under the same connection's namespace, for as long as
  `Retain` after it was last received), or declined by the source's filter, keeping nothing
  ([Declined before it's kept](#declined-before-its-kept)).
- **401:** no such connection, or a signature that doesn't verify (a stale timestamp included). Nothing is kept.
- **413:** a body over the cap.
- **503:** the connection's store or the inbox unavailable: the vendor retries.

Never 4xx for the payload's shape: a payload that doesn't read as the source's record is kept and rejected, not refused
back to a vendor that would retry it or give up on the endpoint. The record is read tolerantly, so a member the vendor adds
reaches the hook. A member the vendor may leave out has a default, `string? Phone = null`: nullable says its value may be
null, the default says it may be absent. A record's constructor parameter with no default (or a `required` property) that
a payload leaves out doesn't read (`it lacks phone`), and the delivery is rejected, answered 2xx as every kept delivery
is; a property the constructor doesn't take is left as it's initialized. Its members are read as camelCase, unless the
source says how its vendor names them, `o.Naming` on its `AddLeveeInbound` (`JsonKnownNamingPolicy.SnakeCaseLower` for
`message_id`), or a member says it, `[JsonPropertyName]`; a poll's record is written the same way before it's read back.

A delivery's event id comes from what its signature covers (a signed header, a member of the signed body), never the
bound record. One that names no event is kept and rejected, unless the source identifies deliveries by their body's hash
(`IdentifyByBody`): then two identical events are one delivery, and one event encoded twice is two.

## Declined before it's kept

A vendor whose webhooks are account-wide posts every connection what isn't its own too: each such delivery would be kept,
queued and processed only for the hook to find it isn't the app's. A webhook's source that also implements
`IInboundFilter<TRecord>` is asked, after the delivery verifies and before anything of it is kept, whether the inbox keeps it:
one it declines is answered 2xx, so the vendor doesn't retry it, and keeps no row, no dedupe marker and no job.

<!-- snippet: inbound-filter -->
```csharp
// The vendor posts each of its account's texts to every profile's webhook: one sent to a number none of the organization's lines
// is, is declined before it's kept, by one read at the organization's level as its line. A read that fails keeps it.
public sealed partial class TextsInbound : IInboundFilter<VendorText>
{
    public async Task<bool> KeepsAsync(VendorText text, InboundArrival arrival, CancellationToken ct) =>
        await arrival.ReadAsync(new HoldsNumber(text.Line), ct) is not { IsSuccess: true, Value: false };
}
```
<!-- end-snippet -->

Its one lookup is a read, sent as the connection through `arrival.ReadAsync`, so it's held where the connection's deliveries
are and the database isolates it as the hook's sends are; a read at the organization's level here:

<!-- snippet: inbound-filter-lookup -->
```csharp
// What an organization's filter reads before a text is kept: one indexed read at its level, of its own lines alone.
[Operation("texts.holds_number", "webhook", Summary = "Whether one of the organization's lines is the number a text was sent to.", Level = ScopeLevel.Parent,
    Internal = true)]
public sealed record HoldsNumber(string Number) : IOperation<bool>;
```
<!-- end-snippet -->

The filter gets the record as the hook would, and the arrival: the connection as the route named it, its `Binding`
(`Scope`, `Parent`), `Partition` and `Root`, and the envelope, whose headers outlive the request. A source without one
neither reads the record nor waits: its deliveries are kept as before. A delivery the vendor sends again is filtered again,
before it's found a duplicate.

**Bounded, and open on failure.** The filter runs detached, in a scope of its own, for at most `o.FilterTimeout` (a second
by default, at most 5): one that blocks or ignores its token holds the answer no longer. The delivery is kept, as if the
filter had kept it, when the filter runs past its timeout, throws, answers false while any read it sent failed (a read
below it included) or still runs, or gets a body that doesn't read as the record (kept and rejected, as without a
filter). At most 16 of a source's filters and their reads run at once, a lookup that outlived its timeout included, so a
filter that blocks holds a bounded share of the pool, never all of it; past it, a delivery is kept without asking, and a
read is answered `inbound.filter_busy`. A read the filter left running when it answered is cancelled. Each is logged at `Warning` by source, why and the exception's type, never its
message or the payload, and counted (below), a filter that answered true over a failed read included, so a lookup that's
down is seen. The request's own cancellation ends it as it ends any delivery's acceptance.

**It only reads.** Whatever runs from the filter, at any depth and after its timeout: a write is refused, a job or a process
isn't enqueued or started, a stream isn't opened, no vendor is sent anything (a lookup or a billed read included) and no
usage is reported; each refusal keeps the delivery, whether or not the filter catches it. A `[Cached]` read answers from the
cache, and fills it only outside a filter. What the filter's reads ran is logged with the exception's type alone. An
`IOperationOutcome` is told of its reads as of any operation's.

**Webhooks only.** A poll's or a held socket's deliveries are never filtered, and a source that takes no webhook and
implements the filter stops the app as it composes. A source that's polled too may keep by its poll what its webhook
declined: what the poll reads is the app's to leave out. `dotnet levee dev inbound` replays through the same route, and
says when the filter declined it.

**Held:** the filter runs only on a webhook's verified delivery, an unsigned or forged one refused before it; what it runs
is refused any write, job, process, stream, vendor send or usage report, at any depth and past its timeout
([run-time checks](reference/run-time-checks.md#inbound)); a timeout, a throw, a failed or unfinished read, a body that
doesn't read, or too many running keeps the delivery. **You decide:** what's the app's (the filter's answer and its one read),
and `FilterTimeout`.

## Processed as the connection

Which connection, and so which caller, is the registration's, where the app composes: `ConnectFrom` names the root and
its key slots ([From a connection](#from-a-connection)), or `o.Connect` makes one from a key in settings
([Moved, and from settings](#moved-and-from-settings)):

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

The delivery is processed by Levee's jobs, as the connection's principal. Connect is read again first: a connection gone,
or bound otherwise than when the delivery was accepted (another namespace, another scope or parent, another subject), is
refused `inbound.binding_changed`, never processed as whoever holds it now. A connection reassigned to another owner gets
a new namespace, so an event id its last owner's vendor account used is another delivery under the new one.

Every operation the hook sends through its `InboundSender` is held to the binding the delivery was accepted under,
before its handler reads anything: its scope, a scope of its partition, a partition of its parent, which the unit of work pins, or, bound to the
platform, no tenant's scope until its hook hands it to one partition, and that partition's scopes after; so is every
stream its handlers open, what its items send included, and every job they enqueue or process they start, as it's
enqueued and again as it runs later: what its handler or its steps send, a job it enqueues next and a discard of its end
included, whatever the policy would let the caller reach. A payload naming another tenant is refused `scope.violation`,
by the delivery or by its job as it runs.
Whatever runs for the delivery sends only as its caller: a handler, each item of a stream one opens, a job or a process
it enqueued or started, the hook itself, and a task any of these left running, a Composition service one calls that
dispatches as its own included. A send or a stream opened there as anyone else, in the same scope or not, is refused
before it runs. A job or a process a delivery enqueued before 0.11.0 carries no binding, and runs as it did.

- **`WriteAsync(step, write)`**: a write, kept under the delivery, the step and what it is, in the write's own transaction,
  so a run that dies after it committed is answered what it committed on the next attempt, its handler not run again. Its
  operation is one that may run again: one declaring `Idempotency.None` is a bug.
- **`DecideAsync(step, read, decides)`**: a read whose answer decides what follows (where a text is routed), recorded once
  it decides and read back on every attempt after, so a rerun takes the same route. One that doesn't decide yet answers
  `inbound.undecided`, recording nothing, and the delivery is tried again later.
- **`ReadAsync(read)`**: a read sent now, whose answer may differ on every attempt.
- **`HandToAsync(partition)`**: a platform's delivery handed to the one partition its routing chose
  ([Handed to one partition](#handed-to-one-partition)).

**Held:** what the hook sends, and whatever runs for the delivery, is held to the binding it was accepted under and sent
only as its caller, refused before it runs otherwise ([run-time checks](reference/run-time-checks.md#inbound)); a
delivery's write is held by the database to its job's attempt and the subject and scope it was accepted under, and a
step that committed is answered, never run again. **You decide:** the source's root and `where`, which reads decide
(`DecideAsync`), which writes are steps, and their names.

## A vendor account the platform holds

A vendor account no tenant or organization holds (the platform's own CMS, its scheduler, its own payments account) binds
its deliveries to the platform: a root every scope shares (`ShareAcrossScopes`) is bound `InboundBinding.Platform`, its
caller a `SystemPrincipal` Levee names for the source and the row ([From a connection](#from-a-connection)). Its deliveries run as the system at no tenant's level, so the hook sends only operations that are `Platform`
(across every scope) or `Unscoped` (only what every scope shares): one in a tenant's scope is refused `scope.violation`,
whatever the policy lets the system do, and one at a parent's level `scope.caller`, since the system is held to no parent.
A delivery that belongs in one tenant's partition is handed there ([Handed to one partition](#handed-to-one-partition)).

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
tenant's operation sees them, the partition one was handed to included.

### Handed to one partition

A vendor account the platform holds can still carry a tenant's work: one short code, or one polled inbox, every project
shares, each text belonging to the project its keyword or conversation names. The hook routes it, at the platform's level,
then hands the delivery to that partition with `HandToAsync(partition)`; from there, everything it sends runs in the
partition's own key or one of its subscopes, which each operation's input names (`WorkScope.Partitioned(project, "live")`),
as the system still. Which partition, and which subscope is "live", are the app's; that the delivery writes in that one
partition and nowhere else is Levee's.

<!-- snippet: inbound-handoff-contract -->
```csharp
// The platform's own short code, one number every project shares: which project a texted keyword belongs to, read across every
// scope, then the text written into that project's live scope, where Levee holds the delivery once it's handed there.
[Operation("short_code.route", "system", Summary = "Which project a keyword texted to the platform's short code belongs to.", Platform = true,
    Internal = true)]
public sealed record RouteShortCodeText(string Keyword) : IOperation<ShortCodeRoute>;

[Operation("short_code.receive", "system", Summary = "Writes a text sent to the platform's short code into the project it was routed to.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record ReceiveShortCodeText(string Scope, string Connection, string EventId, string Phone, [property: Personal] string Body)
    : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}
```
<!-- end-snippet -->

<!-- snippet: inbound-handoff-source -->
```csharp
// The platform's short code, a vendor account no project holds: each text routed to the project its keyword names, then handed
// there, so its writes land in that project and nowhere else. The route is decided once, so a retry hands it to the same one.
public sealed class ShortCodeInbound : IInboundSource<ShortCodeText>
{
    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(ShortCodeText text, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var route = await send.DecideAsync("route", new RouteShortCodeText(text.Keyword), r => r.Project is not null, ct);
        if (!route.IsSuccess)
        {
            return route.Error;
        }
        var project = route.Value.Project!;
        var handed = await send.HandToAsync(project, ct);
        if (!handed.IsSuccess)
        {
            return handed.Error;
        }
        var received = await send.WriteAsync("receive",
            new ReceiveShortCodeText(WorkScope.Partitioned(project, "live"), delivery.Connection, delivery.EventId, text.Phone, text.Body), ct);
        return received.IsSuccess ? Unit.Value : received.Error;
    }
}
```
<!-- end-snippet -->

- **Once:** the handoff is recorded on the delivery by the attempt that makes it, before anything is sent there. A later
  attempt, or a replay, hands it to the same partition again; one that names another is refused
  `inbound.handed_elsewhere`, and the delivery ends refused, whatever the hook makes of it. Decide the route
  (`DecideAsync`), so a retry reads the answer the first attempt acted on.
- **Platform or partition, never both:** a delivery that wrote at the platform's level is handed nowhere
  (`inbound.handed_elsewhere`), and one handed to a partition writes nothing at the platform's level, on this attempt or
  any after; before it's handed again, a later attempt reads at the platform's level to route, and writes nothing. A
  delivery accepted before 0.10.0 is taken to have written at the platform's level.
- **Held there:** once handed, a `Platform` or `Unscoped` operation, or another partition, is refused `scope.violation`,
  from the hook, a handler's nested send or a stream's item; a `CallerScoped` one, or one at a parent's level, is refused
  `scope.caller`, since the system is scoped nowhere and held to no parent. A job is refused as it's enqueued, `IPlatformJobs.EnqueueAsAsync`
  included, and a process as it's started: either would run later where nothing holds it to the partition. The database
  holds each write the same, as the system, in the partition the delivery was handed to.
- **Between sends:** a handoff while a send is still running, or a send while a handoff is, is a bug, thrown: what that
  send opened would go on on the other side of it. Await each in turn.

## How a delivery ends

- **Processed:** the hook succeeded. Its payload and what it decided are dropped.
- **Refused:** the hook answered a refusal (`Error.Transient` false), kept with its code. A write another delivery may
  have won the race to is retried first, since deliveries run at once and a fresh run reads what won
  ([A status by its age](#a-status-by-its-age)): `store.stale` while attempts last, `conflict` (a duplicate of a unique
  key) once, and refused `conflict` again on that fresh run, the duplicate is the write's own. Either ends refused with
  its code, never `inbound.attempts_spent`.
- **Failed:** a failure that may pass, every time, until the source's `MaxAttempts` are spent (`inbound.attempts_spent`,
  the last failure's code beside it). A failure's own wait (`RetryAfter`) is honoured, and spends an attempt.
- **Rejected:** a payload that doesn't read as the record, or names no event. One that doesn't read is logged at
  `Warning`, with the source, its event id and what didn't read (a member it lacks, a member whose value isn't its type,
  never a value). Its hook never ran, so a later copy of the same event (the vendor's retry, a poll's), verified as it
  arrives, takes its place and is processed afresh, counted in `Reopened`: an event isn't lost to a record the app read
  wrong, once the app reads it right. A copy that still doesn't read is rejected again; a copy of a delivery that ended any
  other way is its duplicate.
- **Its partition ended:** `refused`, `scope.ended`, as the partition's ending settles each delivery still to process
  ([A partition ended](security.md#a-partition-ended)); one its job loads, or hands to it, after is settled the same, a
  write its hook sends is refused, and it's never replayed. Nothing is kept for an ended partition after
  (answered as declined), and its polls and held sockets stop.

A delivery that didn't process keeps its payload for `ReplayFor`, sealed. A delivery whose job Oxbow ended before it
settled (cancelled, discarded, pruned) is given a job again, its attempts carried, until they're spent: none is left
pending.

## Sealed

A delivery's payload, what it decided and what its writes answered are sealed by Oxbow's args protector
(`AddArgsEncryption`, from `Oxbow.DataProtection`, which `Levee.Inbound` brings), over the key ring every node that accepts or processes
deliveries shares. A Host with a source and
no protector doesn't start.

## Looked at, and replayed

`IInboundDeliveries`, from an operation's handler, in its own transaction and scope: `ListAsync` reads what a source
received and how each ended, never a payload; `ReplayAsync`, from a write's handler, processes one that failed, was
refused or was rejected again, with a new budget of attempts and what its writes committed and what it decided kept, so
it resumes where it was. A tenant's operation reaches its own, and any scope of a partition reaches the partition's,
as its connection is every subscope's; a delivery bound under a parent is replayed by a platform operation, since a
parent's own level writes nothing. Staff reach every source's from Levee's admin operations (`levee.inbound.list`,
`levee.inbound.replay`): each delivery's binding, never its payload, its vendor's key or what a hook said of it, and a
replay by its source within the source's `ReplayFor`, even before the sweep clears it.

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
or `Expired` (its payload gone, past `ReplayFor`). Replayed from an operation declaring no write (a read, or one declaring `Effects.External` alone), it's refused: a replay
queues the delivery again.

**Held:** deliveries read or replayed outside a handler, or replayed from an operation declaring no write, are refused
([run-time checks](reference/run-time-checks.md#inbound)); an operation reaches only the deliveries of its own scope, or
its partition's, never a payload. **You decide:** the operations that list and replay, who may send them (a platform
operator, for a parent's deliveries), and what the app shows of each.

## Testing it

A test posts what the vendor would, through the Host's own route, so the signature is verified and the delivery kept and
processed as in production: `LeveeStandardWebhook.Delivery(path, secret, body, eventId)` (`Levee.Testing`) for a Standard
Webhooks source, `secret` the `whsec_` text its connection is given, sent with the Host's test client; then it waits for what processing committed, as a job's test does
([Testing](testing.md#jobs-and-processes)). The 2xx says the delivery was kept, not that it read: a test asserts what its
hook wrote, through the app's own reads, or how it ended, through an operation of the app's over
[`IInboundDeliveries.ListAsync`](#looked-at-and-replayed).

<!-- snippet: webhook-test -->
```csharp
[Fact]
public async Task An_event_Acme_signs_is_kept_then_processed_as_the_tenants_connection()
{
    var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
    var connection = Guid.CreateVersion7();
    // As Acme issues it, Standard Webhooks' whsec_ and the key's base64: what the connection is given.
    var secret = $"whsec_{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}";
    Assert.True((await Dispatcher.SendAsync(new ConnectAcme(connection, ada.Tenant, "acct-1", "key-1"), ada, Ct)).IsSuccess);
    Assert.True((await Dispatcher.SendAsync(new RotateAcmeWebhookKey(connection, ada.Tenant, secret), ada, Ct)).IsSuccess);
    var note = Guid.CreateVersion7();

    // Through the Host's own route, as Acme posts it: verified with the connection's key, kept, then answered.
    using var http = pipeline.Host.CreateClient();
    using var delivery = LeveeStandardWebhook.Delivery($"/webhooks/acme/{connection}", secret, $$"""{"note":"{{note}}","message":"Paid"}""", "evt-1");
    using var answered = await http.SendAsync(delivery, Ct);
    Assert.True(answered.IsSuccessStatusCode, $"{answered.StatusCode}");

    // The 2xx says it was kept, not that it read: what the hook wrote, read back once the Host's worker has processed it.
    var deadline = DateTime.UtcNow.AddSeconds(30);
    while (!(await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).IsSuccess && DateTime.UtcNow < deadline)
    {
        await Task.Delay(100, Ct);
    }
    Assert.Equal("Paid", (await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).Value.Text);
}
```
<!-- end-snippet -->

That proves the route: the delivery verified, kept and processed. It doesn't hold what each operation the hook sends
answers, since which ones run, and how, is the payload's; so each is sent too, as the connection the delivery came for,
which only Levee makes in production and a test makes with Levee.Testing's `InboundCallers.InScope(source, table,
connection, scope)` (`UnderParent` for a connection a parent owns; a delivery bound to the platform runs as the system
its policy grants), and what it answers asserted, the build holding each to it
([LEVEE127](rules.md#levee127-what-the-catalog-declares-a-test-asserts)):

<!-- snippet: webhook-operation-test -->
```csharp
[Fact]
public async Task An_acme_event_is_kept_as_its_tenants_connection_and_refused_to_a_member()
{
    var ada = NewMember();
    var connection = InboundCallers.InScope("acme-events", "public.tenant_connections", Guid.CreateVersion7(), ada.Tenant);
    var note = Guid.CreateVersion7();

    var kept = await Dispatcher.SendAsync(new KeepAcmeEvent(note, "Paid"), connection, Ct);
    var refused = await Dispatcher.SendAsync(new KeepAcmeEvent(Guid.CreateVersion7(), "Paid"), ada, Ct);

    Assert.True(kept.IsSuccess, kept.Error?.Message);
    Assert.Equal("Paid", (await Dispatcher.SendAsync(new GetNote(note, ada.Tenant), ada, Ct)).Value.Text);
    Assert.Equal(ErrorKind.Forbidden, refused.Error?.Kind);
}
```
<!-- end-snippet -->

A source signed another way is posted as its vendor documents,
its `Verify` held to a vector the vendor publishes, never one signed by the code under test; where the vendor publishes none (Telnyx,
Discord), to one signed apart from the app (`openssl pkeyutl -sign -rawin`), the exact bytes it signed kept with the test.

A kept vector's timestamp is outside the five-minute window minutes after it was signed, so it can't go through the route
(and moving the Host's clock moves its job store's with it). An Ed25519 source's route test signs a delivery itself, at the
Host's time, with a key of the test's own: `LeveeEd25519Webhook.Delivery(path, privateKey, body, signatureHeader, text,
timestampHeader, separator)` signs as `InboundSignatures.Ed25519` verifies with the same arguments (Telnyx's
`telnyx-signature-ed25519`, `Base64`, `telnyx-timestamp`, `"|"`), and the connection is given
`LeveeEd25519Webhook.PublicKey(privateKey)` as it's given the vendor's. That proves the route, not the vendor's signing:
the kept vector still holds `Verify` to the vendor's bytes.

A Host with a vendor's wire faked (`AddLeveeVendorWire`) polls nothing on its schedule, since a poll would take the answers
another test queued; a test polls a connection when it means to, `await wire.PollAsync("<source>", connection, ct)`, or one child of it,
`await wire.PollAsync("<source>", connection, root: null, child: "<child>", ct)`, with
the poll's page queued on the wire its read goes through, then waits for what processing commits
([Testing](testing.md#polls-and-a-faked-wire)).

**Held:** a delivery posted through its route is verified, kept and processed as production's is, on the Host's
own worker, as its connection; each operation the hook sends is held by the build to a test that sends it, a route test
crediting none ([why](decisions/a-route-test-credits-a-hooks-operations.md)); nothing refuses a `Verify` held only to a
vector the code under test signed, so the test says where its vector came from. **You decide:** the vendor's vector
`Verify` is held to (or one signed apart from the app), and what the test reads back to prove the hook wrote.

## Observed

A delivery whose record didn't read, and a later copy that took its place, are each logged at `Warning`.
`levee.inbound.deliveries` counts each delivery as the webhook answered it (`accepted`, `duplicate`, `declined`, `unknown`,
`unverified`, `unavailable`) and as its processing settled it (`processed`, `refused`, `failed`, `rejected`), tagged
`levee.inbound.source` and `levee.inbound.outcome`: the names the app registered, never a connection's, so the series stay
few. `levee.inbound.unfiltered` counts each verified delivery kept without its filter's decision, by source and
`levee.inbound.reason` (`timed_out`, `threw`, `read_failed`, `unfinished`, `unreadable`, `saturated`), each counted as
answered too. A connection gone quiet (an endpoint its vendor disabled) is the app's to watch, from its own rows. Each event a
[poll](#polled) keeps is counted `accepted` or `duplicate`, as a webhook's is.

## Polled

A connection read on a schedule into the inbox its webhook feeds: a backstop for a delivery the webhook dropped (the
vendor's outage, an endpoint it disabled), or the only way in for a vendor with none. Each event a page names is kept under
the key its webhook's delivery would be, in the connection's namespace, so what both bring is one delivery, processed once.

The poll, in a Projection (one that only polls serves no route, so it references Contracts alone: no ASP.NET Core
framework, no `Levee.AspNetCore`), reads the connection's events since its cursor and answers them with the next cursor. Its one
way to the vendor is a read sent as the connection, held to where its deliveries are bound, so a billed read is the
connection's scope's. The poll is held as the hook is, so a Composition service it calls that sends as its own is refused
before that send runs:

<!-- snippet: inbound-poll -->
```csharp
// Acme's events for a tenant's account, read since the cursor as its connection: each named by the id its webhook's delivery of
// it carries, so an event both bring is one delivery.
public sealed class AcmeEventsPoll : IInboundPoll<AcmeEvent>
{
    public async Task<Result<InboundPage<AcmeEvent>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadAcmeFeed("events", poll.Cursor), ct))
            .Map(page => new InboundPage<AcmeEvent>([.. page.Items.Select(i => new InboundPolled<AcmeEvent>(i.Id, new AcmeEvent(i.Note, i.Message)))], page.Next));
}
```
<!-- end-snippet -->

<!-- snippet: inbound-poll-contract -->
```csharp
// A page of one of Acme's feeds for the tenant's account, since a cursor: the read a connection's poll sends as the connection,
// in its own scope, so a billed read is the tenant's, and of the caller's own account, which no input names.
[Operation("acme.feed", "acme-events", Summary = "A page of one of Acme's feeds for the tenant's account.", Internal = true, CallerScoped = true,
    Errors = ["acme.unknown_connection"])]
public sealed record ReadAcmeFeed(string Feed, string? Cursor) : IOperation<AcmeFeedPage>;

public sealed record AcmeFeedPage(IReadOnlyList<AcmeFeedItem> Items, string? Next);

public sealed record AcmeFeedItem(string Id, Guid Note, string Message);
```
<!-- end-snippet -->

It's registered beside the webhook's connection, `o.PolledBy<TPoll>(every)` ([From a connection](#from-a-connection)). A
vendor with no webhook connects from its root with no key, `o.PollFrom<TRoot>(where)`, and its source is the hook alone,
`IInboundHook<TRecord>`, here the poll too:

<!-- snippet: inbound-poll-only -->
```csharp
// Acme's statements, which no webhook sends: polled from each tenant's connection, then kept as a note as the connection.
public sealed class AcmeStatementsInbound : IInboundHook<AcmeEvent>, IInboundPoll<AcmeEvent>
{
    public async Task<Result<InboundPage<AcmeEvent>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadAcmeFeed("statements", poll.Cursor), ct))
            .Map(page => new InboundPage<AcmeEvent>([.. page.Items.Select(i => new InboundPolled<AcmeEvent>(i.Id, new AcmeEvent(i.Note, i.Message)))], page.Next));

    public async Task<Result<Unit>> DeliverAsync(AcmeEvent statement, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var kept = await send.WriteAsync("keep", new KeepAcmeEvent(statement.Note, statement.Message), ct);
        return kept.IsSuccess ? Unit.Value : kept.Error;
    }
}
```
<!-- end-snippet -->

<!-- snippet: inbound-poll-only-registration -->
```csharp
// Acme's statements, from each tenant's connection Acme still serves: no webhook, so no key; polled hourly.
public static IServiceCollection AddAcmeStatementsInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<AcmeStatementsInbound, AcmeEvent>("acme-statements", o =>
    {
        o.PollFrom<TenantConnection>(where: c => c.Enabled);
        o.PolledBy<AcmeStatementsInbound>(TimeSpan.FromHours(1));
    });
```
<!-- end-snippet -->

**Held:** a poll's job is made by the inbox alone, and its page kept only with its lease, its cursor and its root held
([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits)); a poll from settings, by body or of another record,
or a `PollFrom` with no poll stops the app as it composes, and a write sent from a poll is refused
([run-time checks](reference/run-time-checks.md#inbound)). **You decide:** how a connection's
events are read since its cursor and named, how often (`every`), and which roots `where` takes.

### Per child

A connection read per number, mailbox or channel under it is polled per child, each a row of the app's own under the root
(`o.PolledPer<TRoot, TChild>(c => c.<YourRootKey>, c => c.<YourVendorName>, where)`): each its own cursor, lease and back-off,
so a child the vendor refuses holds back no other, and `InboundPoll.Child` names the one being read. A root polled per child
isn't polled whole. Which rows are children is the model's own query's answer (its query filters, then `where`), run by
the database and matched to the table by the key as it's stored; only a row it takes, whose owner fits, has its name and
age read as the model maps them, through a converter where one is configured, so `InboundPoll.Child` is the name the
app's model holds, never the text it's stored as. A named poll finds its child by that name written back through the
converter, so the converter writes back the value it read. As a page is kept, the root's and the child's rows are held
and the query judged again; a query filter reading another table sees that table as it is then, not held until the page
commits.

A source polls a root per one kind of child. A connection read for two (a texting account's numbers, polled for inbound
texts, and the messages it sent, polled by age for their statuses) is two sources over the one root, each
`o.PollFrom<TRoot>(where)` with its own `PolledPer` and its own poll, as this mailbox source and
[the statuses'](#a-status-by-its-age) are over `TenantConnection`; so is a root polled whole and per child. Each source keeps
its own cursors and inbox.

<!-- snippet: inbound-children-registration -->
```csharp
// Acme's mail for each tenant's account, polled per mailbox: each its own cursor, lease and back-off, so a mailbox Acme
// refuses holds back no other. What a mailbox's poll finds is kept in its account's connection.
public static IServiceCollection AddAcmeMailInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<AcmeEventsInbound, AcmeEvent>("acme-mail", o =>
    {
        o.PollFrom<TenantConnection>(where: c => c.Enabled);
        o.PolledPer<TenantConnection, AcmeMailbox>(m => m.Connection, m => m.Address, where: m => m.Enabled);
        o.PolledBy<AcmeMailboxPoll>(TimeSpan.FromMinutes(5));
    });
```
<!-- end-snippet -->

What a child's poll finds is kept in its root's connection, under the event keys a webhook's deliveries are, so a webhook's
copy is the same delivery. An event id is the connection's, across its children: a vendor that numbers each child's events
from 1 is named by the child and its number, each escaped, on the poll and the webhook alike.

<!-- snippet: inbound-children-poll -->
```csharp
// One mailbox of a tenant's Acme account, read since its own cursor as the connection. Acme numbers each mailbox's events from
// 1, so each is named by its mailbox and its number, each escaped: two mailboxes' 42 are two events, as their webhook names them.
public sealed class AcmeMailboxPoll : IInboundPoll<AcmeEvent>
{
    public async Task<Result<InboundPage<AcmeEvent>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadAcmeFeed($"mailboxes/{poll.Child}", poll.Cursor), ct))
            .Map(page => new InboundPage<AcmeEvent>([.. page.Items.Select(i => new InboundPolled<AcmeEvent>(
                $"{Uri.EscapeDataString(poll.Child!)}/{Uri.EscapeDataString(i.Id)}", new AcmeEvent(i.Note, i.Message)))], page.Next));
}
```
<!-- end-snippet -->

A child is listed only where its owner is its connection's: its table isolated as Levee isolates one, and its row's owner the
scope, partition, parent or platform its root's deliveries are bound to (a scope of the partition, for a partition's root),
so no tenant's row names another's connection to be polled for it. One that isn't is logged and left out. A child that's an
aggregate's part is named by its own key to its own root. A child is a row the model's own query for it takes, its query
filters and `where` alike, `where` given or not. A child gone, or left out by them, is no longer polled, and its cursor is
swept. Nothing of a row is read as the model maps it until the query has taken it and its owner fits, so a row left out
holding a value its converter can't read (a retired number's name from before the converter) holds back no sibling.

<!-- snippet: inbound-child-root -->
```csharp
// A mailbox under a tenant's Acme account, polled on its own: its own aggregate, keyed to the connection by its id and kept in
// the tenant's scope as the connection is, so no tenant's row names another's account.
public sealed class AcmeMailbox : IAggregateRoot
{
    private AcmeMailbox(Guid id, Guid connection, string tenant, string address)
    {
        Id = id;
        Connection = connection;
        Tenant = tenant;
        Address = address;
        Enabled = true;
    }

    public Guid Id { get; private set; }

    public Guid Connection { get; private set; }

    public string Tenant { get; private set; }

    public string Address { get; private set; }

    public bool Enabled { get; private set; }

    public uint Version { get; private set; }

    public static AcmeMailbox Open(Guid id, Guid connection, string tenant, string address) => new(id, connection, tenant, address);

    public void Close() => Enabled = false;
}
```
<!-- end-snippet -->

**Held:** a `PolledPer` of no root of the source, twice for one, or naming a member that isn't the child's own property
stops the app as it composes ([run-time checks](reference/run-time-checks.md#inbound)), and a child's table not isolated
as one of Levee's installers isolates one doesn't start ([startup checks](reference/startup-checks.md#inbound)); a child
whose owner isn't its connection's is logged and left out. **You decide:** the child's aggregate, its key to the root
and its vendor name, `where`, and how a child's events are named.

### A status by its age

Each item the app sent (a text, a payment) tracked with its vendor until it settles is a child of its connection with an age,
polled by it (`InboundCadence.ByAge`): often while it's young, less as it ages, and not at all past its last age or once
`where` leaves it out (settled).

<!-- snippet: inbound-status-registration -->
```csharp
// Each message a tenant's account sent, its status polled by its age: every minute for its first ten, every quarter-hour to
// six hours, then not at all; and never once it's settled.
public static IServiceCollection AddAcmeStatusInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<AcmeStatusesInbound, AcmeStatus>("acme-statuses", o =>
    {
        o.PollFrom<TenantConnection>(where: c => c.Enabled);
        o.PolledPer<TenantConnection, SentMessage>(m => m.Connection, m => m.AcmeId, where: m => !m.Settled, age: m => m.SentAt);
        o.PolledBy<AcmeStatusesInbound>(InboundCadence.ByAge((TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1)), (TimeSpan.FromHours(6), TimeSpan.FromMinutes(15))));
    });
```
<!-- end-snippet -->

The poll stays a read, of the vendor's changes to the item since the one its cursor names: it answers each as an event,
named by the item and the vendor's own number for the change, with the last as its cursor, so a change read again is its
duplicate. The status is written by the hook, `send.WriteAsync("status", ...)`, held to the connection's binding, kept once
per step and retried with the delivery's attempts.

Each status is a delivery of its own, and a page's deliveries run at once, on the Host's workers: three statuses of one item
on a page are three writes to its aggregate together. The one that saves first wins; each other is refused `store.stale` (the
aggregate changed since it read it) and retried with the delivery's attempts, as a failure that may pass is, so its fresh run
reads what won. So the item's aggregate decides what a status does to it, never the order its deliveries ran in: it keeps
the latest by the vendor's own time or sequence on each status, so an earlier status's delivery retried after a later one's
is kept below it. A fixed ranking of statuses (queued, sent, delivered, failed) keeps the highest instead, never the latest:
a carrier that reports failed, then delivered, would end failed.

<!-- snippet: inbound-status-contract -->
```csharp
// A sent message's status, as Acme reports it and numbered by Acme: written by the status hook in its caller's scope, to a
// message of its caller's own connection, which no input names.
[Operation("acme.message_status", "acme-events", Summary = "Tracks a sent message's status as Acme reports it.", Internal = true, CallerScoped = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["acme.unknown_message"])]
public sealed record TrackAcmeMessage(string AcmeId, long Sequence, string Status) : IOperation<Unit>;

// A sent message's statuses at Acme since the one last seen, oldest first: the read its status poll sends as the connection,
// of the caller's own account.
[Operation("acme.message_statuses", "acme-events", Summary = "A sent message's statuses at Acme since the one last seen.", Internal = true, CallerScoped = true,
    Errors = ["acme.unknown_connection"])]
public sealed record ReadAcmeStatuses(string AcmeId, string? Since) : IOperation<AcmeStatuses>;

public sealed record AcmeStatuses(IReadOnlyList<AcmeStatusChange> Changes);

// Acme numbers a message's changes from 1, in the order the carrier made them, whatever order they're read or delivered in.
public sealed record AcmeStatusChange(long Sequence, string Status);
```
<!-- end-snippet -->

Its handler finds the item among its caller's connection's, never by a connection its input names
([You write](#you-write)):

<!-- snippet: inbound-status-handler -->
```csharp
// A message its caller's connection sent, found by the caller, never an input: the tenant's scope holds the write to the
// tenant, not to the account the status came for.
internal sealed class TrackAcmeMessageHandler(ISentMessages messages) : IOperationHandler<TrackAcmeMessage, Unit>
{
    public async Task<Result<Unit>> HandleAsync(TrackAcmeMessage operation, OperationContext context, CancellationToken ct)
    {
        if (await messages.FindAsync(context.PrincipalAs<ConnectionInScope>().Connection, operation.AcmeId, ct) is not { } message)
        {
            return Error.NotFound("acme.unknown_message", "The tenant sent no such message.");
        }
        message.Track(operation.Sequence, operation.Status);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

<!-- snippet: inbound-status-source -->
```csharp
// Each sent message's status, read from Acme's changes to it since the last one seen, as the connection: an event per change,
// named by the message and Acme's number for it, so a change read twice is one delivery, and the last its cursor. The hook's
// write is the change's, held to the tenant's scope and kept once per step; a page's changes are delivered at once, and the
// one whose write loses the race to the message is retried, reading what won.
public sealed class AcmeStatusesInbound : IInboundHook<AcmeStatus>, IInboundPoll<AcmeStatus>
{
    public async Task<Result<InboundPage<AcmeStatus>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadAcmeStatuses(poll.Child!, poll.Cursor), ct))
            .Map(read => new InboundPage<AcmeStatus>([.. read.Changes.Select(change => new InboundPolled<AcmeStatus>(
                $"{Uri.EscapeDataString(poll.Child!)}/{change.Sequence}", new AcmeStatus(poll.Child!, change.Sequence, change.Status)))],
                read.Changes is [.., var last] ? $"{last.Sequence}" : poll.Cursor));

    public async Task<Result<Unit>> DeliverAsync(AcmeStatus status, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var tracked = await send.WriteAsync("status", new TrackAcmeMessage(status.Message, status.Sequence, status.Status), ct);
        return tracked.IsSuccess ? Unit.Value : tracked.Error;
    }
}
```
<!-- end-snippet -->

<!-- snippet: inbound-status-root -->
```csharp
// A message a tenant's Acme account sent, its status tracked with Acme until it settles: the latest Acme reported, by the number
// Acme gave each change, never the order the deliveries ran in. So an earlier status's delivery retried after a later one's is
// kept below it, and a carrier's failed, then delivered, ends delivered.
public sealed class SentMessage : IAggregateRoot
{
    private SentMessage(Guid id, Guid connection, string tenant, string acmeId, DateTimeOffset sentAt)
    {
        Id = id;
        Connection = connection;
        Tenant = tenant;
        AcmeId = acmeId;
        SentAt = sentAt;
        Status = "queued";
    }

    public Guid Id { get; private set; }

    public Guid Connection { get; private set; }

    public string Tenant { get; private set; }

    public string AcmeId { get; private set; }

    public DateTimeOffset SentAt { get; private set; }

    public string Status { get; private set; }

    public long StatusSequence { get; private set; }

    public bool Settled { get; private set; }

    public uint Version { get; private set; }

    public static SentMessage Sent(Guid id, Guid connection, string tenant, string acmeId, DateTimeOffset sentAt) => new(id, connection, tenant, acmeId, sentAt);

    public void Track(long sequence, string status)
    {
        if (sequence > StatusSequence)
        {
            StatusSequence = sequence;
            Status = status;
            Settled = status is "delivered" or "failed";
        }
    }
}
```
<!-- end-snippet -->

A hook's write that finds a row or creates it (the conversation a sender's first text starts) races the same way: two first
texts on one page both find none and both create it, and the store refuses the second as a duplicate of its unique key
(`conflict`). That delivery is retried once, and its fresh run finds the first's row and writes to it: the store refuses
a duplicate only once its writer has committed, so every racer for the key reads it then. So the write is find-or-create
in the handler, over a unique key the store holds, never a create the hook assumes is the first: a create refused
`conflict` on its fresh run too is the write's own duplicate, and ends the delivery refused `conflict`. A `conflict` the
app declares under a code of its own, and `store.constraint`, stay refusals: a fresh read doesn't change them.

A test polls an item with every status it means to deliver on one page: once a poll of it is kept, its next isn't due until
its age's step has passed (a minute, for a young one, on the database's clock, which a test's `TimeProvider` doesn't move),
so a test's poll of it before then answers `InboundPollEnd.Held`. A later status is a later poll's in production; in a
test it's another item's.

**Held:** a cadence by age with a root not polled per aged child stops the app as it composes
([run-time checks](reference/run-time-checks.md#inbound)); a write that loses the race to its aggregate is refused
`store.stale` and retried with the delivery's attempts, so it reads what won. **You decide:** the ages and their steps,
what settles an item (`where`), and the aggregate's rule for which status is the latest.

### How a poll runs

- **A fan-out per source**, every `every` (its cadence's most frequent, by age), as the platform, on the source's `Queue`: it
  finds each root `where` takes, and each child of those its `PolledPer` takes, and enqueues a poll of each that's due,
  naming its root, its namespace and its child, never while another of the same is still to run. A cursor whose row is gone
  or moved to another owner (another namespace) is dropped, so a root moved starts again with none, as its webhook's
  deliveries start a new namespace; so is a child's no longer listed under a root `where` takes (gone, left out, aged out),
  and one whose consent no longer stands ([below](#a-cursor-bound-to-its-consent)). A root `where` leaves out keeps its
  cursor, and its children theirs, and is polled from them when it returns. A fan-out or a poll left running by a node that
  died holds back the next only for its `every` or its lease, not until Oxbow rescues it.
- **A lease, then the vendor, then the page.** A poll reads nothing when its root, connection or child isn't one now, or its
  connection's namespace isn't the one its fan-out listed; it answers `Held` while another poll holds it, while it backs off,
  or, for a child polled by age, until its age's step has passed since its last kept poll. It takes its connection's (or its
  child's) lease in a short transaction that holds its root as the poll found it, reads the vendor in none, and is cancelled
  before the lease ends. Then one transaction holds the
  root, and its child, for share, checks it's still the connection the poll read for (its row, its owner, `where`; the child
  still its own, taken by its `where`, its owner fitting, within its ages), that the lease is still this poll's and the cursor
  the one it read from, keeps the page's events and advances the cursor. If any of it fails, none of the page is kept and
  the cursor stays: the next poll reads it again, and what was kept already is a duplicate.
- **A refusal backs off.** A poll that's refused (`Error.Transient` false: the vendor's Forbidden, a credential it refused
  or that doesn't open, a destination refused) or throws isn't polled again for twice `every` (its age's step, for a child
  polled by age), doubling with each refusal in a row, up to an hour (or `every`, if longer). A failure that may pass is polled again next time.
- **Processed as a webhook's**, as the connection, but needing no key: a root whose key slots are empty is still polled
  and its events processed, while its webhook answers 401. One whose root is gone or left out by `where` as it's processed
  is refused `inbound.binding_changed`.

A source that connects from settings (`o.Connect`) has no row to enumerate, bind and keep a cursor for, and one that names
deliveries by their body (`IdentifyByBody`) would name a polled event re-encoded as another: neither is polled, and both
stop the app as it composes. A connection held open (a socket a vendor pushes over) is [held](#a-held-socket).

### A cursor bound to its consent

A root with an OAuth grant (a mailbox read under a member's consent) binds each cursor of it, and each of its children's, to
the grant on the row and to the generation each provider's consent stood at as the cursor was claimed
([`ConsentGeneration`](connections.md#a-consent-the-app-confirms)). A cursor taken under one consent is never read or advanced
under another, whatever the Worker saw meanwhile: a disconnect, a reconnect (to the same account or another), a pending
consent confirmed, the grant replaced or the row retired each moves what the root is bound to, and the next claim of the
cursor forgets it (its cursor, its back-off, its failures) and polls from nothing. The poll's read is held to the claimed
consent too: a send under the row's grant goes only under it, `provider.consent_superseded` otherwise, nothing sent (one
claimed under none answers `provider.consent_required` while none stands); and nothing it reads is answered from a read's
cache, or kept in one. A page read as the consent changed is kept nowhere, its claim released, and a refusal under a consent
since superseded backs nothing off. So is one read as its root stopped being the one read (out of `where`, moved): its
claim is released, never left to its lease, so the next poll isn't answered held. The fan-out drops a cursor whose consent was superseded, so a root that returns polls at once.

A reconnect of the same account the app confirms as continuing the consent it replaces
([`ConfirmContinuingAsync`](connections.md#a-consent-the-app-confirms)) carries the cursor over, in the confirm's own
transaction: its next claim binds it to the new consent and reads on from where it was, however long the vendor's history
keeps it. Only a consent continued from the one standing is: a cursor read under a consent before a disconnect, a
retirement, a replaced grant or any consent confirmed without the declaration starts from nothing, and with the Worker
down across several consents a cursor carries only where every consent since it was a continuation. A page read while
the consent was continued is kept nowhere all the same, its claim released, and the next poll reads it again from the
cursor under the new consent.

A root with no OAuth grant is bound to its row alone, its namespace, as before: it only keeps its cursor through `where`.

What starts from nothing reads what the vendor's first page is: a poll whose first page is "from now" misses what arrived
between the last page under the old consent and the first under the new, which is right for another account and, for the
same account reconnected without its continuation declared, what a reconnect costs. Events are kept under their vendor's id in the connection's namespace,
so an account reconnected keeps its duplicates out; a vendor whose ids are unique only within one account is named by the
account and its id, each escaped (`Uri.EscapeDataString`), on the poll and the webhook alike, the webhook's account read from
what its signature covers. Changing an existing source's ids changes its receipts' keys, so what was kept already may be
processed again once.

**Upgrading from 0.21:** a cursor kept before has no binding. One under a grant is polled from nothing at its first claim,
since no Worker can say whether its consent changed meanwhile: each such cursor (each child's) reads its first page again,
once. One with no grant is adopted as it stands. Through the rolling deploy a 0.21 Worker never claims a cursor a 0.22 one
bound to a grant, and its fan-out sweeps only cursors no 0.22 Worker bound; the guarantees hold for every cursor once no
0.21 Worker polls ([its decision](decisions/a-poll-cursor-bound-to-its-consent.md)).

## A held socket

A vendor that pushes over a socket its account holds open (Slack's Socket Mode, Discord's gateway) sends into the same inbox:
each envelope is kept, under the connection's namespace and the vendor's id for it, before the vendor is acknowledged, and
processed by the source's hook as a webhook's delivery is. One node holds a connection's socket at a time, for a bounded
term; then another takes over, as one does a holder that died.

The app's port, in Application, over Levee's `IInboundSocket`, marked to run long:

<!-- snippet: held-socket-port -->
```csharp
// Acme's chat pushes a tenant's messages over a socket its account holds open: the app's own port over Levee's, marked to run
// long, so its adapter runs as a long step, outside any transaction.
[Port(RunsLong = true)]
public interface IAcmeChatSocket : IInboundSocket;
```
<!-- end-snippet -->

Its adapter, marked for the credential it's handed ([Handed to what isn't HTTP](connections.md#handed-to-what-isnt-http)):
it opens the connection's credential in its own call, connects with it, hands each envelope to `socket.AcceptAsync`, whose
acknowledgement runs only once the envelope is kept, and connects again when the vendor ends the socket, until its token ends.
`AcceptAsync` answers false once the hold has ended, and the adapter returns:

<!-- snippet: held-socket-adapter -->
```csharp
// The tenant's account opened in this adapter's own call, the socket connected with it and held there: each envelope kept by
// its event's id, then acknowledged by its envelope's, and a socket Acme ends (to refresh it) connected again, until the term ends.
[Adapter(TakesCredentials = true)]
internal sealed class AcmeChatSocket(ICredentialHandover handover, AcmeChatSettings settings) : IAcmeChatSocket
{
    public Task<Result<Unit>> HoldAsync(InboundSocket socket, CancellationToken ct) =>
        handover.OpenAsync<TenantConnection, AcmeAccount, Unit>(this, socket.Connection, c => c.Account, [a => a.Key], async (account, t) =>
        {
            while (!t.IsCancellationRequested)
            {
                using var ws = new ClientWebSocket();
                ws.Options.SetRequestHeader("Authorization", $"Bearer {account.Of(a => a.Key)}");
                await ws.ConnectAsync(settings.Gateway, t);
                // Acme caps a message at 256 KiB; one may come in several frames, so it's read whole before it's framed.
                var frame = new byte[256 * 1024];
                while (true)
                {
                    var (length, read) = (0, default(ValueWebSocketReceiveResult));
                    do
                    {
                        read = await ws.ReceiveAsync(frame.AsMemory(length), t);
                        length += read.Count;
                    }
                    while (!read.EndOfMessage && length < frame.Length);
                    if (read is not { MessageType: WebSocketMessageType.Text, EndOfMessage: true })
                    {
                        break;
                    }
                    using var envelope = JsonDocument.Parse(frame.AsMemory(0, length));
                    var id = envelope.RootElement.GetProperty("envelope_id").GetString()!;
                    var body = Encoding.UTF8.GetBytes(envelope.RootElement.GetProperty("payload").GetRawText());
                    var acknowledged = await socket.AcceptAsync(envelope.RootElement.GetProperty("event_id").GetString()!, body, cursor: null,
                        a => ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["envelope_id"] = id }), WebSocketMessageType.Text, true, a), t);
                    if (!acknowledged)
                    {
                        return Unit.Value;
                    }
                }
            }
            return Unit.Value;
        }, ct);
}
```
<!-- end-snippet -->

The hook, in a Projection: no signature to verify, since the socket is the vendor's own authenticated channel, and the adapter
names each event. Its registration holds it from the connection's root, for a term, on a queue of its holders' own:

<!-- snippet: held-socket-hook -->
```csharp
// Acme's chat messages, pushed over the socket Levee holds: no signature to verify, since the socket is Acme's own channel,
// authenticated with the account's key. Each is kept in the tenant's scope, as its connection, as a webhook's would be.
public sealed class AcmeChatInbound : IInboundHook<AcmeChatMessage>
{
    public async Task<Result<Unit>> DeliverAsync(AcmeChatMessage message, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var kept = await send.WriteAsync("keep", new KeepAcmeEvent(message.Note, message.Text), ct);
        return kept.IsSuccess ? Unit.Value : kept.Error;
    }
}
```
<!-- end-snippet -->

<!-- snippet: held-socket-registration -->
```csharp
// Acme's chat for each tenant's account it's enabled on, pushed over a socket one node holds at a time: an hour each, then
// another takes over. Its holders on a queue of their own, since each takes a worker for its term.
public static IServiceCollection AddAcmeChatInbox(this IServiceCollection services) =>
    services.AddLeveeInbound<AcmeChatInbound, AcmeChatMessage>("acme-chat", o =>
    {
        o.HoldFrom<TenantConnection>(where: c => c.Enabled);
        o.HeldBy<IAcmeChatSocket>(TimeSpan.FromHours(1), "acme-chat-sockets");
        o.Naming = JsonKnownNamingPolicy.SnakeCaseLower;
    });
```
<!-- end-snippet -->

A source that takes webhooks too connects from its root's keys (`ConnectFrom`) with `HeldBy` beside it.

**Held:** the port marked to run long, held and called only from Levee's long step
([LEVEE142](rules.md#levee142-a-port-that-runs-long-is-called-only-from-a-long-step)); its credential handed only to its
adapter's own call ([LEVEE152](rules.md#levee152-a-credential-is-handed-only-to-an-adapter-marked-for-it),
[LEVEE153](rules.md#levee153-whats-handed-stays-in-the-call-its-handed-to)); a held socket from settings, by body or over
several roots, its port not marked to run long, or its holders on any source's `Queue` stops the app as it composes
([run-time checks](reference/run-time-checks.md#inbound)); each envelope kept only under a claim held and live.
**You decide:** how the adapter connects, frames and acknowledges, the term, and the holders' queue.

### How a hold runs

- **A supervisor per source**, every quarter of the term (from a second to 30), as the platform, on the source's `Queue`: it
  reads the roots `where` takes and their claims in one snapshot, and gives a holder to each connection with no claim, one
  whose claim lapsed (its node died), and one whose term ends within two of its looks (its successor). A claim no root names
  is swept once it's released or lapsed, unless it changed since the snapshot; a live holder on a root gone, moved or left out
  ends itself at its next renewal. One left running by a node that died keeps the next from being started for a lease at most.
- **A holder per connection's term**, a job on the holders' queue, each taking a worker for its term: it takes the claim
  (over the one it was started to succeed, once that one's accepts in flight commit), then runs the port's adapter as a
  [long step](jobs.md#a-step-that-runs-for-minutes), as the connection's caller where its deliveries are bound, alive by its
  heartbeat. Its claim is renewed a lease at a time while its root is still the connection it took, never past its term,
  which Postgres holds from the take; a lease (a minute) is how long a dead node's connection waits to be held again.
- **Its credential's read holds the claim**: a holder taken over, or lapsed, opens nothing, and its adapter is handed its own
  connection's credential alone.
- **Each envelope in a transaction of its own**, holding the root and the claim, with the cursor it carries (where a resume
  starts: Discord's session and sequence, the adapter's own and never a credential). A superseded holder's keeps nothing
  and is answered nothing it could acknowledge, its duplicate included; any answer but kept or kept already ends the hold,
  so no later envelope moves the cursor past one that wasn't. So does an acknowledgement that fails, and an envelope over the
  source's `MaxBytes`, logged at `Error`: one the vendor keeps sending ends each holder until `MaxBytes` is raised.
- **Ended** by its term, its run cancelled (its node stopping, Oxbow's cancel), a successor, or its root changing: its
  adapter's token is cancelled and its claim released at once.

What a holder didn't acknowledge comes again only as its vendor sends it again (Slack's retry, to a socket still open) or as
the next holder resumes from the cursor (Discord's resume, which an invalid session refuses: a gap the vendor's). No seamless
handover is promised: one claim at a time is authorized to accept, and a succession or a replacement may land on the same
node. Slack's Socket Mode is one socket per Slack app, its token the app's: the platform's root, shared across scopes, its
hook handing each event to the workspace's partition ([Handed to one partition](#handed-to-one-partition)); it's named by
`payload.event_id` and acknowledged by `envelope_id`. A root isolated under a parent isn't held: a parent's level reads only
in a transaction that can't hold the claim.

## What holds it

- **The database:** the inbox is Levee's table, reached only through its functions. A job that processes a delivery is
  made by the inbox's accept alone, as its owner, so no caller queues processing of a delivery it didn't accept. A
  delivery's write is held to its job's attempt and to the subject, scope and holder it was accepted under (a scope of its
  partition, for a partition's; no tenant's, as the system, for the platform's, until it's handed to one partition, and only
  that partition's after), so a superseded worker's
  write rolls back. A poll's job is made by the inbox alone, and its page kept only with its lease, its cursor and its root
  held, and under the consent its cursor was claimed under; a cursor under another consent is read from nothing. A held socket's holder is made by the inbox's supervision alone, each envelope kept only under a claim held and live
  and its root held, no claim live past its term, and its credential read only under its claim.
  [LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits) refuses the inbox's functions and
  its mark (`levee.inbound`) to the app's SQL.
- **The build:** a `Connect` that reaches Data Protection itself, opening a key the app keeps protected by hand
  ([LEVEE126](rules.md#levee126-a-webhook-key-the-connection-keeps-is-opened-by-levee)); a held socket's port held or called
  outside the long step Levee runs ([LEVEE142](rules.md#levee142-a-port-that-runs-long-is-called-only-from-a-long-step)); its
  credential handed anywhere but its adapter's own call (LEVEE152, LEVEE153).
- **Startup:** a source with no `Connect`, `ConnectFrom` or `PollFrom`, `Connect` beside a root or one root type twice,
  several roots any of them unnamed or two named alike, a `ConnectFrom` whose keys, key member or account
  aren't selections of the root's own members (or whose key member isn't `[Secret]`), a hook alone that takes webhooks, a
  poll from settings, by body or of another record, a `PollFrom` with no poll, a `PolledPer` of no root of the source, twice
  for one (two kinds of child are [two sources](#per-child)), with no poll or naming a member that isn't the child's own property, a cadence by age with a root not polled per
  aged child, a held socket from settings, by body or over several roots, through
  a port not marked to run long, with its term or queue out of bounds or its holders on any source's `Queue`, options out of
  bounds, a filter on a source that takes no webhook, or a source registered twice stop the app as it composes ([run-time checks](reference/run-time-checks.md#inbound)); a Host with a source and no args protector or no inbound module, over an inbox from before
  0.0.1-alpha.6.9 (0.12.0, for a poll; 0.11.0, for a held socket), a held socket's port unbound or its root isolated under a
  parent, or with a root or a child its context doesn't map, a column it names unmapped, two roots of one source in one table,
  an aggregate's part polled by a key other than its own root's, a root's or a child's table not isolated as one of
  Levee's installers isolates one, or held by holder over a partition's isolation, doesn't start ([startup checks](reference/startup-checks.md)). A route naming no root, for
  a source with several that take webhooks, or a root it doesn't have, stops the app as it's mapped.
- **At run time:** a filter's write, job, process, stream, vendor send or usage report
  ([Declined before it's kept](#declined-before-its-kept)), a handoff from a delivery that isn't the platform's, or while one of its sends is running, a job
  enqueued or a process started from a delivery handed to a partition, a webhook mapped for a source that takes none, a write sent from a poll, a read sent as a write, a write sent as a read, a decision that can't be recorded, a connection
  bound under a parent its principal isn't held to, a connection bound to the platform whose caller isn't the system, a caller holding a holder its connection doesn't bind, deliveries read or replayed outside a handler, a replay from an operation declaring no write,
  and a send for a delivery (from its hook or its poll, a handler, a stream's item, or a job or a process it enqueued or started) as anyone but the delivery's caller (a record a Composition class sends as the system) ([run-time checks](reference/run-time-checks.md)).

## Your choice

How a delivery is verified and named (the source's `Verify` and `EventId`, with `InboundSignatures` for Standard
Webhooks, Ed25519 and the primitives), the connection's aggregate (who owns it, its slots, when an overlap ends, which roots take
deliveries), or a key from settings (`Connect`), what a delivery does
(`DeliverAsync`), which verified deliveries are kept at all and how long that's decided for (`IInboundFilter<TRecord>`,
`FilterTimeout`), how a connection's events are read and how often (`IInboundPoll<TRecord>`, `every`, a cadence by age),
which roots a source connects from and their names, which children a root is polled per (`PolledPer`), how a held socket
connects, frames and acknowledges (`IInboundSocket`'s adapter), its term and its holders' queue (`HeldBy`), and each
source's `Naming`, `MaxAttempts`, `Retain`, `ReplayFor`, `MaxBytes` and `Queue`. A vendor that needs an
operation's result in its answer is a hand-written route ([A webhook](clients.md#a-webhook)), answered synchronously.

## Not here

- [A delivery's connection as a Guid](decisions/a-deliverys-connection-as-a-guid.md): held; a hook's write takes its
  connection from its caller, `context.PrincipalAs<ConnectionInScope>().Connection`.
- [A route test credits a hook's operations](decisions/a-route-test-credits-a-hooks-operations.md): declined; each is sent
  as its connection, `InboundCallers.InScope(...)`, beside the route test.
