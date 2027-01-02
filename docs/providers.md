# Vendor calls

## Levee decides

An adapter calls a vendor over HTTP only through a typed provider client (`Levee.Http`), built on .NET's own
`IHttpClientFactory`, resilience handlers and System.Text.Json, where every action declares what it does at the vendor
as one of three kinds, each harmless to send again. Every action is sent again (by Levee's retries, a job's, a process's
next run, a run after a crash), and nothing can tell whether a send whose answer never came reached the vendor, so
there's no kind held to one send, and the retries, the failures, the logs and a client-credentials token are Levee's.

## You write

The port, in Application, says what's needed and never that HTTP exists:

<!-- snippet: port -->
```csharp
// What's needed, not where it comes from: a setting names the adapter, never inferred.
[Port(SelectedBy = "Providers:ShippingRates")]
public interface IShippingRates
{
    Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct);
}
```
<!-- end-snippet -->

The vendor's API, in the Adapter project, as the vendor writes it: a class marked `[Provider("name")]` taking
`ProviderClient<itself>`, an action per method, its records the vendor's own.

<!-- snippet: provider-client -->
```csharp
// The vendor's API as the vendor writes it: each action declared once, by what it does there.
[Provider("acme", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeApi(ProviderClient<AcmeApi> acme)
{
    [ProviderAction("rates.find", Acts.Reads)]
    public Task<Result<AcmeRate>> RateAsync(string zip3, CancellationToken ct) =>
        acme.SendAsync<AcmeRate>(ProviderRequest.Get($"rates/{Uri.EscapeDataString(zip3)}"), ct);
}

internal sealed record AcmeRate(string Zip3, decimal Cost);
```
<!-- end-snippet -->

Each action is marked `[ProviderAction("name", Acts.Reads)]`, `Acts.Idempotently` or `Acts.ByKey`. An `Acts.ByKey`
action's key names one send the app decides on: give each intended send its own stable key, made of what durably names it
(the subscription and its billing period, the id of the event that calls for a message) and carried in the input of the
job that sends, so every rerun of one send repeats it and the next send gets its own; the entity's id alone only for an
action meant once per entity, ever ([what a key names](#what-a-key-names)).

The adapter maps the app's value in and the vendor's record back into the app's own type, so nothing of the vendor's
leaves the project:

<!-- snippet: provider-adapter -->
```csharp
// The anti-corruption layer: the app's value in, the vendor's record mapped into the app's own type.
[Adapter("acme")]
internal sealed class AcmeShippingRates(AcmeApi acme) : IShippingRates
{
    public async Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct) =>
        (await acme.RateAsync(area.Value, ct)).Bind<ShippingRate>(rate => rate.Cost > 0
            ? new ShippingRate(area, rate.Cost)
            : Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, "Acme answered a rate of zero."));
}
```
<!-- end-snippet -->

`dotnet levee generate adapter` scaffolds every piece of one from its port, with a test over the vendor's faked wire, each
left for the vendor's answer to be mapped ([Scaffolding an adapter](#scaffolding-an-adapter)).

### A port and its adapters

What Application needs from outside it (data, a vendor, a store) is a port: an interface in Application marked `[Port]`,
named for the need, implemented in an Adapter project, so nothing in Contracts, Domain or Application does I/O. Where
several adapters can serve it, each is named, `[Adapter("name")]`, and the port's `SelectedBy` setting names the one a
deployment uses, never inferred; an optional port falls back to its null object
(`[Port(SelectedBy = "App:Mail", Default = "none")]`). A port without `SelectedBy` has one adapter, unnamed:

<!-- snippet: port-adapters -->
```csharp
// Where it comes from: each adapter named, the setting choosing one.
[Adapter("embedded")]
internal sealed class EmbeddedShippingRates : IShippingRates
{
    public Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct) =>
        Task.FromResult<Result<ShippingRate>>(new ShippingRate(area, 12.50m));
}

[Adapter("fixed")]
internal sealed class FixedShippingRates : IShippingRates
{
    public Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct) =>
        Task.FromResult<Result<ShippingRate>>(Error.NotFound("rates.unknown", $"No rates for {area.Value}."));
}
```
<!-- end-snippet -->

A set every adapter serves at once (channels, integrations) is `[Port(Many = true)]`, taken as `IEnumerable<TPort>`, or,
its adapters named, as `IAdapters<TPort>`, which gives one by name, made only when it's asked for: a router of the app's
chooses per call ([its decision](decisions/adapter-chosen-per-call.md)). A set a deployment partly goes without names the
setting listing what it offers (`OfferedBy`): an adapter it doesn't list isn't registered, named or asked for its
settings, so no vendor it has no account with needs a dummy key.

<!-- snippet: port-many -->
```csharp
// Every channel a deployment offers serves at once, each by its name: which one a reminder goes by is the member's own
// choice, read per call, so the set is asked for one by name, never located.
[Port(Many = true, OfferedBy = "Reminders:Channels")]
public interface IReminderChannels
{
    Task<Result<Unit>> RemindAsync(string address, string text, CancellationToken ct);
}

internal sealed class ReminderRouter(IAdapters<IReminderChannels> channels)
{
    public Task<Result<Unit>> RemindAsync(string channel, string address, string text, CancellationToken ct) =>
        channels.Names.Contains(channel)
            ? channels.Get(channel).RemindAsync(address, text, ct)
            : Task.FromResult<Result<Unit>>(Error.Validation("reminders.channel", $"Reminders aren't sent by {channel} here."));
}
```
<!-- end-snippet -->

**Held:** no I/O in Contracts, Domain or Application ([LEVEE012](rules.md#levee012-the-core-and-a-web-do-no-io-of-their-own));
every port bound, and one way: one adapter, one a setting names, or a set with no setting
([LEVEE107](rules.md#levee107-every-port-is-bound), [LEVEE108](rules.md#levee108-every-port-is-bound-one-way)); a port's
setting unset or naming no adapter, and an `OfferedBy` naming one the set lacks, refuse the Host's start; an adapter
reached through its port or `IAdapters<TPort>`, never located ([LEVEE005](rules.md#levee005-no-service-location-outside-hosts)).
**You decide:** each port's name and methods, its adapters and their names, the setting that chooses one and each
deployment's value, and the router that picks from a set per call.

### Its settings

Its address is a settings record of the Adapter project, checked with every other setting as the Host starts, and asked
for only where the port's setting chose the adapter (`Adapter = typeof(<YourAdapter>)`). Its key is a record of its own,
the provider's alone (`KeyOf = typeof(<YourProviderApi>)`), under the same section, so the key keeps its place
(`Acme:Key`): Levee reads it for the provider's sends that reach the vendor and for nothing else, so a Host that
answers every send itself (Development, below) starts without it:

<!-- snippet: provider-settings -->
```csharp
// Acme's address, and its key: each checked as the Host starts, and asked for only where Providers:ShippingRates chooses
// Acme. The key is Acme's alone (KeyOf), under the same section (Acme:Key), read by Levee for the sends that reach Acme, so
// Development, which answers Acme with its stand-in, never asks for it. A secret, it prints as one and no committed file may
// set it (LEVEE037).
[Settings("Acme", Adapter = typeof(AcmeShippingRates))]
internal sealed record AcmeSettings(Uri Url);

[Settings("Acme", KeyOf = typeof(AcmeApi), Adapter = typeof(AcmeShippingRates))]
internal sealed partial record AcmeKey([property: Secret] string Key);
```
<!-- end-snippet -->

Any setting is the same shape (a limit, a feature's switch): a sealed record marked `[Settings("Section")]` where it's
taken, each parameter read from `Section:Parameter` (`Section__Parameter` in the environment), required unless nullable
or defaulted, and taken by constructor, never `IConfiguration` or `IOptions` ([Settings](shape.md#settings)):

<!-- snippet: settings-record -->
```csharp
// The settings a handler needs, checked as the Host starts.
[Settings("Trials")]
internal sealed record TrialSettings(int Days, string? Banner = null);
```
<!-- end-snippet -->

**Held:** a sealed record, one value per parameter, bound by its project's generated registration
([LEVEE120](rules.md#levee120-settings-are-a-record-the-apps-composition-binds)); a provider's key taken by nothing but its
registration ([LEVEE270](rules.md#levee270-a-providers-key-is-read-by-its-registration-alone)); no setting read by name outside an
`[AdapterSetup]` or what composes ([LEVEE039](rules.md#levee039-a-setting-is-read-from-its-record-never-by-name)); no
`[Secret]` set in a committed `appsettings*.json` ([LEVEE037](rules.md#levee037-a-secret-setting-is-never-committed));
every key unset or unconverted named at once as the Host starts ([startup checks](reference/startup-checks.md#settings)).
**You decide:** the section and its parameters, which are secrets, their defaults, and each deployment's values.

### Its setup

Its setup registers the client, its address, its options and its authentication; the project's generated registration
calls it wherever the app composes, so no Host or Composition is edited:

<!-- snippet: provider-setup -->
```csharp
// Called by the project's generated registration wherever the app composes (LEVEE118).
[AdapterSetup]
internal static void AddAcme(IServiceCollection services, IConfiguration configuration)
{
    services.AddLeveeProvider<AcmeApi, AcmeSettings>(settings => settings.Url, options => configuration.GetSection("Acme:Calls").Bind(options))
        // Every attempt that reaches Acme carries its key, read by Levee from the record as the attempt leaves: no handler.
        .AddLeveeKey(ProviderKey.Bearer<AcmeKey>(key => key.Key));
}
```
<!-- end-snippet -->

Its key goes on each attempt that reaches the vendor, where the vendor reads it: `ProviderKey.Bearer<AcmeKey>(key =>
key.Key)` (`Authorization: Bearer`), `.Header<AcmeKey>("X-Api-Key", key => key.Key)`, `.Headers<AcmeKey>(("X-Account",
key => key.Account), ("X-Key", key => key.Key))`, `.Basic<AcmeKey>(key => key.Account, key => key.Key)` or
`.Query<AcmeKey>("api_key", key => key.Key)`, each member one of the record's settings selected as itself, the key a
`[Secret]`. Levee reads the members from the values the record was bound with, never the record itself, so no code of the
app's runs with the key; puts them on only as the attempt is handed to the wire, after every handler, and takes them off
again before control returns; sends them to the address the registration made alone (a client configured after it to
point elsewhere is refused, nothing sent); and leaves them off a send that carries a credential of its own
(`WithCredential`). A request that already carries the key's header (a handler's, the action's `WithHeader`) is refused,
since the vendor would read two. A vendor that signs each request by a scheme of its own still takes a handler, from its
settings record; Levee can't then say where that key goes, and asks for it wherever the Host starts.

**Held:** a setup is an internal static method of an Adapter project taking `(IServiceCollection, IConfiguration)`,
called by its project's generated registration alone, never by hand
([LEVEE118](rules.md#levee118-an-adapters-setup-is-its-registrations-to-call)); a client registered twice stops the app
as it composes. **You decide:** what the adapter registers (its typed client, its options, its authentication, a vendor's
SDK), and for a client several adapters share, an Infrastructure project's registration that Composition calls.

## The typed client

The provider's name is what its calls are logged and traced under. `Naming` is how the vendor names members on the wire
where a record's `[JsonPropertyName]` doesn't say; camelCase when unset.

<!-- snippet: provider-client -->
```csharp
// The vendor's API as the vendor writes it: each action declared once, by what it does there.
[Provider("acme", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeApi(ProviderClient<AcmeApi> acme)
{
    [ProviderAction("rates.find", Acts.Reads)]
    public Task<Result<AcmeRate>> RateAsync(string zip3, CancellationToken ct) =>
        acme.SendAsync<AcmeRate>(ProviderRequest.Get($"rates/{Uri.EscapeDataString(zip3)}"), ct);
}

internal sealed record AcmeRate(string Zip3, decimal Cost);
```
<!-- end-snippet -->

The method is the action: `SendAsync` takes the action's name from its caller (`[CallerMemberName]`), so the declaration
reaches the send without the call restating it. A send from anywhere but an action, or one naming its action by hand,
fails the build (LEVEE023). Past the build, a send from a method that isn't one of the client's actions is thrown; one
naming another declared action by hand is caught only by the build.

`ProviderRequest` is what an action sends: `Get`, `Post`, `Put`, `Patch` or `Delete`, a path under the base address
(never an absolute one), `.WithQuery` (escaped), `.WithHeader`, `.WithIdempotencyKey`, and a body that's one of the
vendor's records. `Delete` takes a body too, for a vendor whose API requires one (a webhook's removal naming what it
removes): HTTP gives a DELETE's body no general meaning, and some proxies and gateways drop it, so send one only where the
vendor documents it. A request goes only to its provider's origin, judged on the address as it resolves, not the path as
written: one that leads elsewhere (`" //host"` resolves to another host) is thrown before anything is sent. Escape what's
put into a path (`Uri.EscapeDataString`).

A body, sent or read, is a record class of the vendor's that the wire writes as an object, or `Unit` for none: never
text, a `JsonElement`, a collection, an enumerable record, a record with its own `[JsonConverter]`, a class with settable
members or a record struct, none of which holds the vendor to members of its own. One predicate decides, compiled into
both LEVEE023 and the client. A document that's no record (a PDF, an image) is sent as its bytes or parts
([below](#a-document-sent-as-its-bytes)), and read as its bytes, held to its media type ([below](#a-document-read-as-its-bytes)).

A typed client several adapters share (one vendor's transport behind two ports) lives in an Infrastructure project.
`[AdapterSetup]` is an Adapter project's alone, so the shared client's registration is a public `IServiceCollection`
extension of the Infrastructure project's, called by the Composition project (or a Host that composes itself), and the
adapters over it take the client in their constructors.

**Held:** in an Adapter or Infrastructure project nothing but a typed client sends HTTP, a send is made only from an
action and names none by hand, and its body is a vendor's record
([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)); only the Adapter,
Infrastructure and composing roles reference `Levee.Http` ([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may));
a request that leads off its provider's origin is thrown before anything is sent. **You decide:** the provider's name and
`Naming`, its actions and records as the vendor documents them, and how its answers map into the app's types.

### A document, sent as its bytes

A body that's no record (a scan, a mail's attachment saved to the member's Drive) is sent as its bytes,
`ProviderContent.Bytes(mediaType, bytes)`, or as parts: `ProviderContent.Related(...)`, a `multipart/related` body whose first
part is its root (a file's metadata, one of the vendor's records, `ProviderPart.Json(record)`, then its bytes,
`ProviderPart.Bytes(mediaType, bytes)`), as Google's uploads take them, or `ProviderContent.FormData(...)`, each part named
as the vendor's form names it (`.Named("file", "scan.png")`). `ProviderRequest.Post`, `Put`, `Patch` and `Delete` take it,
to a path or a tenant's endpoint, with any credential, a grant's included:

<!-- snippet: provider-upload -->
```csharp
// A mail's attachment saved to the member's Drive, under their consent: its metadata and its bytes, one multipart/related
// upload, keyed so every send of it is one file at Acme.
[ProviderAction("files.upload", Acts.ByKey)]
public Task<Result<AcmeFile>> UploadAsync(OAuthGrant grant, string name, string mediaType, byte[] bytes, [SendId] string sendId, CancellationToken ct) =>
    drive.SendAsync<AcmeFile>(ProviderRequest.Post("upload/files?uploadType=multipart",
            ProviderContent.Related(ProviderPart.Json(new AcmeFileMetadata(name, mediaType)), ProviderPart.Bytes(mediaType, bytes)))
        .WithCredential(ProviderCredential.Granted(grant)).WithIdempotencyKey(sendId), ct);
```
<!-- end-snippet -->

It's written once for the call, as a record is: its parts framed between a boundary made of what they carry, so the same
parts are the same bytes, every attempt and the send after a 401 carry the same bytes under the same key, and a recording
finds them. Every hold of a send holds it: its origin and no redirect, its key (in a header or the query: a key in a
member of a document is refused with where it goes instead), a billed send's record, a once marker, its events and traces.
Nothing of it is logged: a trace, and a dropped send in Development, say a body was sent, never what. Its media type is held
as it's made: one `type/subtype`, its parameters as written (`text/csv; charset=utf-8`), sent as it is, no wildcard. JSON
and a form are records, sent as one, and a JSON document goes as a part beside its metadata; multipart is made of parts, its
boundary Levee's. A `multipart/related` body names its root's type (`type="application/json"`).

Levee keeps a copy of the bytes it's handed (a change to the array after changes nothing sent) and, for parts, the body
as framed; nothing is streamed. `MaxRequestBytes` (32 MiB unless the deployment raises it, 1 KiB to 256 MiB) bounds the
body as written, its parts' headers and framing included, measured before it's framed: past it, the send is
`provider.request_too_large`, nothing recorded or sent, its message the fix (refuse a document that large where the app
takes it, raise the bound where the vendor takes more, or send it in pieces by the vendor's resumable upload, an action per
piece). A recording names a document by all its bytes: a `[Secret]` member of its metadata isn't masked there.

A stand-in reads what was sent, `request.Bytes`, `request.ContentType` and `request.Parts`, each a `SentPart` (its
`ContentType`, a form's `Name` and `FileName`, its `Bytes`, `Read<T>()` for a record); a test asserts the same on the
provider's faked wire, `<yourWire>.Sent[0].Parts` ([its decision](decisions/a-document-sent-as-its-bytes.md)).

**Held:** a body sent is a vendor's record or a `ProviderContent`, a part's record held to the same rule
([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)); a media type that isn't one, or is
JSON, a form or multipart as bytes, is refused as it's made; a document past `MaxRequestBytes` is answered
`provider.request_too_large` before anything is recorded or sent; a key in a document's member is refused
([run-time checks](reference/run-time-checks.md#vendor-calls)). **You decide:** the media type, the parts and their order,
each provider's `MaxRequestBytes`, and how large a document the app takes.

## Every action is sent again

An action declares what it does at the vendor, as one of four kinds:

- **`Acts.Reads`** changes nothing there (a lookup, a quote, a translation): sent again, it reads again. It's sent from
  anywhere an operation's code runs.
- **`Acts.Idempotently`** lands the vendor in the same state however often it's sent (an upsert by the app's own id, a
  delete by id).
- **`Acts.ByKey`** changes the vendor's state, held by the vendor to the idempotency key it carries, so every send of it is
  one act there (a charge, a message). It takes the key as a parameter and sends what `.WithIdempotencyKey(key)` returns, in
  the IETF's `Idempotency-Key` header, the one it names (`KeyHeader = "X-Request-Key"`), or
  [wherever else the vendor reads it](#where-the-key-goes), made of the key and the operation's scope
  ([A vendor account tenants share](#a-vendor-account-tenants-share)).
- **`Acts.Once`** changes the vendor's state, and the vendor holds it to no key (a letter, a call to a legacy API): Levee
  holds it to one send per key instead, by a marker of its own ([An action the vendor holds to no key](#an-action-the-vendor-holds-to-no-key)).

The last three change the vendor's state, so they're sent only from the handler of an operation declaring
`Effects.External` (`Effects = Effects.Write | Effects.External`), and such an operation declares
`Idempotency.Idempotent` (LEVEE105): a client, a job and a
process's next run try it again after a failure. A process's step sends such an operation, never the port itself
([Jobs & processes](jobs.md#steps)). Sent from anywhere else (a read, a write
that doesn't say it's external, an access policy or admission, outside any operation), it's thrown before anything is
sent.

A keyed send is written one way, and the build holds it to that shape rather than following values (LEVEE023): the
request built in the send, `.WithIdempotencyKey(...)` on it, the key a tree of `+` and interpolation over constants and
values of the action's own parameters that nothing can change once made, one of them its send id, marked `[SendId]`.
Each part is text the culture can't change (a string, a `Guid`, a `bool`, a `char`, an unsigned integer); anything else
(a signed id, an amount, a date) is taken as a string the caller made, since a key written one way on one worker and
another on the next is a new act at the vendor. The key itself is a string: a part that isn't one is interpolated, with no
format (`.WithIdempotencyKey($"{orderId}")`, `$"capture-{orderId}"`), never passed as it is.
[LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client) has the whole language.

<!-- snippet: levee023-wrong -->
```csharp
// Wrong: a fresh key on every attempt, so a retry the vendor already took is charged again.
[ProviderAction("charges.create", Acts.ByKey)]
public Task<Result<AcmeCharge>> ChargeAsync(AcmeChargeRequest charge, CancellationToken ct) =>
    acme.SendAsync<AcmeCharge>(ProviderRequest.Post("charges", charge).WithIdempotencyKey(Guid.NewGuid().ToString()), ct);
```
<!-- end-snippet -->

The client holds the rest before anything is sent: a keyed action sent without a key, any other with one, or its key
header set by `.WithHeader`. At the last handler before the wire, on every attempt, the key is held to the value it was
taken with, so a handler that rewrites or drops it is thrown, since each attempt it changed would be a new act.

### Where the key goes

A key goes where the vendor reads it on that endpoint, one place of three the action declares: a header
(`Idempotency-Key`, or `KeyHeader`); a query parameter, `KeyQuery`, which `.WithIdempotencyKey(key)` adds after the
path's own query; or a top-level member of the body, `KeyMember`, named as the wire writes it (the provider's `Naming`),
which the body carries itself, equal to the key `.WithIdempotencyKey(key)` is handed, as JSON text or a form's field, and
which Levee sends carrying the vendor's key in its place, every other byte as written.
Name the place the vendor's reference documents for that endpoint: a vendor ignores a key where it doesn't read one,
and every send is a new act there. More than one place fails the build
([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)) and stops the app as it
composes.

<!-- snippet: provider-key-query -->
```csharp
// Acme's refunds read their key from the query: Levee puts it there.
[ProviderAction("refunds.create", Acts.ByKey, KeyQuery = "idempotency_key")]
public Task<Result<AcmeRefund>> RefundAsync(string charge, [SendId] string sendId, CancellationToken ct) =>
    acme.SendAsync<AcmeRefund>(ProviderRequest.Post($"charges/{Uri.EscapeDataString(charge)}/refunds").WithIdempotencyKey(sendId), ct);
```
<!-- end-snippet -->

<!-- snippet: provider-key-member -->
```csharp
// Acme's transfers read their key from the body's request_id: the body carries it, the key WithIdempotencyKey is handed.
[ProviderAction("transfers.create", Acts.ByKey, KeyMember = "request_id")]
public Task<Result<AcmeTransfer>> TransferAsync(string account, decimal amount, [SendId] string sendId, CancellationToken ct) =>
    acme.SendAsync<AcmeTransfer>(ProviderRequest.Post("transfers", new AcmeTransferRequest(account, amount, sendId)).WithIdempotencyKey(sendId), ct);
```
<!-- end-snippet -->

Each is held as the header is. Before anything is sent or recorded: the key's query parameter set by `.WithQuery`, or
written into the path's own query, is thrown, and so is a body that doesn't carry the key, carries another, or carries it
twice. At the last handler before the wire, on every attempt: the query parameter is in the address once, equal to the
key, so a handler that signs the query beside it is sent and one that rewrites or repeats it is thrown; a body that
carries the key leaves as it was written, its bytes and media type, so a handler that rewrites it is thrown. A header
the last handler takes off every request (`traceparent`, `tracestate`, `baggage`) is no place for a key, refused as the
app composes; a per-call credential in the key's header or parameter is refused before anything is sent.

**Held:** a key in more than one place fails the build
([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)) and stops the app as it
composes; the key's parameter set by `.WithQuery` or in the path's own query, and a body that doesn't carry the key,
carries another or carries it twice, are thrown before anything is sent; a handler that rewrites either is thrown at the
wire. **You decide:** the place the vendor's reference documents for that endpoint, and its name there.

### What a key names

A key is one act at the vendor, so it names each distinct send the app means: every send of one act carries the same
key, and no two acts share one. A key of too little makes two sends one: a subscription's monthly charge keyed by the
subscription alone goes through in its first billing period and never again, since the vendor answers the second
period's charge as the first's. A key of too much (a time, an attempt's count) makes each run of one send a new act.

So give each intended send its own stable key: a send id made of what durably names the send (the subscription and its
billing period, the id of the event that calls for a message), kept where every run of the send reads it, in the input of
the job that sends, or on the aggregate when the send is recorded there. It's then the same however often the send is
run: a job's retry, a run after a crash. Name what the send is for in what the operation is asked, too: the same intent
can arrive twice by other routes (a second job, an operator's rerun), and asked for a period already paid, the renewal
below does nothing, while the next period gets a key of its own:

<!-- snippet: key-enqueue -->
```csharp
// The period is the command's, and one already paid is renewed again as nothing: the same intent arriving twice (a
// second job, an operator's rerun) charges once. The send id names the subscription and that period, so the
// charge is one act at the vendor however often its job is sent.
if (subscription.Paid(operation.Period))
{
    return Unit.Value;
}
if (operation.Period != subscription.NextPeriod)
{
    return Error.Validation("subscriptions.period_ahead", $"The next period to pay is {subscription.NextPeriod}.");
}
var period = subscription.Renew();
var queued = await jobs.EnqueueAsync(new ChargeSubscription(subscription.Id, period.Amount, SendId: $"{subscription.Id}:{period.Id}"), null, ct);
```
<!-- end-snippet -->

<!-- snippet: key-send -->
```csharp
// The send id the job's operation hands the port, passed on by the adapter as handed: every method it's carried by marks it.
[ProviderAction("charges.create", Acts.ByKey)]
public Task<Result<AcmeCharge>> ChargeAsync(AcmeChargeRequest charge, [SendId] string sendId, CancellationToken ct) =>
    acme.SendAsync<AcmeCharge>(ProviderRequest.Post("charges", charge).WithIdempotencyKey(sendId), ct);
```
<!-- end-snippet -->

The send id is made once, by the operation that decides to send, and carried from there as it was made: in the job's
input, through the port, into the key. Every method it's carried by marks its parameter `[SendId]` (the port's, the keyed
action's, a helper's between) and passes on its own as handed; the adapter's method passes on the one its port's method
marks, and the handler that calls the port passes what it was asked (`operation.SendId`), building no key of its own. One
built there, of the entity's id alone, is a send nobody decided: whether a note's followers hear of it once or on every
edit is the decision of the operation that queued the mail, which the handler can't see. The build holds each method to
the mark where it passes one on
([LEVEE130](rules.md#levee130-a-send-id-is-made-where-the-send-is-decided)), so this is refused:

<!-- snippet: key-made-where-sent -->
```csharp
// Wrong: the send id made where it's sent, of the note alone. Whether followers hear once per note or once per edit is
// the decision of the operation that queued this, which this handler can't see: an edit's mail would be the first's.
public Task<Result<Unit>> HandleAsync(NotifyFollowers operation, OperationContext context, CancellationToken ct) =>
    mail.SendAsync(operation.NoteId, operation.Tenant, $"note-posted:{operation.NoteId}", ct);
```
<!-- end-snippet -->

`context.NewId()` is a send id only in an operation that runs once, held by its caller's idempotency key: a client's
retry under a live key gets the committed answer back, and a run rolled back took its job with it. Anywhere it runs
again, it makes another. The entity's id alone is the key only for an action meant once per entity, ever. A version the
caller read (an `IVersionedOperation`'s `ExpectedVersion`) is one only if no edit decides two sends: two sends one edit
decides share it, and Postgres's `xmin` wraps.

**Held:** a keyed send's key is LEVEE023's language over its own parameters, one of them marked `[SendId]`
([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)); the send id is passed on as
handed, from the operation's input to the key ([LEVEE130](rules.md#levee130-a-send-id-is-made-where-the-send-is-decided));
an External operation declares `Idempotency.Idempotent` ([LEVEE105](rules.md#levee105-operations-with-effects-declare-their-idempotency));
an action that acts, sent from anything but an External operation's handler, is thrown before anything is sent.
**You decide:** what durably names each send (the subscription and its period, the event's id), and where it's kept (the
job's input, the aggregate).

### A vendor account tenants share

A send id is unique in its scope, made of the app's own ids (`order-paid:{order.Id}`), so two tenants sending through one
vendor account (the platform's) can make the same one, and the vendor would answer the second tenant's charge with the
first's. So the key the vendor is sent is never the send id itself: it's an HMAC of the send id and the operation's scope
(a tenant's `acme:live` and `acme:test` are two), under a secret Levee makes once with its schema
(`levee_vendor_key_secret`) and never changes, written as a UUID. Two scopes' equal send ids are two keys; one send id in
one scope is the same key on every node, every run and every release. The key says nothing of the scope or the send id to
the vendor, or anyone it's shown to, and is 36 characters whatever the send id's length, within every vendor's limit and
taken where a vendor wants a UUID.

It's every `Acts.ByKey` send: to the provider's own address, with its own credentials or one chosen per call, and to a
tenant's endpoint alike, since Levee can't tell a connection the platform holds from a tenant's own, and two tenants can
name one endpoint. The connection isn't part of it: a tenant that connects one vendor account again, under a new
connection, sends its retries under the same key. An `Acts.Once` action's key is its marker's, kept per scope already,
and its `webhook-id` is the send id it's handed, which its landed read looks it up by.

A keyed send reads the secret once per database, beside the operation's unit as a billed send's record is, and keeps it;
a send whose secret can't be read isn't sent (`store.unavailable`, transient). A Host that registers a keyed action
doesn't start against an installation from before 0.11.0, or a runtime role not granted `levee_vendor_key_secret()`, until
its owner upgrades it ([startup checks](reference/startup-checks.md#vendor-calls)). A billed send's record keeps its scope
and connection, as before, and no key: the vendor names a request on its invoice by `SendIdHeader`, the record's own id.

#### Upgrading to scoped keys

Every keyed send's key changes once, as the app upgrades: a send made under the send id and sent again under the new key
is a new act at the vendor. `ProviderOptions.UnscopedKeys = true`, where the provider's options are set, sends the send id
itself as before, so the upgrade's deploy changes no key. Then, to switch: pause what decides keyed sends (the jobs and
processes that send them, an operator's reruns), let every send already started finish, reconcile or retire every intent
already sent that could be sent again (a job that failed, a run an operator may repeat), set it off on every node, and
resume. Rolling back past 0.11.0 is the same switch the other way.

### An action the vendor holds to no key

A vendor that acts on every send it receives, and takes no key to answer a repeat with, is held to one send per key by a
marker of Levee's, `Acts.Once`. Its key is taken as `Acts.ByKey`'s is, the send id the deciding operation made, and goes
on the marker alone (and on a signed send's `webhook-id`); it's sent with a read of the vendor's that says whether an
earlier send under the key landed:

<!-- snippet: provider-once -->
```csharp
// Acme Post holds a letter to no key: Levee's marker does. A run that finds an earlier send may have landed reads the
// letter back by its reference instead, which Acme documents as complete: none found is none sent.
[ProviderAction("letters.send", Acts.Once)]
public Task<Result<AcmeLetter>> SendAsync(AcmeLetterRequest letter, [SendId] string sendId, CancellationToken ct) =>
    acme.SendAsync<AcmeLetter>(ProviderRequest.Post("letters", letter).WithIdempotencyKey(sendId), c => FindAsync(sendId, c), ct);

[ProviderAction("letters.find", Acts.Reads)]
public Task<Result<Landing<AcmeLetter>>> FindAsync([SendId] string reference, CancellationToken ct) =>
    acme.SendAsync<Landing<AcmeLetter>>(ProviderRequest.Get($"letters/by-reference/{Uri.EscapeDataString(reference)}"), reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<AcmeLetter>().Map(letter => Landing.Of(letter)),
        HttpStatusCode.NotFound => Landing<AcmeLetter>.Absent,
        // Acme says the letter is still being made: whether it landed can't be told yet.
        HttpStatusCode.Accepted => Landing<AcmeLetter>.Unknown,
        _ => reply.Unexpected(),
    }, ct);
```
<!-- end-snippet -->

A vendor may put an id of its own on what it sends in place of the one the app gave it (a mail vendor replacing the
message's `Message-ID`), so a landing that looks the send up by the app's id misses one that went, and `Absent` sends it
twice. The read looks up a marker the app chooses and the vendor keeps and answers with instead (a custom header, a metadata
field), the send id itself, set on the request where the action sends it, never trusted to the caller, and read back through
the same account. A vendor whose search by it lags its writes answers `Unknown` on a miss:

<!-- snippet: provider-once-marker -->
```csharp
// Acme Post sends a notice under an id of its own, in place of the one the app gave it, so a landing keyed on the app's id
// would miss a notice that went. The send id rides in a field Acme keeps and answers with, metadata.send_id, set here where
// it's sent, and the landing looks that up in the same account. Acme's search by it can lag its writes: a miss is Unknown.
[ProviderAction("notices.send", Acts.Once)]
public Task<Result<AcmeNotice>> SendNoticeAsync(AcmeNoticeRequest notice, [SendId] string sendId, CancellationToken ct) =>
    acme.SendAsync<AcmeNotice>(ProviderRequest.Post("notices", notice with { Metadata = new AcmeNoticeMetadata(sendId) }).WithIdempotencyKey(sendId),
        c => FindNoticeAsync(sendId, c), ct);

[ProviderAction("notices.find", Acts.Reads)]
public Task<Result<Landing<AcmeNotice>>> FindNoticeAsync([SendId] string sendId, CancellationToken ct) =>
    acme.SendAsync<Landing<AcmeNotice>>(ProviderRequest.Get($"notices?metadata.send_id={Uri.EscapeDataString(sendId)}"), reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<AcmeNotices>().Map(found => found.Data.Count > 0 ? Landing.Of(found.Data[0]) : Landing<AcmeNotice>.Unknown),
        _ => reply.Unexpected(),
    }, ct);
```
<!-- end-snippet -->

The marker commits before anything leaves, in a transaction of its own beside the operation's, as a billed send's
record does, so the operation's rollback never takes it. One run holds it at a time, by a claim with a lease (twice the
call's `TotalTimeout`): a second run that finds it held answers `effect.in_flight`, transient, and sends nothing. The
claim is checked at the last handler before the wire, as each attempt is handed over: a run whose lease ran out and lost
the marker to another hands nothing over. An attempt handed to the wire isn't sent again within the call, and a handler
of the provider's that hands one over twice is refused there.

How a call ends is the wire's to say. The vendor's own 2xx lands the marker, whatever a handler of the app's, the
action's read or the caller's cancellation made of the answer after; nothing handed over, or a 401 (or a 403 the action's read answers `reply.CredentialRefused()` to), leaves it
unsent, and the send after a refused credential is under the same claim; so does a 429, taken as the
vendor refusing a request it didn't act on, so a later run sends it; but one answering a request with no body, or with
`Expect: 100-continue`, is pending, since .NET may have sent that request twice over a closed connection. anything else (a 5xx, a timeout, an answer
broken off) leaves it pending. A run that finds it landed answers what the read finds and sends nothing; an action that
answers `Unit` has nothing to find, so there a read's `Unknown` is answered as the landing it is, and a 2xx
its own read, or its SDK, made a failure of is left pending. One that finds
it pending, held by no run, runs the read: `Landing.Of(record)` lands it and answers the record, `Landing<T>.Absent`
sends it again once the call's `TotalTimeout` has passed since the earlier attempt was handed over (until then it may still
reach the vendor, and the run answers `effect.in_flight`), and `Landing<T>.Unknown` answers `effect.may_have_acted`, never retried, for [the job's
discard](jobs.md#a-job-that-ends-unfinished) or an operator to settle ([An effect done
once](jobs.md#an-effect-done-once)). Answer `Absent` only from a read the vendor documents as complete: one that can lag
behind its writes says `Unknown` until it can't. The read never sees a 5xx or a timeout: Levee answers those itself
(`provider.unavailable`, transient, so the run tries again later), so its `Unknown` is an answer the vendor documents as
not telling yet (a 202 while it works). The read runs held to reads: an action that acts, sent from it, is
thrown. A marker made with one connection or tenant endpoint isn't read through another (`effect.may_have_acted`).

### A send the vendor bills for

A vendor that charges for every send it receives isn't harmless to send again: the answer is the same, but each send is
a charge. Declare the action by what it does, and `Billed = true`, on any kind (a keyed charge billed per request is
`Acts.ByKey` with `Billed = true`), and `SendIdHeader` where the vendor takes a request's id and names it on its invoice:

<!-- snippet: provider-billed -->
```csharp
[ProviderAction("prices.quote", Acts.Reads, Billed = true, SendIdHeader = "X-Request-Id")]
public Task<Result<AcmeRate>> QuoteAsync(string zip3, CancellationToken ct) =>
    acme.SendAsync<AcmeRate>(ProviderRequest.Get($"quotes/{Uri.EscapeDataString(zip3)}"), ct);
```
<!-- end-snippet -->

Levee records each send of it, and the app writes no record of its own. Before anything leaves, a row (the provider,
the action, the operation whose handler sent it, the principal's subject, its scope, a send id, when) commits in a
transaction of its own, opened under the operation's scope and principal; a send whose record can't commit is never
sent, and answers the store's failure (`store.unavailable`). After the call, its outcome commits the same way: answered
(with the vendor's status), unsent (a handler of the app's answered it before the wire, from its cache), or failed (with
Levee's code), and whether it may have reached the vendor (false only when nothing of it was handed to the wire). The
outcome is what the wire saw, read at the last handler before it: the vendor's own status, or the exchange's failure,
whatever a handler of the app's made of it for the caller (a cache's fallback after a failure, a 503 rewritten as 200). One
record is one send: a handler of the provider's that hands an attempt to the wire a second time, or changes its send id,
is refused there, before it leaves. Beneath every handler, .NET's own handler sends a request without a body again on a
new connection when a pooled one closed before answering, which Levee can't turn off: the vendor then receives one
attempt twice, both carrying its one send id. The record is one row per call, its attempts before the wire included.
So reconcile the vendor's receipts against it by send id, which the vendor sees only where the action names a
`SendIdHeader`; a vendor
that bills a transport's resend twice under one id is the one case the record can't prevent. The operation's rollback takes neither with it, and a process that stops
mid-send leaves its record with no outcome, read back as `BilledOutcome.Unknown` that may have reached the vendor. The
send id is the call's id in the logs, and goes to the vendor in `SendIdHeader` where the action names one.

The record is Levee's write, not the operation's: a billed lookup is still a read in the catalog
(`[Operation(..., Effects = Effects.Read)]`, the default), its own transaction read-only, and its record commits all the
same. Declare what the operation does, never `Effects.Write` for the bill.

`IBilledSends` reads them back, in the operation's own transaction and scope (its handler, or an `IAdmission` of it), so a tenant reads its own and a platform
operation every tenant's:

<!-- snippet: billed-sends-read -->
```csharp
// Acme's invoice, reconciled: every quote Levee recorded in the month, in this tenant's scope, that may have reached Acme.
internal sealed class BilledQuotesHandler(IBilledSends sends) : IOperationHandler<BilledQuotes, IReadOnlyList<BilledQuoteView>>
{
    public async Task<Result<IReadOnlyList<BilledQuoteView>>> HandleAsync(BilledQuotes operation, OperationContext context, CancellationToken ct)
    {
        if (!DateTimeOffset.TryParseExact(operation.Month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var from))
        {
            return Error.Validation("quotes.month", "A month is written 2026-11.");
        }
        var billed = await sends.ListAsync(from, from.AddMonths(1), ct);
        return Result<IReadOnlyList<BilledQuoteView>>.Success([.. billed
            .Where(s => s.Provider == "acme_quotes" && s.MayHaveReached)
            .Select(s => new BilledQuoteView(s.Id, s.At, s.Operation, s.Outcome.ToString()))]);
    }
}
```
<!-- end-snippet -->

A read of them keeps nothing, however `[Cached]`. A billed read of the vendor's answer, `[Cached]`, is answered again,
since a send's record counts in no generation; one of what no tenant owns may be kept for every tenant, each call it
answers told the sends it saved ([Caching](caching.md#kept-for-every-tenant)).

The cost is two commits per billed send, on a connection apart from the operation's, made from its connection string
in a pool of its own, and the send waits for the first. That connection must reach what the operation's does (its
server, database, role and search path), or the send is refused: name them in the connection string, not a physical
connection initializer or a list of hosts. A billed send outside any operation's handler or long step (an access
policy, an admission, a hosted loop, a Tool's own work) has no operation, process or scope to be held to, so it's refused
before anything is sent ([run-time checks](reference/run-time-checks.md#vendor-calls)): send it from the handler of the
operation that needs it, or from a process's long step where the call runs for minutes
([A billed send from a long step](jobs.md#a-billed-send-from-a-long-step)). A test of the adapter alone, outside any operation, registers `Levee.Testing`'s in-memory recorder and asserts
what it recorded ([below](#testing-an-adapter)); a pipeline test reads its tenant's with `LeveePostgres.BilledSendsAsync`
([Testing](testing.md#what-the-database-holds)). A Host that registers a billed action doesn't start against an
installation from before 0.10.0, or a runtime role not granted the record's writers, until its owner upgrades
it ([startup checks](reference/startup-checks.md#vendor-calls), [Postgres](postgres.md#setup-as-the-owner)).

**Held:** each send recorded before it leaves, its outcome set once after, only through Levee's writers, read by the
runtime role held to its scope ([Postgres](postgres.md#the-runtime-role)); a send whose record can't commit isn't sent,
and one outside an operation's handler or long step is refused before anything is sent
([run-time checks](reference/run-time-checks.md#vendor-calls)); a Host against an installation from before 0.10.0
doesn't start ([startup checks](reference/startup-checks.md#vendor-calls)). **You decide:** which actions are `Billed`,
the `SendIdHeader` the vendor names on its invoice, and how the app reconciles `IBilledSends` against it.

#### Which connection it was made with

An app whose tenants bring their own vendor credential (billed to the tenant) beside the platform's own sends each call
with the one it chose, and the vendor bills each credential apart. A credential chosen per call fits no handler fixed
where the client is registered, so the action takes it as a `ProviderCredential`, made at the adapter's edge from the
connection the app chose (`ProviderCredential.Bearer(connectionId, token)`, `.Basic(connectionId, username, password)`,
`.Header(...)`, `.Query(...)`) and handed to
`WithCredential`. It goes to the wire alone, on every attempt, prints as its connection alone, and the record keeps the
connection's id, never the credential:

<!-- snippet: provider-connection -->
```csharp
// Authenticated per call, by the connection the app chose: the credential goes to the wire alone, and the billed
// send's record names its connection.
[ProviderAction("prices.lookup", Acts.Reads, Billed = true)]
public Task<Result<AcmeRate>> LookupAsync(string zip3, ProviderCredential credential, CancellationToken ct) =>
    acme.SendAsync<AcmeRate>(ProviderRequest.Get($"lookups/{Uri.EscapeDataString(zip3)}").WithCredential(credential), ct);
```
<!-- end-snippet -->

`BilledSend.Connection` reads it back, so the invoice for each credential is reconciled against the sends made with it;
a send with none was made with the provider's own credentials, those its registration configures. The span says it too,
`levee.provider.connection`. The last handler before the wire holds the credential as it was taken: a handler of the
provider's that rewrites it (its own authentication) is refused there, on any attempt, since the vendor would
authenticate another connection than the record names; and a credential whose connection is named by itself is refused
where it's made ([run-time checks](reference/run-time-checks.md#vendor-calls)).

A tenant's own credential, kept on the app's connection, is sealed there: its forms take the `Sealed<TCredential>` and
name each member that goes on the wire, `ProviderCredential.Bearer(sealed, c => c.Token)`,
`.Basic(sealed, c => c.Username, c => c.Password)`, `.Header(sealed, name, c => c.Key)`,
`.Headers(sealed, (name, c => c.Account), ...)`, `.Query` and `.Path`, opened only as the send is made, in the operation
that loaded it, and named on the record as its row, never as text the adapter passes ([A tenant's vendor
connection](connections.md)).

A billed action on a tenant's endpoint (`AddLeveeEndpointProvider`), one the platform pays for, is recorded as any vendor's
is, and its record names the endpoint's origin, `BilledSend.Origin` (`https://hooks.tenant.example`), never its path or
query, which can carry the tenant's secret: two tenants' endpoints under one provider reconcile apart, as
`provider.attempt` tells them apart ([A tenant's endpoint](connections.md#a-tenants-endpoint)). A send to the provider's
own address names none.

HTTP Basic (RFC 7617) is the username and password joined by a colon, as UTF-8, in base64, encoded as it's sent: a
username holding a colon, or either holding a control character, is refused where it's made, or, sealed, answered
`provider.credential_unreadable` at the send.

A vendor that reads its key from the URL's path alone takes it as `ProviderCredential.Path(connectionId, key)`, and the
action's path names the segment it goes in, `ProviderCredential.InPath` (`{credential}`), once, before any query:

<!-- snippet: provider-path-credential -->
```csharp
// A key the vendor reads from the URL's path alone: the path names where it goes, ProviderCredential.Path fills it.
[ProviderAction("areas.find", Acts.Reads, Billed = true)]
public Task<Result<AcmeArea?>> AreaAsync(string zip, ProviderCredential key, CancellationToken ct) =>
    acme.SendAsync(ProviderRequest.Get($"{ProviderCredential.InPath}/areas/{Uri.EscapeDataString(zip)}").WithCredential(key), reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<AcmeArea>().Map<AcmeArea?>(area => area),
        HttpStatusCode.NotFound => Result<AcmeArea?>.Success(null),
        // A key Acme doesn't know: no retry helps until the connection's key is fixed.
        HttpStatusCode.Unauthorized => reply.CredentialRefused("Acme doesn't know the connection's key"),
        _ => reply.Unexpected(),
    }, ct);
```
<!-- end-snippet -->

The key is escaped as one segment's data, so it adds no segment, query or fragment, and a key of dots, or a path whose
segment its resolution drops (`{credential}/../open`), is refused before anything is sent. Every handler of the
provider's, and .NET's own telemetry of the send (its `System.Net.Http` events, which log a path whole), is handed the
address with `{credential}` in it: the key is put in only at the last handler before the wire, once the address was held
as it was taken, on every attempt. Levee logs and traces a call by its provider and action, never its address, the
factory's request logs are off for a provider, and .NET's own span of each attempt isn't made
([below](#logs-and-events)), so the key reaches the wire and nothing else of the app's. A test's `VendorSend.Path` shows
the segment as `{credential}`, and `Carries(key)` compares it. A path that names the segment with no path credential to
put there, or a path credential with no segment named, is refused before anything is sent. A key interpolated into the
path by hand is the action's own text, logged nowhere by Levee but named by no record either: send it as the credential.

A vendor that refuses the credential (a key it doesn't know, a client it disabled) is answered `reply.CredentialRefused(why)`
in the action's read: `provider.credential_refused`, never transient, its own code apart from an answer the platform
didn't expect ([Reading the answer](#reading-the-answer)).

A billed send made in a job whose operation declares a discard names the job, so the job's end says whether one may have
reached its vendor ([Jobs & processes](jobs.md#a-job-that-ends-unfinished)); and in a job with a deadline, an action that changes the
vendor is held to it before its record is opened and before each handoff ([Jobs & processes](jobs.md#a-jobs-deadline)).

Levee's retries are the one repeat the app can't see, so a billed action is sent again within its call only after an
attempt that failed before the wire (a provider's handler, its authentication). One handed to the wire may have reached
the vendor whatever it ended in, since .NET's own handler may resend on a fresh connection after a pooled one closed
under it, so its failure is answered transient, and its caller decides: a client's retry, a job's or a process's next run
runs the handler again, which sends, and records, again. `Retries` isn't how a billed read is held: it holds every action
of the provider, and an operator who raises it bills twice again.

**Held:** the credential goes to the wire alone, on every attempt, and a handler of the provider's that rewrites it is
refused there; one whose connection is named by itself is refused where it's made, and a path credential with no
segment named for it, or a segment with none, before anything is sent
([run-time checks](reference/run-time-checks.md#vendor-calls)); a sealed one opens only as it's sent.
**You decide:** which connection a call uses, the credential made from it, and what `provider.credential_refused` tells
the tenant.

#### A credential in several headers

A vendor that reads a connection's credential from several headers together (an account's id and its key) takes it as
one, `ProviderCredential.Headers(connectionId, (name, value), ...)`, sent by the same action:

<!-- snippet: provider-credential-headers -->
```csharp
// Acme reads a connection's account and its key from two headers: one credential, one connection on the record.
internal sealed class AcmeAccountLookups(AcmeLookupsApi acme)
{
    public Task<Result<AcmeRate>> LookupAsync(string zip3, AcmeConnection connection, CancellationToken ct) =>
        acme.LookupAsync(zip3, ProviderCredential.Headers(connection.Id, ("X-Acme-Account", connection.Account), ("X-Acme-Key", connection.Key)), ct);
}
```
<!-- end-snippet -->

It's one connection on the billed send's record, held part by part: every header goes on every attempt, and a handler
that rewrites any one is refused at the wire, naming that header. A vendor's refusal, `reply.CredentialRefused()`,
refuses it whole, and an exchange has it again whole: one that hands back the refused credential, its headers in another
order or case, is sent nothing more. No part is logged, traced or thrown; a test's `VendorSend` compares it,
`Carries(credential)` holding every part, and refuses `Header(name)` of any. It's refused where it's made with no
headers, one named twice in any case, or one the last handler takes off every request (`traceparent`, `tracestate`,
`baggage`); and before anything is sent or recorded, with a part set by `.WithHeader` beside it, or in the header the
action sends its key or send id in. A secret sent by `.WithHeader` under a name of its own is the action's text, which
Levee can't tell from any other header: send every part in the credential.

**Held:** one connection on the record, held part by part: a handler that rewrites any header is refused at the wire;
no headers, one named twice or a trace header is refused where it's made, and a part beside `.WithHeader` or in the
action's key or send id header before anything is sent ([run-time checks](reference/run-time-checks.md#vendor-calls)).
**You decide:** the headers' names as the vendor documents them, and the connection whose values fill them.

## Reading the answer

`SendAsync<TResponse>(request, ct)` reads a 2xx's body as `TResponse`; anything else is unexpected. An action whose
vendor answers more than one way reads the answer itself:

<!-- snippet: provider-read -->
```csharp
[ProviderAction("parts.find", Acts.Reads)]
public Task<Result<AcmePart?>> FindAsync(string number, CancellationToken ct) =>
    acme.SendAsync(ProviderRequest.Get($"parts/{Uri.EscapeDataString(number)}"), reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<AcmePart>().Map<AcmePart?>(p => p),
        HttpStatusCode.NotFound => Result<AcmePart?>.Success(null),
        HttpStatusCode.UnprocessableEntity => reply.Read<AcmeRefusal>().Bind<AcmePart?>(r => r.Code == "discontinued"
            ? Error.Validation("parts.discontinued", "That part isn't made any more.")
            : reply.Unexpected($"a refusal Acme doesn't document, {r.Code}")),
        _ => reply.Unexpected(),
    }, ct);
```
<!-- end-snippet -->

The read is handed whatever Levee doesn't answer itself ([Failures](#failures)): `reply.Read<T>()` reads the body into a
vendor's record, `reply.Bytes(expectedMediaType)` a document as its bytes, `reply.Header(name)` a header, `reply.CredentialRefused(why)` the vendor refusing the call's credential
(the status its documentation gives for a key it doesn't know or a client it disabled), and `reply.Unexpected(why)` an
answer the action doesn't read.

A record is its schema, read as strictly as the contract is: a required member missing, a null the record doesn't take, a
member sent twice, a number as a string, an enum by number, or what isn't JSON is `provider.unexpected_response`. A
member the record doesn't name is skipped, since vendors add fields without notice; a field renamed is still a required
one missing.

A value the app's type refuses (a rate of zero) is the vendor breaking its contract, answered
`Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, ...)` from the adapter, not the domain's validation error, which
would tell the caller their input was wrong. A refusal's text for people isn't the app's to repeat: map its code.

### A document, read as its bytes

A body that's no record (an invoice's PDF, a scan, a tenant's export) is read whole as the bytes the vendor sent, by the
action's own read:

<!-- snippet: provider-bytes -->
```csharp
// A part's drawing is a PDF, no record: read as the bytes Acme sent, held to the media type asked for.
[ProviderAction("parts.drawing", Acts.Reads)]
public Task<Result<byte[]>> DrawingAsync(string number, CancellationToken ct) =>
    acme.SendAsync(ProviderRequest.Get($"parts/{Uri.EscapeDataString(number)}/drawing").WithHeader("Accept", "application/pdf"), reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Bytes("application/pdf"),
        _ => reply.Unexpected(),
    }, ct);
```
<!-- end-snippet -->

`reply.Bytes(expectedMediaType)` takes one media type, `type/subtype` (a wildcard or a parameter is thrown): an answer
whose `Content-Type` is another, none, or more than one is `provider.unexpected_response`, its parameters (a `charset`)
aside. The body is the one Levee already read, within
`MaxAnswerBytes` (4 MiB unless the deployment raises it, up to 256 MiB): past it, the send is unexpected before the read
runs. A request asks for JSON (`Accept: application/json`) unless the action names its own `Accept`, which is then the
only one sent. A JSON body the app reads is one of the vendor's records, `Read<T>()`; bytes are for one it keeps as sent.

Only an `Acts.Reads` action sent whole reads bytes: one that changes the vendor answers what it did, a record the app is
held to, and a streamed send is read as it arrives. Either is answered `provider.unexpected_response` with its fix, never
sent again ([run-time checks](reference/run-time-checks.md#vendor-calls)). In Development, a stand-in answers a document
with `StandInAnswer.Body(HttpStatusCode.OK, "application/pdf", <yourBytes>)`, and a recording run passes it through unkept;
a test answers it on the provider's wire, `<yourWire>.AnswersBody(HttpStatusCode.OK, "application/pdf", <yourBytes>)`
([its decision](decisions/a-vendors-body-read-as-bytes.md)).

## A vendor's answer kept

A paid or slow lookup whose answer stays true for days (a valuation, a company's registry entry) is kept at its action:
`Keeps = true` on an `Acts.Reads` action, and its read says, per answer, how long it's kept with `KeepFor`. Asked again
within that time, by any call its key holds, the action sends nothing and is answered what was kept, whatever has been
written since; the adapter's own mapping, after `SendAsync`, runs on every hit:

<!-- snippet: kept-action -->
```csharp
// A valuation is paid for and good for two weeks; "none" for a day. The reply decides, since a vendor may say "not found"
// inside a 200. Asked again within it, by any call of the scope's, it sends nothing.
[ProviderAction("valuations.find", Acts.Reads, Billed = true, Keeps = true)]
public Task<Result<AvmValuation?>> ValuationAsync(string address, bool fresh, CancellationToken ct) =>
    avm.SendAsync(Valuation(address, fresh), static reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<AvmValuation>().Map<AvmValuation?>(v => v).KeepFor(TimeSpan.FromDays(14)),
        HttpStatusCode.NotFound => reply.KeepFor<AvmValuation?>(null, TimeSpan.FromDays(1)),
        _ => reply.Unexpected(),
    }, ct);
```
<!-- end-snippet -->

The read is static (what it keeps is every later call's), and the request is built the same way every time, its
credential the provider's own (or a tenant's, sealed on its connection's row, `WithCredential`), never part of the request:

<!-- snippet: kept-fresh -->
```csharp
// The same request every time, the vendor's key the registration's (never part of it): Fresh() skips the lookup for this
// call, and what it keeps replaces what was kept.
private static ProviderRequest Valuation(string address, bool fresh)
{
    var request = ProviderRequest.Get($"valuations/{Uri.EscapeDataString(address)}");
    return fresh ? request.Fresh() : request;
}
```
<!-- end-snippet -->

**Held:** only a read keeps ([LEVEE290](rules.md#levee290-a-kept-answer-is-a-reads)); `KeepFor` only in a kept action's
own static read, and every kept action has one ([LEVEE291](rules.md#levee291-a-kept-answers-time-is-its-replys)); no
secret in a kept request but its credential ([LEVEE292](rules.md#levee292-a-kept-request-carries-no-secret)); a credential
made from text, an exchange, an OAuth grant, a tenant's endpoint, a signed send, a header that authenticates set by hand,
a document's content, an SDK's call and a stream refused under `Keeps` before anything is sent; a provider with a kept
action refuses any handler of the app's in its client; a Host with a kept action and no key ring, or an installation
without the kept answers' tokens, doesn't start ([startup checks](reference/startup-checks.md#vendor-calls)).
**You decide:** how long each answer stays true, whether one account's answer may be handed to every scope sending with it
(`KeepsAcrossScopes`, a licensing decision), when to bump `KeepsVersion`, and when to ask afresh or forget.

### Where it's looked up

At the send, after the call's admissions and every hold of the send's own (a source's filter, the request's size, a
consent's, Development's), the credential judged as a send judges it (loaded by the operation's unit, opened, told to
`ICredentialOpenings`) and the request held as a send holds it, before any token is had or exchanged, any billed send
recorded or any attempt made. A miss goes on to all of those; retries and the resend after a 401 are inside it, and its
answer is kept once, after the call's last read. A hit on a billed action records no send: it's told as the product
event `outcome: saved`, `saved_from` the billed send that answered, under the call it answered, and a `[Cached]` read
whose fill it was part of keeps that send to tell its own hits.

In one process, concurrent misses of one key make one send: the rest, each past its own holds, wait for it, a waiter's
cancellation ending its wait alone; a send that keeps nothing (it failed, was cancelled, or its reply didn't keep) leaves
them to ask again, one leading. A waiter holds its handler's transaction as its own send would.

It's looked up and kept in a read's handler and in a write's. Sent from a long step, an access policy or an admission, a
kept action is sent each time and logged once as not kept: there's no unit to read its tokens in
([held](decisions/a-vendors-answer-kept-from-a-long-step.md)).

### What it's kept under

A key hashed under the installation's secret (HMAC-SHA256, derived apart from a vendor's idempotency keys), so nothing of it
is readable in the store: the scope and its holder; the account (a sealed credential's row, its column and what of it goes
where, never its value; a connection's own OAuth client's row; or the provider's own credential), at the provider's
address; the action; the request as sent but its credential (method, path as written, query, headers set by hand, body);
whether the action is billed; where the answer came from (the vendor, a test's wire, or what Development answers in its
place, so a stand-in's answer is never the vendor's); the record's shape as the wire reads it; `KeepsVersion`; and its
tokens (below). A credential rotated on its row keeps its answers; another row never sees them.

The record's shape is its members as the wire names them, which are required or may be null, its constructors, its
members' types as deep as they go, its enums' values and its converters by name: a deploy that leaves it alone keeps every
answer, and one that changes it misses. A converter's or constructor's changed code under the same names, or a read that
maps the vendor's reply differently, doesn't move it: raise `KeepsVersion`.

What's kept is the record the read answered, as the wire writes it, and the billed send that answered, sealed by the
app's Data Protection key ring under the key itself, in the `IDistributedCache` HybridCache keeps in alone (the keyed one
`HybridCacheOptions.DistributedCacheServiceKey` names, else the app's unkeyed one; a later answer replaces it for every
process), this process's memory where HybridCache has none: no store registered, or only .NET's in-memory one
(`AddDistributedMemoryCache`, which a web Host registers) beside .NET's own memory cache, for the time its reply said
and nothing else: no write drops it, and no day caps it. A store that's down, an entry that's corrupt and one that doesn't
open (a key ring lost) are each a miss, logged by its failure's type alone, never the call's failure; a failure, or a
reply its read didn't keep, is never kept, and neither is an answer over the shared store's largest entry
(`HybridCacheOptions.MaximumPayloadBytes`, 1 MB by default), logged once a process.

### Asking afresh, and forgetting

`request.Fresh()` skips the lookup for one call; what its read keeps replaces what was kept for every later call, and a
fill already under way when it began never overwrites it. From a write's handler, the adapter forgets what's kept:

<!-- snippet: kept-forget -->
```csharp
// From a write's handler: every valuation kept under the provider's own key for this scope, or the one for an address
// (erasure, an answer found wrong).
public Task<Result<Unit>> ForgetAsync(CancellationToken ct) => avm.ForgetAsync(ct);

public Task<Result<Unit>> ForgetAsync(string address, CancellationToken ct) => avm.ForgetAsync(nameof(ValuationAsync), Valuation(address, fresh: false), ct);
```
<!-- end-snippet -->

A forget replaces a token kept in Levee's schema (random, never a count), committed with the write that forgets, so
what was kept is under a key no later lookup makes, in every process, whatever the store still holds: nothing evicted
revives it, and a forget that rolls back forgets nothing. It drops the answers of the operation's own scope and holder:
by row, every slot on it; by request, that one, for every scope where the action keeps across scopes. Answers kept across
scopes are forgotten by row only by a platform operation. A send in flight as a forget commits keeps its answer under
the token it read, where nothing looks again; a write that loaded its credential before the row was replaced and
forgotten is neither answered what's kept nor keeps its own: it asks the vendor. A forgotten entry stays sealed in the store until its time passes.

### What it costs

A kept send reads its tokens in the operation's own transaction, one round trip on the connection it holds, under a
savepoint so a failure there is a miss and the transaction goes on; the installation's secret is read once per process.
A hit opens the credential locally and sends nothing; a miss is a send, its answer sealed and set once.

## A streamed answer

An answer read as it arrives (a model's tokens, server-sent events) is a send of its own, `StreamAsync`: each event's data
is read as the vendor's record as it comes, and the action answers a `ProviderStream<T>` to enumerate once.

<!-- snippet: provider-stream -->
```csharp
// A model's tokens, read as they arrive: a whole answer would wait out the model.
[ProviderAction("replies.stream", Acts.Reads)]
public Task<Result<ProviderStream<AcmeDelta>>> ReplyAsync(AcmePrompt prompt, CancellationToken ct) =>
    acme.StreamAsync<AcmeDelta>(ProviderRequest.Post("replies", prompt), ct);
```
<!-- end-snippet -->

A vendor whose events differ by name reads each itself, answering an `EventRead<T>`: `e.Read<T>()` its data (`.Map` it, or
`.Bind` it to what the data says the event is), `e.Skip()` one it passes over, `e.End()` its last word
(`e.DataIs("[DONE]")` compares a sentinel), or a failure, any `Error`: `e.BrokeOff(why)` an error it sends mid-answer,
`e.Unexpected()` one it doesn't read. `EventRead<T>.Item(value)` is an item not read from data. With
`endsWithEvent: true`, an answer that stops before its last word was cut off.

<!-- snippet: provider-stream-events -->
```csharp
// An error Acme sends mid-answer is its break, and its last word ends the answer even with the connection left open.
[ProviderAction("messages.stream", Acts.Reads)]
public Task<Result<ProviderStream<AcmeDelta>>> MessagesAsync(AcmePrompt prompt, CancellationToken ct) =>
    acme.StreamAsync(ProviderRequest.Post("messages", prompt), reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Events<AcmeDelta>(e => e.Name switch
        {
            "delta" => e.Read<AcmeDelta>(),
            "error" => e.BrokeOff("Acme's model is overloaded"),
            "stop" => e.End(),
            _ => e.Skip(),
        }, endsWithEvent: true),
        _ => reply.Unexpected(),
    }, ct);
```
<!-- end-snippet -->

The port says only that its values arrive over time, `Task<Result<IAsyncEnumerable<T>>>`, and the adapter maps each event
as it's read:

<!-- snippet: provider-stream-adapter -->
```csharp
// Mapped outside the read, so the stream the action answered is the one its reader lets go of.
[Adapter]
internal sealed class AcmeReplies(AcmeChatApi acme) : IReplies
{
    public async Task<Result<IAsyncEnumerable<string>>> ReplyAsync(string prompt, CancellationToken ct) =>
        (await acme.ReplyAsync(new AcmePrompt(prompt), ct)).Map(stream => stream.Select(delta => delta.Text));
}
```
<!-- end-snippet -->

The request asks for `text/event-stream` unless the action names its own `Accept`, and is sent again only before its answer's first byte; after it, nothing is
(Levee's retries, a handler of the provider's, a credential had again for a read that answers it refused), since what the
vendor did can't be undone. A failure past the first event is thrown from the enumeration as
`OperationFailedException` with Levee's code, and a handler that lets it go answers that error, rolled back, as if it had
returned it. The stream's call ends once: at its last event, on a failure, or as it's let go of (an enumeration stopped
early, the stream disposed, or nothing read for its idle timeout). An action done once (`Acts.Once`) isn't streamed: no
read of whether it landed can answer a stream.

**Held:** each event's data is read as the vendor's record, strictly, as a body is; the request is sent again only
before its first byte, after which it's held to `StreamIdleTimeout` and `MaxStreamBytes` rather than the total timeout;
a failure past the first event is thrown from the enumeration with Levee's code, answered and rolled back if the handler
lets it go. **You decide:** how events read by name (`reply.Events`), whether a last word ends it (`endsWithEvent`), and
the deployment's `StreamIdleTimeout` and `MaxStreamBytes`.

## Failures

A read never answers `Unavailable` without the wait the vendor names: what it's handed came after Levee answered what's
transient, so a refusal is `Error.Validation`, `reply.CredentialRefused(...)` or `reply.Unexpected(...)` ([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)).

| What happened | Code | Kind | Transient |
|---|---|---|---|
| A 429 | `provider.rate_limited`, with the vendor's `Retry-After` | Unavailable | yes |
| A 408, a 5xx, a timeout, the vendor unreached, an answer cut off, a provider's handler failing before anything left | `provider.unavailable`, with any `Retry-After` | Unavailable | yes |
| An answer the action doesn't read (a status, a body that isn't its record, a redirect, a body past `MaxAnswerBytes`) | `provider.unexpected_response` | Conflict | no |
| A stream that breaks off, goes quiet past `StreamIdleTimeout`, ends before its last word or is `e.BrokeOff(...)` | `provider.unavailable` | Unavailable | yes |
| A stream past `MaxStreamBytes`, or an event its read refuses | `provider.unexpected_response` | Conflict | no |
| The vendor refusing the call's credential (`reply.CredentialRefused`, a client-credentials client or token refused) | `provider.credential_refused` | Forbidden | no |
| A connection's sealed credential that doesn't open under its own row, or opens to what the send can't carry (a member missing, a control character in a header), nothing sent | `provider.credential_unreadable` | Forbidden | no |
| The key ring unable to reach the key a connection's sealed credential is sealed under, nothing sent | `provider.credential_unavailable` | Unavailable | yes |

A refused credential is `Forbidden`, a 403 to the caller, as `effects.undeclared` is: the platform's setup is what's
wrong, and an operator fixes it. It's no `Unauthenticated`, which would tell the caller to sign in again to the platform,
and no 5xx, which a client's generic retry policy sends again, a billed action billed again for each; and no `Conflict`,
which says the caller's request met the resource's state. Its code tells it apart, in a client and in the span's
`levee.error.code`, from an answer the platform didn't expect.

The codes are Levee's own (`LeveeErrors`), so an operation whose port a vendor serves declares none of them, and nothing
in its contract says a vendor serves it. A body its record won't read says only that: whatever reading it threw may quote
the body, so neither the error nor the log carries its message. The caller's cancellation is thrown, never answered;
anything else thrown (a read's bug, an authentication handler's) is a bug, answered `internal` by the dispatcher.

## Timeouts and retries

Levee's resilience handler is the provider's outermost: a total timeout over the whole call (30 seconds), retries (3,
from 2 seconds, doubling, with jitter) and each attempt's own timeout (10 seconds), within which its answer is read,
so a body that stalls is the attempt's failure. An answer is read only so far, `MaxAnswerBytes` (4 MiB): one whose
`Content-Length` says more is never read, and one that runs past it is read no further, the send then
`provider.unexpected_response`, never tried again, since sending it again gets the same answer. The cap holds for every
provider, a tenant's endpoint's and a token endpoint's included, and for a body a handler of the app's answers itself; a
billed send's record keeps the vendor's status, since the vendor answered. The total timeout is the call's one deadline:
the client's own `HttpClient.Timeout` is off, whatever its registration sets. A streamed answer is held to them up to its first byte; after
it, to `StreamIdleTimeout` (30 seconds with nothing reaching its reader, a vendor's keep-alive included) and
`MaxStreamBytes` (16 MiB) instead, so a long answer outlives the total timeout. Both timeouts run on the composition's
`TimeProvider`: a test registers a `FakeTimeProvider` and advances it past `StreamIdleTimeout` once the events before the
silence are read. A model slow to its first token raises
`AttemptTimeout`. `ProviderOptions` sets them per
deployment, checked as the client is registered.

An attempt is retried for what may succeed if sent again now: a 5xx or 408 that names no wait, a transport's failure, an
attempt's timeout. A keyed action carries its one key on every attempt; a billed one is retried only as
[above](#a-send-the-vendor-bills-for). A rate limit, or any answer naming its wait (`Retry-After`), isn't waited out inside
the call: it's answered with the wait, and its caller (a job) comes back then ([Jobs & processes](jobs.md)).

### What an attempt is

A call is one send of an action: one span, one billed record, one `attempts` count. An attempt is one message Levee's
retries make of it, through the provider's handlers, to the wire; it ends with its answer read whole (a streamed one's
first bytes), so its timeout and its retry cover a body that stalls. Levee's retries are a call's only attempts. A handler
of the app's that sends one attempt to the wire twice hands the same attempt over again: allowed where the action does nothing twice (a read, or a
keyed action under its one key), refused at the wire where it may not be sent again once it may have reached the vendor
(a billed action, one done once). A send after a refused credential is a call of its own, recorded as a retry of the
first, and made only for a refusal the vendor answered at the wire; a job's next run is a call of the job's. An SDK's call is one request, so one call ([below](#a-vendor-reached-by-its-sdk)).

Whether an attempt may leave is decided once, directly before the transport, past every handler and any wrapper of the
primary handler, from what the call holds rather than what a handler passes: it leaves only within its attempt and its
call (one a handler sends after either returned, or hands to Levee's retries a second time, never leaves), before the
call's total timeout, the attempt's and the job's deadline on the provider's clock, uncancelled by the caller whatever
token a handler forwards, and never once its streamed answer's first bytes arrived, which is told there too. A handler
of the provider's sends asynchronously: a synchronous `Send` is refused. What the transport does with what it's handed
is its own (.NET's handler resends on a new connection after a pooled one closed under it), as is a handler that keeps
a transport of its own and sends to it.

Any other resilience handler is taken out of the provider's pipeline (one added to its builder, or every client's from
`ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler())`, as Aspire's service defaults add), since it
would wait out a vendor's `Retry-After` inside the call. No redirect is followed, since one followed would carry the
body and every header but `Authorization` (a vendor's API key) wherever the vendor pointed.

## A vendor reached by its SDK

A vendor reached only by its SDK (AWS's, whose requests the SDK signs) is reached through the provider's pipeline all the
same: the typed client hands the SDK its transport, `ProviderClient<T>.Transport()`, and each SDK call is made in one of
its actions, `SendAsync(t => <the SDK's call>, ct)`, so the one request it sends has the provider's timeouts, retries,
failures, records and logs, as that action ([its decision](decisions/a-vendors-sdk-on-a-providers-pipeline.md)):

<!-- snippet: provider-sdk -->
```csharp
// Each SDK call made in an action, so what its request does at S3 is declared where it's made.
[Provider("aws_s3", Dev = DevUses.Local)]
internal sealed class S3Api(ProviderClient<S3Api> s3, IAmazonS3 sdk)
{
    // The bucket keeps no versions: the same key and bytes land the same object however often they're sent. S3 bills each
    // request, so each is recorded, and sent again only before the wire.
    [ProviderAction("objects.put", Acts.Idempotently, Billed = true)]
    public Task<Result<PutObjectResponse>> PutAsync(PutObjectRequest put, CancellationToken ct) =>
        s3.SendAsync<PutObjectResponse>(async t => await sdk.PutObjectAsync(put, t), ct);

    [ProviderAction("objects.head", Acts.Reads, Billed = true)]
    public Task<Result<GetObjectMetadataResponse?>> HeadAsync(string bucket, string key, CancellationToken ct) =>
        s3.SendAsync<GetObjectMetadataResponse?>(async t =>
        {
            try
            {
                return await sdk.GetObjectMetadataAsync(bucket, key, t);
            }
            // The SDK reads the answer Levee hands it back: its 404 is no object.
            catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
            {
                return Result<GetObjectMetadataResponse?>.Success(null);
            }
        }, ct);
}
```
<!-- end-snippet -->

The transport is handed straight to the SDK, the argument of its own `HttpClient` parameter or returned from its HTTP client
factory, and nothing else holds it. It owns no connection, so an SDK that caches it or disposes it changes
nothing; the SDK is set to the provider's origin, and its own retries off:

<!-- snippet: provider-sdk-setup -->
```csharp
// AWS's SDK asks a factory for its HttpClient: it's handed the provider's transport, and nothing else.
internal sealed class S3Transport(ProviderClient<S3Api> s3) : HttpClientFactory
{
    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => s3.Transport();
}

// On the provider's origin (path-style, so the bucket isn't a host of its own), its own retries off: Levee's are the call's.
internal sealed class S3Sdk(S3Transport transport, S3Address address, AWSCredentials credentials) : AmazonS3Client(credentials, new AmazonS3Config
{
    ServiceURL = address.Url.AbsoluteUri,
    AuthenticationRegion = address.Region,
    ForcePathStyle = true,
    MaxErrorRetry = 0,
    HttpClientFactory = transport,
});

internal sealed record S3Address(Uri Url, string Region);

internal static class S3Setup
{
    [AdapterSetup]
    internal static void AddS3(IServiceCollection services, IConfiguration configuration)
    {
        var address = new S3Address(new Uri(configuration["AwsS3:Url"] ?? "https://s3.us-east-1.amazonaws.com/"), configuration["AwsS3:Region"] ?? "us-east-1");
        services.AddLeveeProvider<S3Api>(http => http.BaseAddress = address.Url);
        services.AddSingleton(address);
        services.AddSingleton<S3Transport>();
        services.AddSingleton<IAmazonS3, S3Sdk>();
        // AWS's own chain (the environment's, a profile's, the instance's role), signed by the SDK: no handler of the provider's.
        services.TryAddSingleton(_ => DefaultAWSCredentialsIdentityResolver.GetCredentials());
    }
}
```
<!-- end-snippet -->

Kept anywhere else, it's an `HttpClient` of the adapter's own, and the build refuses it
([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)):

<!-- snippet: levee023-sdk-wrong -->
```csharp
// Wrong: the transport kept, an HttpClient of the adapter's own that anything can send through.
internal sealed class S3Transport(ProviderClient<S3Api> s3) : HttpClientFactory
{
    private readonly HttpClient _kept = s3.Transport();

    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => _kept;
}
```
<!-- end-snippet -->

Each SDK call is one call of its action, held as a typed request is before anything leaves: its request on the provider's
origin, an action that acts sent only from an External operation's handler, a billed one recorded. Whatever Levee doesn't
answer itself (a 2xx, a 4xx but 401) is handed back to the SDK as its answer, read whole within the attempt, and the SDK's
reading of it, its exceptions, is the action's to map in its call. What Levee answers (a rate limit or the vendor
unavailable, [Failures](#failures), a 401 as `provider.credential_refused`, a redirect as `provider.unexpected_response`)
is the call's answer, whatever the SDK made of it. An answer to HEAD keeps its `Content-Length`, the object's, past
`MaxAnswerBytes`; a body past it (a large object's GET) is `provider.unexpected_response`, since an SDK's answer isn't streamed.

A keyed SDK call hands Levee the send id and the SDK the key its call is handed, `SendAsync(async (key, t) => <the SDK's
call with key>, sendId, ct)`: Levee makes the vendor's key before the SDK builds its request, which it may sign, and the
request must carry that key, once, where the action says, or it's refused before anything leaves.

An SDK's call the vendor holds to no key is an action done once, [`Acts.Once`](#an-action-the-vendor-holds-to-no-key), its
marker and its read as a typed request's are: `SendAsync(async t => <the SDK's call>, sendId, ct => <the landed read>, ct)`.
The send id is the marker's, and Levee sends it nowhere: put it where the vendor keeps it. Where an earlier send may have
landed, the SDK's request isn't sent, and the read, an SDK call in a read action of its own or anything else that acts on
nothing, answers in its place. Amazon SES takes no idempotency key, and finds no mail by anything the app chose:

<!-- snippet: provider-sdk-once -->
```csharp
// SES holds a mail to no key: Levee's marker does. The send id rides as a tag, which SES's own events carry back.
[Provider("aws_ses", Dev = DevUses.Sandbox)]
internal sealed class SesApi(ProviderClient<SesApi> ses, IAmazonSimpleEmailServiceV2 sdk)
{
    [ProviderAction("mail.send", Acts.Once)]
    public Task<Result<Unit>> SendAsync(string from, string to, EmailContent content, [SendId] string sendId, CancellationToken ct) =>
        ses.SendAsync<Unit>(async t =>
        {
            await sdk.SendEmailAsync(new SendEmailRequest
            {
                FromEmailAddress = from,
                Destination = new Destination { ToAddresses = [to] },
                Content = content,
                EmailTags = [new MessageTag { Name = "send_id", Value = sendId }],
            }, t);
            return Unit.Value;
        }, sendId, _ => Task.FromResult<Result<Landing<Unit>>>(Landing<Unit>.Unknown), ct); // SES finds no mail by its tag.
}
```
<!-- end-snippet -->

Answering `Unknown`, it sends each mail once: a throttled one (429) is sent by a later run, one that landed answers done, and
one whose answer was lost answers `effect.may_have_acted`, never retried, for the job's discard or an operator to settle.

What the SDK sends is never sent undeclared: a request made outside any of its typed client's actions (an SDK call in the
adapter, a paginator enumerated after its action returned, a task the SDK left running) is refused before its body is
read, and so is a second request in one action's call (the SDK's own retry, an operation it sends in several requests,
which is one action per request). A body is read within the call's `TotalTimeout`, a stalled one `provider.unavailable`,
and one whose action has ended by then isn't sent. The SDK's request is sent under its action's cancellation and ends
with its action, whatever token the SDK passes, and the answer it's handed back is to the request it made
(`RequestMessage`).

**Held:** the transport handed straight to the SDK, never kept
([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)); an SDK's request outside its
client's actions, a second in one call, a keyed one without the action's key, or one done once without its landed
read is refused before it leaves ([run-time checks](reference/run-time-checks.md#vendor-calls)). **You decide:** the SDK's configuration (its
credentials; the provider's origin and its own retries off, or its requests are refused) and how each action maps the
SDK's answer and its exceptions.

## Authentication

Configured once, where the client is registered: the base address in `AddLeveeProvider`'s `configure` (ending in `/`, so
an action's path goes under it), and authentication on what it returns: the provider's key, `AddLeveeKey`
([its setup](#its-setup)); OAuth 2.0 client credentials ([below](#oauth-20-client-credentials)); or, for a signature of
the vendor's own making, a `DelegatingHandler`. The app's handlers run inside Levee's retries, each attempt a
message of its own, so what one attempt's handler adds doesn't carry into the next. A handler that needs a token from
another endpoint gets it through that endpoint's own typed client; an `HttpClient` of its own is refused (LEVEE023). A
handler that points a request away from its provider's origin, or changes its key, is thrown at the wire.

### OAuth 2.0 client credentials

Client credentials (RFC 6749 §4.4) are the app's own client id and secret exchanged for a short-lived bearer token, the
shape of most server-to-server APIs. A vendor that acts for each of the app's users, by their consent, is
[a user's consent](connections.md#a-users-consent): an authorization code exchanged for a refresh token, kept per connection.

A provider whose API takes such a token is registered with `AddLeveeClientCredentials<TSettings>` in place of an
authentication handler: the app's client (its token endpoint, its id and its secret) as `ClientCredentials` made from the
adapter's settings record, the secret marked `[property: Secret]` there, and `ClientCredentialsOptions` for what the
app's code decides (the scope, how the client authenticates at the token endpoint, the expiry skew). The record is
checked with every setting as the Host starts, and the token endpoint held to https then:

<!-- snippet: provider-client-credentials-setup -->
```csharp
// The vendor's addresses and the app's client there, as settings: the secret never printed or committed (LEVEE037).
[Settings("AcmeLedger")]
internal sealed partial record AcmeLedgerSettings(Uri Url, Uri TokenUrl, string ClientId, [property: Secret] string ClientSecret);

internal static class AcmeLedgerSetup
{
    // In place of an authentication handler: Levee exchanges the client's credentials for a token, keeps it and has it again.
    [AdapterSetup]
    internal static void AddAcmeLedger(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeLedgerApi, AcmeLedgerSettings>(settings => settings.Url)
            .AddLeveeClientCredentials<AcmeLedgerSettings>(settings => new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret),
                options => options.Scope = "balances.read");
}
```
<!-- end-snippet -->

The provider's actions carry no credential of their own:

<!-- snippet: provider-client-credentials -->
```csharp
// Sent with the token Levee had for the app's client: the action carries no credential of its own.
[Provider("acme_ledger", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Off)]
internal sealed class AcmeLedgerApi(ProviderClient<AcmeLedgerApi> ledger)
{
    [ProviderAction("balances.find", Acts.Reads)]
    public Task<Result<AcmeBalance>> BalanceAsync(string account, CancellationToken ct) =>
        ledger.SendAsync<AcmeBalance>(ProviderRequest.Get($"accounts/{Uri.EscapeDataString(account)}/balance"), ct);
}

internal sealed record AcmeBalance(decimal Available);
```
<!-- end-snippet -->

Levee exchanges the token at the token endpoint through a typed client of its own, `<provider>_client_credentials`,
with the provider's timeouts, retries and logs, on RFC 6749's wire whatever the provider's own `Naming`: the client
authenticated by HTTP Basic, or as the form's fields (`Authentication = TokenEndpointAuthentication.Body`) where the
vendor says, and the form never logged. The token is kept in the process, one per provider's registration, and had
again a skew before it expires (`ExpirySkew`, a minute, or half a shorter lifetime), counted in elapsed time, which a wall
clock set back can't stretch, and a day at most; one the vendor gives no lifetime is sent until it's refused, and one
answered empty or already expired is handed to no one. However many sends wait on a token, one exchange is made, on no caller's time: a caller that
stops waiting fails it for none of the others. A client the endpoint refuses (`invalid_client`, `unauthorized_client`) is
`provider.credential_refused`, and the next send asks again; an exchange it refuses otherwise,
`provider.unexpected_response`; an endpoint that can't be reached, `provider.unavailable`.

The token goes as the request's one `Authorization`, on every attempt, and only over https, to the machine itself too,
since the address is configuration every environment is deployed with: the provider's registration makes an https base
address (`AddLeveeProvider<TClient, TSettings>(settings => settings.Url)`), or the Host doesn't start. The provider's
client and its token endpoint's are each held to the origin registered: a configuration of either after that moves it
is refused before the token or the secret is sent. A request that carries a credential of its own (`WithCredential`, an
`Authorization` by `WithHeader`) is thrown before anything is sent, and a handler that changes the token is thrown at
the wire. What leaves is held directly before the transport, past every handler of the provider's and any wrapper of its
primary handler: its origin by its address and by any `Host` it names, read raw as the writer sends it, one value or
none (a shared ingress routes by it), its token, and a billed attempt's one hand-off.

A token the vendor answers 401 to, as the wire saw it, is let go, so no other send takes it, and had again for the
request's one more send (a 401 a handler of the app's made is the action's to read): a 401 says the vendor did nothing
with it, so the second send is safe whatever the action does, its key and its body the very bytes of the first, and
they're two sends, each recorded where the action is billed, the first answered 401 with its failure
`provider.credential_refused` and the second as a retry of it, `BilledSend.RetryOf`
([the decision](decisions/a-resend-after-a-refused-credential-names-the-send-it-follows.md)). A 401 to the token had
afresh is the client refused: `provider.credential_refused`, answered without the action's read.

A client kept as the provider's key, `[Settings("AcmeLedger", KeyOf = typeof(AcmeLedgerApi))]` beside the record its token
endpoint is read from, is registered by naming its members, `AddLeveeClientCredentials<AcmeLedgerSettings,
AcmeLedgerClient>(settings => settings.TokenUrl, client => client.ClientId, client => client.ClientSecret)`, the secret a
`[Secret]`: Levee reads them from the record's bound values only as an exchange starts, and its token endpoint's client
takes no handler of the app's, which would see the secret. Where Development answers the provider itself, no token is
had and the client isn't asked for.

Where each tenant brings its own client, the provider is registered with `AddLeveeConnectionClientCredentials` and an
action sends `ProviderCredential.ClientCredentials(sealed)`: the same exchange, its token kept per connection
([A tenant's own OAuth client](connections.md#a-tenants-own-oauth-client)).

**Held:** settings that don't make a client, a token endpoint that isn't https, or a provider's registration with no
https base address stop the Host's start ([startup checks](reference/startup-checks.md#vendor-calls)), and client
credentials registered twice stop the app as it composes; a credential of the action's own, the client or its token
endpoint moved off its registered origin, or a handler that changes the token is thrown before anything leaves
([run-time checks](reference/run-time-checks.md#vendor-calls)). **You decide:** the settings record (its secret
`[property: Secret]`), the scope, how the client authenticates at the token endpoint, and the expiry skew.

### A grant Levee doesn't make

An OAuth token endpoint takes a form, `application/x-www-form-urlencoded`, not JSON. `ProviderRequest.PostForm` sends one
of the vendor's records as one: each member a field, named as the provider's wire names it (`Naming`,
`[JsonPropertyName]`), its one value written as the wire writes it, a null member left out. A grant Levee doesn't make
(an assertion, a vendor's own) is a form the adapter sends to the token endpoint, an origin of its own, so a provider of
its own, with the timeouts, retries, failures, logs and billed record every vendor call has, its refusal of the
assertion `reply.CredentialRefused`:

<!-- snippet: provider-form -->
```csharp
// RFC 7523's JWT bearer grant, which Levee doesn't make: a form, sent to the token endpoint's origin by a typed
// client of its own.
[Provider("acme_auth", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Sandbox)]
internal sealed class AcmeAuthApi(ProviderClient<AcmeAuthApi> auth)
{
    // Sent again, it issues another token and changes nothing else at Acme.
    [ProviderAction("token", Acts.Reads)]
    public Task<Result<AcmeToken>> TokenAsync(string assertion, CancellationToken ct) =>
        auth.SendAsync(ProviderRequest.PostForm("oauth/token", new AcmeAssertionGrant("urn:ietf:params:oauth:grant-type:jwt-bearer", assertion)), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<AcmeToken>(),
            // An assertion refused is refused next time too: never transient, so no retry sends it again.
            HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized => reply.CredentialRefused("Acme refused the assertion"),
            _ => reply.Unexpected(),
        }, ct);
}

internal sealed record AcmeAssertionGrant(string GrantType, string Assertion);

internal sealed record AcmeToken(string AccessToken, int ExpiresIn);
```
<!-- end-snippet -->

<!-- snippet: provider-form-setup -->
```csharp
// The token endpoint is an origin of its own, so a provider of its own.
[AdapterSetup]
internal static void AddAcmeAuth(IServiceCollection services, IConfiguration configuration)
{
    services.AddLeveeProvider<AcmeAuthApi>(http => http.BaseAddress = new Uri(configuration["AcmeAuth:Url"] ?? "https://auth.acme.example/"));
}
```
<!-- end-snippet -->

Every member of a form is one value: text, a number, a boolean, an enum, a `Guid` or a date. A list, a record, or a
member a converter writes has no field to be, and LEVEE023 refuses it, as the client does before a send
([the rule](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)). A form's secret is a body, so
it's held as an `Authorization` header is: no log, span or record of Levee's holds it ([below](#logs-and-events)). The
token such an exchange answers is the adapter's to cache, and Levee's to have again when the vendor refuses it
([below](#a-token-the-app-exchanges-itself)). A refresh token and an authorization code are Levee's to exchange
([a user's consent](connections.md#a-users-consent)): a form of the app's that sends either is refused
([LEVEE150](rules.md#levee150-a-users-refresh-token-is-exchanged-by-levee), [LEVEE151](rules.md#levee151-a-users-authorization-code-is-exchanged-by-levee)).

### A token the app exchanges itself

A token the app exchanges per connection, its connections in its own database (a tenant's client, each its own), is no
registration's client credentials: the action takes a `ProviderCredentialExchange`, the app's own exchange, and sends
`WithCredential(exchange)`, its read answering `reply.CredentialRefused(...)` where the vendor refuses the token:

<!-- snippet: provider-credential-exchange -->
```csharp
// Authenticated by a token the app exchanges per connection: Levee has it before the send, and again, once, when Acme
// refuses it, the second send recorded as a retry of the first.
[ProviderAction("reports.find", Acts.Reads, Billed = true)]
public Task<Result<AcmeReport>> ReportAsync(string account, ProviderCredentialExchange token, CancellationToken ct) =>
    acme.SendAsync(ProviderRequest.Get($"reports/{Uri.EscapeDataString(account)}").WithCredential(token), reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<AcmeReport>(),
        HttpStatusCode.Unauthorized => reply.CredentialRefused("Acme refused the connection's token"),
        _ => reply.Unexpected(),
    }, ct);
```
<!-- end-snippet -->

The exchange is the app's, its cache too, handed the credential the vendor refused (null for the call's first), so it
has another rather than hand that one back:

<!-- snippet: provider-credential-exchange-tokens -->
```csharp
// The app's own exchange, per connection: each connection's token kept until Acme refuses it, then had afresh.
internal sealed class AcmeConnectionTokens(AcmeAuthApi auth)
{
    private readonly ConcurrentDictionary<string, ProviderCredential> _held = new();

    public ProviderCredentialExchange For(string connection, string assertion) => async (refused, ct) =>
    {
        // Let go before it's had again, so a failed exchange leaves no refused token for the next call; one another call
        // already put in its place is kept, and sent.
        if (refused is not null)
        {
            _held.TryRemove(KeyValuePair.Create(connection, refused));
        }
        if (_held.TryGetValue(connection, out var held))
        {
            return held;
        }
        var token = await auth.TokenAsync(assertion, ct);
        return token.Map(issued => _held[connection] = ProviderCredential.Bearer(connection, issued.AccessToken));
    };
}
```
<!-- end-snippet -->

Levee has the credential before anything is recorded or sent, and when the read answers it refused, has it again and
sends once more, the same bytes under the same key, as Levee does for its own client credentials: two sends, each
recorded where the action is billed, the first's failure `provider.credential_refused`, the second's `RetryOf` the first's
id, so reconciliation pairs them by the record, never by a status. Its span is tagged `levee.provider.credential_refused`,
the second's `levee.provider.retry_of` the first's call id. A second refusal is the call's answer, and the exchange isn't
asked again within the call: the app's cache keeps that replacement until the next call's first send is refused, one send
more than Levee's own client credentials spend, since it lets a refused token go itself. An exchange that hands back the
credential refused is sent nothing more, since the vendor would refuse it again, a charge for nothing; one that fails (its
token endpoint down, its client refused) is the call's answer, nothing sent. No loop of the
adapter's own around the action, and no second call to it.

**Held:** Levee has the credential before anything is recorded or sent and, refused, has it again and sends once more,
recorded as a retry of the first; an exchange that answers no credential is refused before anything is sent
([run-time checks](reference/run-time-checks.md#vendor-calls)), and one that hands back the refused one is sent nothing
more. **You decide:** the exchange and its cache per connection, letting go of the refused credential it's handed.

## Logs and events

`IHttpClientFactory`'s request logs are off for a provider, since they write each address whole. Levee logs under
`Levee.Http` the shape of each exchange and never a body, sent or read:

- each attempt, at Information: provider, action, attempt, status, length read (or how it failed), time, the call's id
  and its operation. An attempt its authentication fails before anything leaves is an attempt too;
- a streamed answer as it's let go of, at Information: its events and bytes read, and its time;
- a call that failed, by its code, never its message: at Warning when the code is Levee's (the vendor failing), at
  Information when it's the action's (a refusal the vendor documents);
- a body its record wouldn't read, at Warning: the record's name and the exception's type.

To see what a vendor was sent, read its own request log, by the call's id or the key. Each call is a client span of the
`Levee` activity source under its operation's (`acme rates.find`), tagged `levee.provider`, `levee.provider.action`,
`levee.provider.call`, `levee.operation`, `levee.provider.attempts` and, where the request names one, `levee.provider.connection`, a failure's `levee.error.kind` and
`levee.error.code` as the dispatcher's are, with an event per attempt (`levee.provider.attempt`). A vendor's failure is
no bug, so the span's status stays unset ([Telemetry](telemetry.md)). A send whose credential the vendor refused is
tagged `levee.provider.credential_refused`. A provider's client-credentials exchanges are spans of their own,
`<provider>_client_credentials token`; a send whose token was answered 401 ends tagged `levee.provider.token_refused`
too, logged at Information, and the send after it is a span of its own, tagged `levee.provider.retry_of` with the first's
call id, as an exchange's resend is; a send whose token or credential couldn't be had is logged by its code, and never
leaves. No token or client secret is in a log, a span, an exception or
a record of Levee's.

Where the app drains product events, each attempt is one too, `provider.attempt`, under the call whose handler sent it,
by its call's id, with what it was answered or how it failed, and nothing written for it
([Product events](events.md#a-vendors-sends)).

The vendor is sent none of the trace: no `traceparent`, `tracestate` or baggage item, a caller's or the app's. .NET's
own handler writes them into every request an `HttpClient` sends, with or without an exporter, OpenTelemetry's
HttpClient instrumentation writes them through the same handler, and ASP.NET Core's header propagation copies a caller's
onto each request. So the transport a call goes out on is held as the call first goes out on it, whatever a factory
filter put there: a `SocketsHttpHandler` has no such handler, and the headers are taken off every attempt just before
it, whatever added them. .NET's own span of each attempt isn't made (the call's span is Levee's, as its logs are), and
its `http.client.*` metrics are. A primary `HttpClientHandler`, whose propagation is the process's, is refused before
anything is sent: a client certificate goes in a `SocketsHttpHandler`'s `SslOptions`, a proxy in its `Proxy`, and the
development CA a stand-in for the vendor is trusted by on a developer's machine
([Where it's opened](connections.md#where-its-opened)). A
transport of the app's own making (a test's fake, a vendor SDK's handler) is handed the request without them; what it
writes itself is the app's to hold. There's no opt-in: a vendor that correlates by a request id of its own is sent one
by a handler of the provider's, as its authentication is, and a keyed or billed send's key or send id is one already.

## Usage an adapter meters

A vendor that isn't called over `Levee.Http` (a CLI streaming tokens, a gRPC or WebSocket sidecar, a voice pipeline) counts
usage Levee never sees: tokens, seconds of audio, a cost. The adapter reports it, in its own units, and Levee says whom it's
for. Each meter is declared on the adapter, `[Meter("<name>", "<unit>")]`, and the adapter takes `IUsage` and reports what
the vendor counted once it has, its calculations its own (a price table, its rounding). A unit is written as OpenTelemetry
writes one: a count in braces (`{token}`, `{request}`), `s` for seconds, `By` for bytes, and money as its ISO 4217 code
(`USD`, `EUR`), a meter per currency. A quantity is a `decimal`: a vendor's figure given as a JSON number is read as one,
never through a `double`, and one the vendor computed in binary (a cost of `0.0015531999999999998`) is rounded once, to the
precision the app bills in, stated where it's reported:

<!-- snippet: usage-adapter -->
```csharp
// The CLI prints its answer, what it used and what that cost as JSON. The tokens are observed; the cost is recorded, so neither
// a step that fails after it nor a crash takes back what the vendor already counted.
[Meter("assistant.tokens.input", "{token}")]
[Meter("assistant.tokens.output", "{token}")]
[Meter("assistant.cost", "USD", Recorded = true)]
internal sealed class CliAssistant(IUsage usage) : IAssistant
{
    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<Result<Draft>> DraftAsync(string prompt, CancellationToken ct)
    {
        using var cli = new Process { StartInfo = new ProcessStartInfo("assistant", ["--print", "--output-format", "json", prompt]) { RedirectStandardOutput = true } };
        cli.Start();
        AssistantAnswer answer;
        try
        {
            answer = await JsonSerializer.DeserializeAsync<AssistantAnswer>(cli.StandardOutput.BaseStream, Snake, ct)
                ?? throw new InvalidDataException("The assistant answered nothing.");
            await cli.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            cli.Kill(entireProcessTree: true);
            await cli.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        // Reported once the vendor counted it, whether or not the draft is any use. The vendor already spent it, so a report
        // that isn't recorded doesn't fail the draft: Levee logs it, counts it and says so in readiness.
        await usage.RecordAsync("assistant.tokens.input", answer.Usage.InputTokens, ct);
        await usage.RecordAsync("assistant.tokens.output", answer.Usage.OutputTokens, ct);
        // The CLI's cost is a binary double (0.0015531999999999998): read as a decimal, it's rounded once, to the
        // millionth of a dollar the app bills in, before it's reported.
        await usage.RecordAsync("assistant.cost", decimal.Round(answer.TotalCostUsd, 6, MidpointRounding.AwayFromZero), ct);
        return cli.ExitCode == 0 ? new Draft(answer.Result) : Error.Unavailable("assistant.failed", $"The assistant exited {cli.ExitCode}.");
    }

    private sealed record AssistantAnswer(string Result, decimal TotalCostUsd, AssistantUsed Usage);

    private sealed record AssistantUsed(long InputTokens, long OutputTokens);
}
```
<!-- end-snippet -->

The port says nothing of it: what a draft costs is the vendor's, and another adapter serving the port declares its own
meters (or the same, alike).

<!-- snippet: usage-port -->
```csharp
// A draft runs for minutes on an assistant's CLI, outside the platform: the port says what's needed, never what it costs.
[Port(RunsLong = true)]
public interface IAssistant
{
    Task<Result<Draft>> DraftAsync(string prompt, CancellationToken ct);
}

public sealed record Draft(string Text);
```
<!-- end-snippet -->

Whom a report is for is Levee's, never the adapter's: the call running where it's reported, as a vendor's send is metered
([Product events](events.md#usage-an-adapter-reports)). An operation's handler reports under its operation, scope, holder,
subject and how it came in (a job's run is `job`); a process's step, ordinary or long, under its process and caller, entered
as `process`. A handler a step sent reports as that handler, and a long step's adapter reports as the step from inside its
credential's handover too (`ICredentialHandover.OpenAsync`'s callback), however long it runs. A report from anywhere else
(an access policy, an admission, a hosted loop, a task a handler or step left running) is refused, as a meter no class
declares, a negative quantity, and a recorded meter at a parent's level are
([run-time checks](reference/run-time-checks.md#metered-usage)).

Every report is observed: a `usage` product event through the drains, best effort, and the `levee.usage` metric, by meter,
unit, operation and entry, never a tenant or a subject ([Telemetry](telemetry.md)). Nothing is written for it. A meter
declared `Recorded = true` is recorded too: before `RecordAsync` answers, a row (the meter, its unit, the quantity, the
operation and subject, the scope and holder, when) commits in a transaction of its own, beside the operation's or, for a
step's, in a short one held to the step's run, so the operation's rollback doesn't erase what the vendor already counted,
and a run a rescuer took records nothing. A step's record is written as its process's caller, as its writes are: a
caller no longer let into the scope (a membership revoked while the vendor worked) records nothing, and the report is
refused as that caller's write would be. A report whose record can't be confirmed (the database unreachable, a commit's
answer lost) is tried again under its one id, which the database answers as the row it is, and then answered
`store.unavailable`: it may have committed, and nothing is observed for it. A recorded meter reported from a read's handler
commits its row all the same, as a billed send's record does: the vendor counted it whatever the read answers.

Discarding the result is supported, and the conventional shape where the vendor's work is already done: an agent's turn
that acted doesn't fail over its metering. Levee says what wasn't recorded for it: a warning naming the meter, the
operation, how it came in and the error's code (never the quantity, the scope, the holder or the subject), the
`levee.usage.unrecorded` counter by those dimensions ([Telemetry](telemetry.md)), and, while the store is failing, the
Host's readiness Degraded (`Levee: recorded usage`) until a report is recorded again. Read it where the app mustn't go on
unrecorded (a prepaid balance spent only once its spend is recorded), and fail there: never report it again, since a report
is a new id, and one that wasn't confirmed may have committed.

`IUsageRecords` reads the recorded reports back in the operation's own transaction and scope (its handler, or an
`IAdmission` of it): a tenant reads its own, a platform operation every tenant's, a held call its holder's and those no
holder made. Each says whose it is: its scope, the holder its call held (null for none, or for a call reaching every
holder's rows), the operation, how that call came in (`Entry`), its subject and the subject's kind. `TotalsAsync` sums
them by scope, meter and unit, exactly, and `TotalsByHolderAsync` by holder too, so what each agent cost is one call; a
total per day is one call per day's window:

<!-- snippet: usage-read -->
```csharp
// A tenant's month of the assistant, a line per meter: its own recorded reports, summed by the database.
internal sealed class AssistantUsageHandler(IUsageRecords usage) : IOperationHandler<AssistantUsage, IReadOnlyList<UsageLine>>
{
    public async Task<Result<IReadOnlyList<UsageLine>>> HandleAsync(AssistantUsage operation, OperationContext context, CancellationToken ct)
    {
        if (!DateTimeOffset.TryParseExact(operation.Month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var from))
        {
            return Error.Validation("assistant.month", "A month is written 2026-11.");
        }
        var totals = await usage.TotalsAsync(from, from.AddMonths(1), ct);
        return Result<IReadOnlyList<UsageLine>>.Success([.. totals.Select(t => new UsageLine(t.Meter, t.Unit, t.Quantity))]);
    }
}
```
<!-- end-snippet -->

A read of them keeps nothing, however `[Cached]`. A Host that declares a recorded meter doesn't start against an
installation from before 0.23.0, or a runtime role not granted the reports' writer, until its owner upgrades it
([startup checks](reference/startup-checks.md#metered-usage)); one that declares only observed meters needs nothing. An
adapter's own test hands it an `IUsage` of the test's own and asserts what it was told; a pipeline test reads the `usage`
events Levee built from the fixture's capture ([the observed events, captured](testing.md#what-levee-holds-failed-or-held-by-a-test)).

**Held:** a meter declared on an adapter-side class, well formed and once, and a name the build sees reported only by the
class that declares it ([LEVEE145](rules.md#levee145-a-meter-is-declared-by-the-adapter-that-reports-it)); a report outside
any operation's handler or step, of an undeclared meter, negative, or recorded at a parent's level is refused
([run-time checks](reference/run-time-checks.md#metered-usage)); one name declared unalike, or a recorded meter with no
store or an installation without its writer, stops the start ([startup checks](reference/startup-checks.md#metered-usage));
a report is added only through Levee's writer and read by the runtime role held to its scope and holder
([Postgres](postgres.md#the-runtime-role)); a report that isn't recorded is logged, counted and, while the store fails, in
readiness, whether or not its caller reads the result. **You decide:** the meters, their units and which are recorded,
what the adapter counts, how it prices and rounds it, whether it reads a report's result, and what the app reads back.

## In development

Every provider says on its declaration what its sends reach in Development, so no handler branches on the environment
(no `if (IsDevelopment())`, no `enabled` flag): the difference is declared once, where a reader, the build and a PR's diff
see it. By default, a stand-in the adapter declares beside it, which Levee generates the interface of from the provider's
actions, one member per action: an action without an answer doesn't build, but for
[another Levee platform's](#another-levee-platform), whose stand-in answers only what it writes.

<!-- snippet: provider-standin -->
```csharp
// Acme in Development: each action answered as Acme would answer it, back through the provider's pipeline (its retries,
// records and logs), so no handler asks which environment it's in.
[StandIn(typeof(AcmeApi))]
internal sealed class AcmeStandIn : IAcmeApiStandIn
{
    public StandInAnswer<AcmeRate> Rate(StandInRequest request) => request.Path switch
    {
        "rates/000" => Vendor.NotFound(),
        var path => new AcmeRate(path["rates/".Length..], 4.95m),
    };
}

// Another answer a run chooses, with no code changed: dotnet levee dev --scenario acme=rate_limited.
[StandIn(typeof(AcmeApi), Scenario = "rate_limited")]
internal sealed class AcmeRateLimited : IAcmeApiStandIn
{
    public StandInAnswer<AcmeRate> Rate(StandInRequest request) => Vendor.RateLimited(TimeSpan.FromSeconds(30));
}
```
<!-- end-snippet -->

A provider sent under a connection's OAuth grant has no stand-in: it declares its sandbox, a local emulator or the vendor
itself, and its product behaviour is tested on its faked wire ([in development](dev.md#providers)).

An action that sends a typed request and reads its 2xx as a record by Levee's read (`SendAsync<AcmeRate>(request, ct)`, or
an `Acts.Once` send's with its landed read) is answered a value of that record, sent back as a 200 on the provider's
wire, or a vendor's failure: `Vendor.NotFound()`, `Vendor.RateLimited(wait)`, `Vendor.Timeout()` (no answer: the
attempt's timeout ends it), `Vendor.Down()`, `Vendor.BadAnswer()` (a 200 the read can't read), `Vendor.Refuses(status,
record)`, or `Vendor.Recorded()` (below). [Another Levee platform's](#another-levee-platform) operation is typed by
what it's asked too, `StandInAnswer<InvoicesInvoiceView>? InvoicesRaise(InvoicesRaise input, StandInRequest request)`, and
its subscription answers its items, `StandInItems<T>`. Any other action (one with its own read, an SDK's call, a stream) is
answered as the wire carries it, a status and a body, and its own read takes it:

<!-- snippet: provider-standin-wire -->
```csharp
// An action read by its own read is answered as the wire carries it, a status and its record, and that read takes it.
[StandIn(typeof(AcmePartsApi))]
internal sealed class AcmePartsStandIn : IAcmePartsApiStandIn
{
    public StandInAnswer Find(StandInRequest request) => request.Path switch
    {
        "parts/OLD-1" => Vendor.Refuses(HttpStatusCode.UnprocessableEntity, new AcmeRefusal("discontinued")),
        "parts/NONE" => Vendor.NotFound(),
        var path => StandInAnswer.Json(HttpStatusCode.OK, new AcmePart(path["parts/".Length..], "Gasket")),
    };

    public StandInAnswer Drawing(StandInRequest request) => StandInAnswer.Body(HttpStatusCode.OK, "application/pdf", "%PDF-1.7\n"u8.ToArray());
}
```
<!-- end-snippet -->

<!-- snippet: provider-standin-stream -->
```csharp
// A stream answered as its frames: a bare one is an event's data, a named one is written as the vendor names it.
[StandIn(typeof(AcmeChatApi))]
internal sealed class AcmeChatStandIn : IAcmeChatApiStandIn
{
    public StandInAnswer Reply(StandInRequest request) => StandInAnswer.Events("""{"text":"Hello"}""", """{"text":", world"}""");

    public StandInAnswer Messages(StandInRequest request) =>
        StandInAnswer.Events("event: delta\ndata: {\"text\":\"Hello\"}", "event: stop\ndata: {}");
}
```
<!-- end-snippet -->

The answer is made at the transport's edge, after everything Levee holds a send to: the provider's timeouts and retries,
its handlers (its authentication), a once marker's claim, a billed send's record and its log all run as they do for the
vendor, so the app's handling of a 404, a rate limit's wait or an outage is what Development exercises. `StandInRequest`
is the request as it reached the wire, its credentials left out: its `Method`, its `Path` under the base address, a
`Query(name)` and its `Body<T>()`, read on the provider's wire.

A provider that isn't stood in says what it uses instead:

| `Dev =` | In Development | For |
|---|---|---|
| (unset) | its stand-in | most vendors |
| `DevUses.Sandbox` | the vendor's test environment, which its Development settings point at | a payment API's test mode |
| `DevUses.Local` | an emulator the dev stack runs, which its Development settings point at | S3 on MinIO, LocalStack, Azurite |
| `DevUses.Real`, `Because = "..."` | the vendor, with a developer's credential, said why | what no stand-in, sandbox or emulator gives |
| `DevUses.Off` | every attempt answered 503: retried, then the vendor unavailable | a vendor the app must work without |
| `DevUses.Drop` | every action answered as sent, nothing sent, logged with what it would have sent (secrets left out) | a pixel, an analytics beacon: every action answers nothing |

`Off` and `Drop` stay two choices on purpose: they promise opposite things to the caller (`Off` fails, as an outage
would; `Drop` succeeds), and which one a provider takes is seen where it's declared. A Sandbox, Local or Real provider's
settings in `appsettings.Development.json` are what point it there; Levee chooses no settings.

A provider Development answers itself (a stand-in, `Off`, `Drop`, a delivery captured) has no credential had for it:
its key (`AddLeveeKey`) is never read, so its record isn't asked for as the Host starts, and no client-credentials token
is had. Its transport is one that refuses every send, never connected: nothing of it leaves, whatever reached it. Its
other settings (its address) are checked as ever, their Development values placeholders the vendor never sees. A key the
app keeps elsewhere (in the settings record beside the address, read by a handler) is one Levee can't say goes to that
provider alone, so it's asked for, and the start's message says how to make it the provider's. Where a send may reach the
vendor, the key is asked for as the Host starts: `--real`, `--record` (a request nothing was saved for is sent with it;
a replay never has it), `Sandbox`, `Local` or `Real`, a test that fakes its wire, and any environment but Development.
What's Levee's to say is what Levee holds and sends for the provider: an exchange of the app's (`WithCredential(exchange)`)
or a handler that sends through another provider is that provider's send, answered as its own `Dev =` says.

A run chooses per provider without code, `dotnet levee dev --off acme` (the outage drill), `--real acme`, `--record acme`
and `--scenario acme=rate_limited` ([providers in dev](dev.md#providers)). `--record` sends through once per request with
the development credential the provider's settings give and keeps the answer in the checkout, for the stand-in's
`Vendor.Recorded()` to replay.

Where it holds: a Host whose environment is Development, and a pipeline test's Host run as Development
(`WebApplicationFactory`'s default), which therefore uses the stand-ins; a test that fakes a provider's wire
(`AddLeveeVendorWire`) has its fake alone, nothing of Development's meeting its sends. Outside Development a provider is
answered as [its configuration](#outside-development-by-configuration) says, its vendor where it says nothing, and a Host
handed a run's choices refuses to start.

A provider whose sends are authorized by a user's OAuth grant isn't stood in: the grant's refresh would spend a real
token for a send that never leaves, so `Sandbox`, `Local` or `Real` is its choice, and a stand-in, `Off` or `Drop` is refused
before its token is had. An SDK's call is answered as its vendor's wire (`StandInAnswer.Body`), which the SDK reads; such
a vendor is usually `Local`.

**Held:** a provider with neither a stand-in nor a `Dev =` doesn't build
([LEVEE205](rules.md#levee205-a-provider-declares-what-it-uses-in-dev)), nor one dropped whose action reads an answer
([LEVEE206](rules.md#levee206-drop-is-for-a-provider-that-answers-nothing)), nor `Real` without its `Because`
([LEVEE207](rules.md#levee207-development-reaching-the-real-vendor-says-why)); a stand-in missing an action doesn't
implement its generated interface, a platform's answer in another shape than its member is refused
([LEVEE213](rules.md#levee213-a-stand-in-answers-as-its-interface-asks)), and one registered by hand is refused
([LEVEE020](rules.md#levee020-the-catalog-is-the-generators)); outside Development a Host handed a run's choices
doesn't start, nor one whose configured way it can't answer by, and Production refuses any but `Real`. **You decide:** which of the six each provider takes, its stand-in's answers and scenarios, and a
Sandbox, Local or Real provider's Development settings.

### Outside Development, by configuration

A staging deployment, or a sandbox for a partner's QA, can stand in some providers and reach the real staging API of
others. Each provider chooses on its own, in configuration: `Levee:Providers:<name>:Uses`, one of `StandIn`, `Real`, `Off`
or `Drop`, plus `Scenario`, a stand-in scenario it declares. The setting is honored in any environment that's neither
Development nor Production, whatever the app names it, and unset is `Real`, so an app that configures nothing changes
nothing:

```json
{
  "Levee": {
    "Providers": {
      "acme": { "Uses": "StandIn", "Scenario": "rate_limited" },
      "acme_mail": { "Uses": "StandIn" },
      "zip_lookup": { "Uses": "Real" }
    }
  }
}
```

A provider Levee answers itself there (`StandIn`, `Off` or `Drop`) behaves as in Development, but for what its log shows:

- its key is never read, and no token is fetched for it;
- under `StandIn` or `Drop`, a delivery it declares is captured and never sent, and under `Drop` any other send is
  answered as sent. Each is logged by its provider and action alone, `acme_mail messages.send captured, never sent`: no
  body, no recipient, no path. No collector keeps it, and the vendor's record marks nothing secret or personal for a log
  to leave out, so a sign-in code or an address never reaches a shared log;
- each attempt's line says what answered it, `acme rates.find attempt 1 answered 200 (33 bytes) by its stand-in's
  scenario 'rate_limited'`, where a vendor's answer reads `answered 200 (33 bytes)` alone.

A person signing in there reads their code from a stand-in that answers a fixed one, never from the log: the stand-in of
the vendor for a code [it makes and checks](sign-in.md#a-code-its-vendor-makes-and-checks) (`SmsCodes` or `EmailCodes`
declared with a send and a check), its check accepting a code the testers know; or that vendor left `Real`, in its test
mode. A code Levee makes, carried by a captured delivery, can't be read there.

As its start checks run (every app Host's do), a Host outside Development logs one line naming each provider Levee
answers itself and how, `acme (StandIn, scenario 'rate_limited'), acme_mail (StandIn)`, or that it answers none, as in
Production. A provider left `Real` reaches its vendor with its credentials, its deliveries included.

The start is refused, with a `Fix:`, when:

- a configured name is no provider the Host registers;
- `Uses` isn't one of the four, is `StandIn` for a provider that has no stand-in, or is `Drop` for one with an action
  that answers something. A delivery-only provider, every action a delivery, has no stand-in to declare: its captures
  answer it, so it takes `StandIn` with no `Scenario`;
- two providers' names differ only by case, so one section names both;
- a `Scenario` isn't one the provider declares, or is set without `StandIn`;
- a credential value is configured for a provider Levee answers itself, in a source Levee registered (its key record, a
  keyed client's id or secret, the members a projected client reads). The registration stays as it is, so the
  [mail adapter's](#a-port-and-its-adapters) `AddLeveeKey` starts unchanged with nothing set.

In Production, any `Uses` but `Real`, or any `Scenario`, refuses the start. A Production Host never reads the setting:
one built and never started still reaches every vendor. These refusals come before the settings' own check: a `Uses`
mistyped, or a staging's settings copied into Production, is named as itself, never as a key left unset.

The setting is never read in Development, where each provider's declaration and the run's choices decide. Neither are the
run's choices (`LEVEE_DEV_PROVIDERS`, `--record`'s recordings) read outside Development, and dev sign-in and the dev
provider page stay Development's alone. Setting one up, and what a staging Host needs besides, is in
[deploying](deploying.md#stand-ins-in-staging).

## Testing an adapter

The vendor's wire is the one thing faked, and only its provider's: compose as the app does
(`AddLeveeOperations(configuration)`), and fake the wire of the provider its typed client names,
`services.AddLeveeVendorWire("acme_pay")` (`Levee.Testing`), which returns it to queue answers on and assert what it was
sent. It's that provider's primary handler alone, set after every configuration of its client (a
`ConfigurePrimaryHttpMessageHandler` of the app's never displaces it), so everything above it (the typed client, Levee's
timeouts and retries, the provider's own handlers, the record's reading, the adapter's mapping) is what runs in
production, and every other client (another vendor's, a token endpoint's) keeps its own. A provider no typed client
names is refused before anything is sent, and two of one name don't register. Set `RetryDelay` to zero in the test's configuration and the
retries don't wait.

<!-- snippet: vendor-wire -->
```csharp
public AcmePaymentsTests()
{
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Providers:ShippingRates"] = "embedded",
        ["Providers:Payments"] = "acme",
        ["Providers:Mail"] = "acme",
        ["AcmeMail:Key"] = "mail-key-1",
        ["AcmeTexts:Key"] = "texts-key-1",
        ["AcmeVerify:Key"] = "verify-key-1",
        ["AcmePay:Url"] = "https://pay.acme.test/",
        ["AcmePay:Key"] = "key-1",
        ["AcmePay:Calls:RetryDelay"] = "00:00:00",
    }).Build();
    var services = new ServiceCollection().AddLogging().AddLeveeOperations(configuration);
    _acme = services.AddLeveeVendorWire("acme_pay");
    _services = services.BuildServiceProvider();
}
```
<!-- end-snippet -->

Each send takes the next answer queued, in order: `Answers(status, record)`, one of the vendor's records as the
provider's wire writes it; `AnswersJson(status, json)`, the vendor's JSON as its documentation shows it, for records the
test can't name; `Answers(status)`, no body; the last two with a `retryAfter` or other headers;
`AnswersBody(status, contentType, bytes)`, a document that's no record, read as its bytes; `Unreachable()`, the
connection failing; `TimesOut()`, never answered, until the attempt's timeout (set `Calls:AttemptTimeout` short);
`Streams(status, events => ...)`, server-sent events, each `Event(record, name)` or `EventData(json, name)`, then
`BreaksOff()` or `GoesIdle()` where the stream doesn't end. A
retry is a send, and a send with no answer left is thrown, naming it: an answer that repeated unasked would stand in for
a send nobody meant, a retry the test didn't count or a billed action sent twice. One that's meant to repeat says so,
`.EveryTime()` on the last answer queued: a vendor down for the whole call is
`Answers(HttpStatusCode.ServiceUnavailable).EveryTime()`, however many attempts `Retries` makes. So [the
failures](#failures) and [the retries](#timeouts-and-retries) above are an app's to test: a 429's wait answered and
never waited out, a 5xx sent again, a billed send that may have reached the vendor never sent again within its call.

<!-- snippet: vendor-wire-retry -->
```csharp
[Fact]
public async Task A_charge_Acme_failed_is_sent_again_under_its_one_key()
{
    _acme.Answers(HttpStatusCode.ServiceUnavailable).AnswersJson(HttpStatusCode.OK, """{"id":"ch_1"}""");

    using (AdapterOperation.Enter())
    {
        var charged = await _services.GetRequiredService<IPayments>().ChargeAsync(Guid.NewGuid(), 30m, "sub-1:2026-11", Ct);

        Assert.True(charged.IsSuccess, charged.Error?.Message);
    }
    Assert.Equal([1, 2], _acme.Sent.Select(s => s.Attempt));
    Assert.Single(_acme.Sent.Select(s => s.Key).Distinct());
    Assert.True(_acme.Sent[1].Carries("Authorization", "Bearer key-1"));
}
```
<!-- end-snippet -->

A streamed answer is tested as it's read, its break included:

<!-- snippet: vendor-wire-stream -->
```csharp
[Fact]
public async Task A_reply_is_read_as_Acme_streams_it_and_one_cut_off_fails_its_reader()
{
    // As Acme writes each event on the wire: its records are the adapter's own, internal to it.
    _acme.Streams(HttpStatusCode.OK, events => events.EventData("""{"text":"Hel"}""").EventData("""{"text":"lo"}"""))
        .Streams(HttpStatusCode.OK, events => events.EventData("""{"text":"Hel"}""").BreaksOff());
    var replies = _services.GetRequiredService<IReplies>();

    var whole = new List<string>();
    await foreach (var piece in (await replies.ReplyAsync("Hi", Ct)).Value.WithCancellation(Ct))
    {
        whole.Add(piece);
    }
    var cut = await Assert.ThrowsAsync<OperationFailedException>(async () =>
    {
        await foreach (var _ in (await replies.ReplyAsync("Hi", Ct)).Value.WithCancellation(Ct))
        {
        }
    });

    Assert.Equal("Hello", string.Concat(whole));
    Assert.Equal(LeveeErrors.ProviderUnavailable, cut.Error.Code);
}
```
<!-- end-snippet -->

`Sent` is every attempt as it reached the wire: its `Action`, `Attempt`, `Method`, `Path` under the base address as it
arrived (a key in the path as `{credential}`), `Query(name)`, `Header(name)`, `Body`, `Bytes` (the body's bytes exactly as sent) and `Read<T>()` (the body read back as the vendor's record), its `Key`
(wherever its action sends it, as the vendor read it) and the `SendId` it was made of, its `Connection`, and the `Operation` it was sent under (`AdapterOperation.Name` inside `AdapterOperation.Enter()`).
What arrived as its action sent it is read; a value a handler of the provider's added, changed or appended to (its
authentication, [a credential chosen per call](#which-connection-it-was-made-with)) is only compared,
`Carries("Authorization", "Bearer key-1")` or `Carries(credential)`, so no assertion's message, and nothing the wire
prints, holds a credential. A signed send's `webhook-id`, `webhook-timestamp` and `webhook-signature`
(`ProviderCredential.Signed`) are read: they're what its receiver verifies it by, none of them the secret, so a test checks
the signature by hand from them and `Bytes` as a receiver does ([Webhooks](webhooks.md#testing-it)). A billed action's send, outside any operation there, is recorded by
`services.AddLeveeBilledSendRecorder()`, which returns the recorder: assert its `Sends`, the record the app's database
keeps in production (`generate adapter --billed` writes it so). An `Acts.Once` action's marker, inside `AdapterOperation.Enter()`,
is kept by `services.AddLeveeOnceRecorder()`: assert its `Marks`. A kept action's answers, inside
`AdapterOperation.Enter()`, are kept in the test's memory by the wire, sealed by the key ring it registers
(`services.AddDataProtection()`), so its second call is answered without a send and a forget holds at once.

A test that proves a billed send was recorded (the lookup kept even when the change after it fails) runs the real
adapter over a faked wire, never a stand-in: a development adapter chosen by the port's setting never reaches
`Levee.Http`, so nothing it does is a send, billed or recorded, and a test through it proves nothing of the record. Point
the port at the vendor's adapter, fake its wire with `AddLeveeVendorWire`, and read the record where the test runs: in a
pipeline test, the tenant's sends as production keeps them, `LeveePostgres.BilledSendsAsync(tenant)` (read as the
app's role, held to that scope); in a test of the adapter alone, `AddLeveeBilledSendRecorder()`'s `Sends`.

A provider with client credentials has a token endpoint of its own, `<provider>_client_credentials` (with a user's
consent, `<provider>_authorization_code`), faked the same way, `services.AddLeveeVendorWire("acme_ledger_client_credentials")`, and its settings record set in the test's
configuration. An `Authorization` is only compared, whoever set it, and a token exchange's `Body` has its client secret
written `[secret]`, so no assertion's message holds either.

## Scaffolding an adapter

`dotnet levee generate adapter` writes the shape above for a port and a vendor, from the port's own signatures:

```sh
dotnet levee generate adapter AcmeRates --port IShippingRates --transport http --acts reads           # the diff it would write
dotnet levee generate adapter AcmeRates --port IShippingRates --transport http --acts reads --write   # written
```

It builds the Application project and reads the port from it, then writes in the Adapter project the typed client (an
action per port method, each answered by a vendor's record), its stand-in (each action answering `Vendor.Recorded()`
until its answers are written, [above](#in-development)), the adapter, and its setup (the base address from
`AcmeRates:Url`, a bearer key from `AcmeRates:Key`, options from `AcmeRates:Calls`); in the PipelineTest project, a test of
the port as the app composes it over the vendor's wire, faked ([above](#testing-an-adapter)). It adds `Levee.Http`,
`Levee.Testing` to the PipelineTest project, and the project references, and the
port's setting to the Host's `appsettings.json` when nothing of it is there and the port has no default.

`--acts` is what every action does at the vendor, [as `Acts` names it](#every-action-is-sent-again): `reads`,
`idempotently`, `bykey` or `once`. An action that acts is posted, and its test sends it inside `AdapterOperation.Enter()`.
`bykey` and `once` key each on the send id its port's method marks `[SendId]`, passed on as handed
([LEVEE130](rules.md#levee130-a-send-id-is-made-where-the-send-is-decided)); a method that marks none is refused, the
mark shown. `once` writes each action's landed read too, a 404 taken for none, and its test keeps the markers
(`AddLeveeOnceRecorder()`) and sends again one left unanswered ([its decision](decisions/scaffolding-adapters-whose-actions-act.md)).
A port method answering a stream (`IAsyncEnumerable<T>`) is refused: its action is [written by hand](#a-streamed-answer).

Each method answers `not_implemented` and each test holds the port's answer to a value left unwritten
(`Unwritten<ShippingRate>(...)`, which throws), so what's written builds and each test is red until the vendor's answer is
mapped to the value it means. The command lists what's left, which needs the vendor's documentation: each action's
request and answer, the mapping, where a key goes, what a landed read finds, how the vendor authenticates if not by a
bearer key, whether it bills each call (`--billed`), and what each test holds.

It writes nothing until `--write` and never overwrites: a rerun writes only what's missing, and a file that changed after
it was read is left alone. A destination it can't choose (two Adapter projects, two PipelineTest projects, a port two namespaces
name) is named before anything is written, with what chooses it (`--project`, `--tests`, the port's full name). A port
that already has its one adapter, no setting choosing among them, is refused too: remove that adapter to replace it, or
keep it serving by a setting that defaults to it, `[Port(SelectedBy = "Providers:Mailer", Default = "smtp")]` and
`[Adapter("smtp")]` on it, and the vendor is scaffolded beside it, the setting left unset
([its decision](decisions/a-vendor-scaffolded-beside-a-hand-written-adapter.md)).

**Held:** what it writes is held as the hand-written shape is
([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client),
[LEVEE130](rules.md#levee130-a-send-id-is-made-where-the-send-is-decided)), and builds, each test red until the answer is
mapped; nothing is written until `--write` or overwritten; a `bykey` or `once` port method that marks no `[SendId]` is
refused. **You decide:** each action's request and answer, the mapping, where a key goes, the authentication if not a
bearer key, whether it's `--billed`, and what each test holds.

## Another Levee platform

A platform built on Levee, called from another one's Adapter project, is a provider whose contract is already published: its
catalog. `connect` names it, asks it what the app's OAuth client there was granted, and writes the typed client:

```sh
export Billing__ClientId=<id> Billing__ClientSecret=<secret>               # the client that platform issued this app
dotnet levee connect Billing --url https://billing.contoso.example/ops     # its operations, typed, in Billing/
dotnet levee connect Billing                                               # again: what changed there, said and taken
dotnet levee connect Billing --check                                       # CI: fails once the platform serves another shape
```

It exchanges the client's credentials (`--token-url`, `/connect/token` beside the operations unless named), reads
`GET /ops/catalog` as that client, and writes four files in the Adapter project's `Billing/`, all committed: `Billing.g.cs`, an action
per operation with every type it reaches and its failure codes; `Billing.catalog.json`, what it was written from;
`Billing.connection.json`, what was asked; and, once, `Billing.cs`, the app's to change:

<!-- snippet: platform-client -->
```csharp
// Development sends nothing, each call failing as the platform down would: DevUses.Sandbox once Development's settings name
// a test environment of the platform's, or a client it issued for one; dotnet levee dev --real billing for one run.
[Provider("billing", Platform = true, Dev = DevUses.Off)]
internal sealed partial class BillingApi(ProviderClient<BillingApi> platform);

[Settings("Billing")]
internal sealed partial record BillingSettings(Uri Url, Uri TokenUrl);

[Settings("Billing", KeyOf = typeof(BillingApi))]
internal sealed partial record BillingKey(string ClientId, [property: Secret] string ClientSecret);

internal static class BillingSetup
{
    [AdapterSetup]
    internal static void AddBilling(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<BillingApi, BillingSettings>(settings => settings.Url)
            .AddLeveeClientCredentials<BillingSettings, BillingKey>(settings => settings.TokenUrl, key => key.ClientId, key => key.ClientSecret);
}
```
<!-- end-snippet -->

The app's port stays in the app's words, and its adapter maps between the two, as with any vendor. Its refusals too:
`MapRefusals` hands the adapter each failure the platform said, and one it answers null for is
`provider.unexpected_response`, naming the code, so no code of theirs reaches the app's callers undeclared. What the call
itself failed with (`provider.unavailable`, `provider.rate_limited`, `provider.credential_refused`) passes as it is, and a
subscription's stream is held to it as it's read, so it's mapped before its items:

<!-- snippet: platform-adapter -->
```csharp
// The other platform's types stop here: the app's port answers in the app's own words, and its own codes.
[Adapter]
internal sealed class BillingInvoicing(BillingApi billing) : IInvoicing
{
    public async Task<Result<RaisedInvoice>> RaiseAsync(Guid id, string customer, long cents, [SendId] Guid sendId, CancellationToken ct)
    {
        var raised = await billing.InvoicesRaiseAsync(new InvoicesRaise(id, customer, cents, new KernelCurrency("USD")), sendId.ToString(), ct);
        return raised.MapRefusals(refused => refused.Code switch
        {
            BillingErrors.CustomerUnknown => Error.Validation("invoicing.no_account", "The customer has no billing account."),
            _ => null, // provider.unexpected_response: a code of theirs is none of this app's
        }).Map(invoice => new RaisedInvoice(invoice.Id, invoice.State == InvoicesState.Paid));
    }

    public async Task<Result<IAsyncEnumerable<string>>> SupportAsync(string customer, CancellationToken ct) =>
        (await billing.SupportWatchAsync(new SupportWatch(customer), ct)).MapRefusals().Map(thread => thread.Select(message => message.Text));
}
```
<!-- end-snippet -->

- **A read** is `Acts.Reads`. **A write** is `Acts.ByKey` whatever it declares there, so one whose answer was lost is
  sent again under the same key and acts once. A send id the app carries as a `Guid` is passed as its text
  (`sendId.ToString()`). The platform keeps a key's answer for its `IdempotencyKeyLifetime` (24 hours unless it sets
  another), and one that carried a secret is answered `idempotency.replayed`, never given twice.
- **A subscription** answers a `ProviderStream<T>` ([A streamed answer](#a-streamed-answer)), held to `StreamIdleTimeout` and
  `MaxStreamBytes`: a long one (a chat left open) raises both, and is opened again when it ends. Its platform runs Levee
  0.12.2 or later, which says when a stream is done.
- **A failure** reaches the adapter under its own code and kind (`BillingErrors.CustomerUnknown`), but for what every
  provider's does: a 429 is `provider.rate_limited`, a quota's among them; a 5xx is `provider.unavailable`; a token
  refused twice is `provider.credential_refused`. A subscription that ends with one of the first two partway through is
  the same failure, as worth opening again.
- **Left out, and said:** an operation marked `Destructive`, since a person approves each call of it, and one whose input is
  a single value rather than a record. `--access WORD` and `--operation NAME` take less; both are kept in
  `Billing.connection.json`, so a rerun asks the same.
- **A value's mark** is carried: what the platform's contract marks `[Secret]` or `[Personal]` is marked in the client, where
  its catalog says so (a platform on an earlier Levee's says nothing).
- **A value object's pattern** is written on its type and not held: `new KernelCurrency("dollars")` is made, and the
  platform refuses it (`input.invalid`). Held here, one the platform has since widened would be refused by a client that's
  behind, in a request or in an answer.
- **A type's name** is its own published name less the platform's namespace (`Invoices.State` is `InvoicesState`), so what
  the platform adds later renames nothing the app calls.

**In Development** it sends nothing unless `Billing.cs` says otherwise. A stand-in of it, declared beside it once
`Dev = DevUses.Off` is gone or as a scenario a run chooses, answers the operations it writes, each member typed by the
operation's contract and handed its input, read from where it travels; a call to any other is refused, naming it:

<!-- snippet: platform-standin -->
```csharp
// Billing answered in Development as its contract has it, chosen for a run with no code changed:
// dotnet levee dev --scenario billing=demo. An operation not written here answers nothing, and a call to it is refused.
[StandIn(typeof(BillingApi), Scenario = "demo")]
internal sealed class BillingDemo : IBillingApiStandIn
{
    public StandInAnswer<InvoicesInvoiceView>? InvoicesRaise(InvoicesRaise input, StandInRequest request) => input.Customer switch
    {
        "nobody" => Vendor.Refuses(Error.NotFound(BillingErrors.CustomerUnknown, "No such customer.")),
        _ => new InvoicesInvoiceView(input.Id, input.Customer, input.Amount, input.Currency, InvoicesState.Paid, new InvoicesCard("4242")),
    };

    // A list is answered as its contract's interface, which no conversion takes.
    public StandInAnswer<IReadOnlyList<InvoicesInvoiceView>>? InvoicesList(InvoicesList input, StandInRequest request) =>
        StandInAnswer<IReadOnlyList<InvoicesInvoiceView>>.Success([]);

    // A subscription's items, then its end; or .ThenFails(error) to end as the platform would with a failure.
    public StandInItems<SupportMessageView>? SupportWatch(SupportWatch input, StandInRequest request) =>
        StandInItems<SupportMessageView>.Of(new SupportMessageView(Guid.NewGuid(), "support", $"Hello, {input.Customer}.", DateTimeOffset.UnixEpoch));
}
```
<!-- end-snippet -->

A member answers a value of its result, the platform's refusal as it would say it (`Vendor.Refuses(error)`), or `null`,
nothing. A null the contract takes is `StandInAnswer<InvoicesInvoiceView?>.Success(null)`, a list or a map is `Success` of
its interface, and `Unit.Value` is written as the platform writes it. A choice's case is written as the choice, so it's
read back as the case it was. A subscription answers its items, `StandInItems<T>.Of(...)`, then its end, or
`.ThenFails(error)` for the failure it would end with, or `Vendor.Refuses(error)`, refused before it opens. An action of
the app's own on the client is answered as any vendor's is, typed by Levee's read where it has one, else in the wire's form. An answer in another shape than its member, written
against an earlier Levee or before a rerun of `connect` changed a type, fails the build
([LEVEE213](rules.md#levee213-a-stand-in-answers-as-its-interface-asks)).

A platform whose Levee doesn't serve `/ops/catalog` yet is connected from its committed file, which says nothing of what the
client was granted, so say it: `--catalog <its catalog.json> --access invoices --access support`. Giving `--url` again
without `--catalog` asks the platform from then on. Keep that file in the repository: `--check` reads it in CI too, and
`connect` says so where it's outside.

**Held:** the client is a provider's, with all of the above: its writes leave only from an External operation's handler,
keyed ([run-time checks](reference/run-time-checks.md#vendor-calls)); each answer is read as its contract has it, nulls
included, a member added there passed over; both addresses are https; the credentials come from the environment and no
command prints them, the token or a body; nothing is written where nothing was granted. **You decide:** the port and the
mapping, which operations to take, `--sandbox` or `Dev` in `Billing.cs`, and when to take what changed.

## An email's templates

A mail port takes what an email says (who's invited, to what, until when), never its markup: Application decides that, and
the vendor's adapter turns it into HTML. Levee renders no email. `generate emails` sets up
[Mailboat](https://github.com/rkingon/mailboat), which writes them as Razor components and inlines what mail clients
need, as packages and files of the app's own:

```sh
dotnet levee generate emails                            # written, or with the app: dotnet levee new <Name> --emails
dotnet mailboat dev --project src/Acme.Billing.Emails   # each email's samples in a browser, light and dark
MAILBOAT_ACCEPT=1 dotnet test tests/Acme.Billing.UnitTests   # a changed email accepted, once looked at
```

- **`src/<App>.Emails`**, a Razor library of the Infrastructure role: a layout, `emails.css`, and a first email, the
  sign-in code where a Host serves sign-in ([From the scaffold](sign-in.md#from-the-scaffold)), a welcome otherwise. A
  template is an `EmailTemplate<TTemplate, TModel>`: its `Subject`, its markup, and `Samples()` of what it's sent with.
- **Its renderer**, `AddMailboat()`, in an `[AdapterSetup]` of the Adapter project, so an adapter there takes
  `IEmailRenderer`: `RenderAsync(SignInCode.For(new(code)), cancellationToken: ct)` answers the `Subject`, `Html` and
  `Text` it hands its vendor.
- **`Emails/EmailTests`** in the UnitTest project, a test per sample, held to the HTML and text it was accepted as.
- **The pins:** `Mailboat`, `Mailboat.Testing` and the `mailboat.cli` tool. They move on their own, not with Levee's; a
  move that changes what an email renders to fails its test until it's accepted again.

The mail port and the vendor's adapter aren't written here: the port is the app's, and `generate adapter` scaffolds the
vendor ([Scaffolding an adapter](#scaffolding-an-adapter)). Anything already where a file goes, or Mailboat pinned at
another version, is refused before anything is written.

**Held:** each email's samples to their accepted snapshots by the unit test written with them, and a template to what mail
clients take by Mailboat's own rules. **You decide:** every email, its look and its words, and whether to use Mailboat at
all: Levee holds nothing about an email's HTML ([its decision](decisions/emails-scaffolded-on-mailboat.md)).

## What holds it

- **What it uses in development:** a provider declares a stand-in or `Dev = DevUses.<Way>`
  ([LEVEE205](rules.md#levee205-a-provider-declares-what-it-uses-in-dev)), drops only where every action answers nothing
  ([LEVEE206](rules.md#levee206-drop-is-for-a-provider-that-answers-nothing)) and reaches the real vendor only saying why
  ([LEVEE207](rules.md#levee207-development-reaching-the-real-vendor-says-why)); a missing stand-in, an unknown scenario, a
  grant's provider answered in-process, or a run's choices outside Development stop the start
  ([startup checks](reference/startup-checks.md#vendor-calls)).
- **The build:** only the Adapter, Infrastructure and composing roles, and tests, reference `Levee.Http`
  ([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)); in an Adapter or Infrastructure project nothing else
  sends HTTP, the transport a typed client hands its vendor's SDK is handed straight to it, a send is made only from an action, its body is a vendor's record (a form's, each member one value), and a keyed send's key is in the language above, reading its send id, in one place
  ([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)); a send id is passed on as handed, from
  the operation's input to the key ([LEVEE130](rules.md#levee130-a-send-id-is-made-where-the-send-is-decided)); an External operation declares
  `Idempotency.Idempotent` ([LEVEE105](rules.md#levee105-operations-with-effects-declare-their-idempotency)); an adapter's
  setup is called only by its project's registration
  ([LEVEE118](rules.md#levee118-an-adapters-setup-is-its-registrations-to-call)).
- **Registration:** a typed client that names no provider, two actions on one method or one name, a key's place on an
  action that isn't keyed, a key in more than one place or in a header the trace is written into ([startup checks](reference/startup-checks.md#vendor-calls)), a client registered twice, two
  of one provider name (a token endpoint's, `<provider>_client_credentials`, among them), its client credentials
  registered twice, or options out of bounds stop the app as it composes.
- **The start:** a provider's client credentials whose settings don't make one, whose token endpoint isn't https, or
  whose provider's registration makes no https base address ([startup checks](reference/startup-checks.md#vendor-calls)).
- **The send:** an action that acts, sent from anything but an External operation's handler; a keyed one without its key,
  or another with one, its key set by hand or a body that doesn't carry it, a per-call credential a handler rewrote (any
  of its headers), one named twice or in the action's key or send id header, a path credential with no segment named for it or a segment
  with no path credential, an exchange that answers no credential, an `Acts.Once` action sent without its read or another with one, an
  action that acts sent from a marker's read ([run-time checks](reference/run-time-checks.md#vendor-calls));
  a form whose member isn't one value; a request off its provider's origin; an SDK's request outside its client's actions, a
  second in one call, a keyed one without the action's key, or one done once; a handler that moves it or changes its key, or the body its key is in; a billed one whose record can't commit;
  an attempt a handler hands to the wire twice where it may not be sent again;
  a primary `HttpClientHandler`; a `Host` naming another site; with client credentials, a credential of the action's own,
  the provider's client or its token endpoint's moved off its registered origin, a handler that changes the token; a
  tenant's credential under a read kept for every tenant. Each is thrown, or answered, before anything leaves.
- **Kept answers:** only a read keeps ([LEVEE290](rules.md#levee290-a-kept-answer-is-a-reads)), for the time its own
  static read says ([LEVEE291](rules.md#levee291-a-kept-answers-time-is-its-replys)), its request carrying no secret but its
  credential ([LEVEE292](rules.md#levee292-a-kept-request-carries-no-secret)); a credential Levee can't name an account by
  refused under it, a handler of the app's in a kept provider's client refused as it's built, and no key ring or no tokens
  stop the start ([above](#a-vendors-answer-kept)).
- **Usage:** a meter is declared on the adapter that reports it ([LEVEE145](rules.md#levee145-a-meter-is-declared-by-the-adapter-that-reports-it));
  a report outside any call, undeclared or negative is refused, and a recorded meter with no store or writer stops the start
  ([above](#usage-an-adapter-meters)).
- **The database:** a billed send's record is added to, and its outcome set once, only through Levee's writers; so is a
  once marker, claimed, handed over and ended under its claim; the runtime role reads both, held to its scope
  ([Postgres](postgres.md#the-runtime-role)).

LEVEE023's predicate for a body is compiled into both the analyzer and the client, so its refusal is the rule's message
rather than a startup check.

## Your choice

The vendor's contract is the typed client's: its records, its actions and their kinds, `Naming`, `KeyHeader`,
`KeyQuery` or `KeyMember`, `Billed` and `SendIdHeader`, `Keeps` with each answer's `KeepFor`, `KeepsAcrossScopes` and `KeepsVersion`. An adapter's meters are its own: their names, units, which are `Recorded`,
and what it counts. The deployment's are `ProviderOptions` (timeouts, retries, `RetryDelay`, `MaxAnswerBytes`, `StreamIdleTimeout`, `MaxStreamBytes`), the base address, the authentication
handler or client credentials (from a settings record, and `ClientCredentialsOptions`: the scope, how the client
authenticates, the skew) or the app's own exchange per connection (`ProviderCredentialExchange`), and which adapter serves the port (its setting). How the calls are sent again, failed and
logged, and how a client-credentials token is had, kept and had again, is Levee's.

## Not here

- [A record that outlives its operation's rollback](decisions/vendor-call-record-as-internal-operation.md): an
  internal operation of its own, sent from Composition ([Operations](operations.md#a-record-that-outlives-its-operations-rollback));
  a billed send's is Levee's ([above](#a-send-the-vendor-bills-for)).
- [A secret handed to a vendor before the operation commits](decisions/secret-handover-as-a-job.md): a job, which commits
  with the operation.
- [An OAuth token refreshed and sent again as one billed send](decisions/oauth-refresh-is-two-sends.md): two sends, each
  recorded, both Levee's for client credentials ([above](#oauth-20-client-credentials)).
- [An adapter chosen per call by mode and connection](decisions/adapter-chosen-per-call.md): a router of the app's over
  `IAdapters<TPort>`.
- [`Naming` for a vendor whose members are PascalCase](decisions/a-providers-members-in-pascalcase.md): `[JsonPropertyName]`
  on each member a record sends.
- [A kept answer sent with an OAuth grant](decisions/a-vendors-answer-kept-under-an-oauth-grant.md): held; send it with
  the provider's own credential or one sealed on the connection, or keep it in the app.
- [A kept answer from a tenant's endpoint](decisions/a-vendors-answer-kept-from-a-tenants-endpoint.md): held.
- [A kept answer sent from a long step](decisions/a-vendors-answer-kept-from-a-long-step.md): held; it's sent each time,
  logged.
- [`generate adapter` for a port that both sends and reads, or takes a sealed credential](decisions/generate-adapter-acts-per-method-and-a-sealed-port.md):
  held; generate it for a port of one kind, or write the adapter by hand.
