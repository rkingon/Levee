# Vendor calls

`Levee.Http` is how an adapter calls a vendor over HTTP: a typed client per provider, built from .NET's own pieces
(`IHttpClientFactory`, `Microsoft.Extensions.Http.Resilience`, System.Text.Json), with what .NET doesn't hold added on top:
every action declaring what it does at the vendor, each kind harmless to send again, so the retries are Levee's; the
vendor's failures as Levee's; and an event per attempt linked to the operation it's made in. It's referenced by Adapter
and Infrastructure projects (LEVEE002), and nothing else in them sends HTTP (LEVEE023).

The shape has three parts, and the port never learns HTTP exists:

```csharp
// Application: what's needed
[Port(SelectedBy = "Sample:Translations", Default = "none")]
public interface ITranslations { Task<Result<NoteText>> TranslateAsync(NoteText text, Language language, CancellationToken ct); }

// Adapter: the vendor's API as the vendor writes it, each action declared once
[Provider("lingo", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class LingoApi(ProviderClient<LingoApi> lingo)
{
    [ProviderAction("translate", Acts.Reads)]
    public Task<Result<LingoTranslation>> TranslateAsync(LingoTranslate request, CancellationToken ct) =>
        lingo.SendAsync<LingoTranslation>(ProviderRequest.Post("v1/translations", request), ct);
}

internal sealed record LingoTranslate(string Text, string TargetLang);
internal sealed record LingoTranslation(string TranslatedText, string DetectedSourceLang);

// Adapter: the anti-corruption layer, the app's value in and the vendor's record mapped back into the app's own type
[Adapter("lingo")]
internal sealed class LingoTranslations(LingoApi lingo) : ITranslations
{
    public async Task<Result<NoteText>> TranslateAsync(NoteText text, Language language, CancellationToken ct) =>
        (await lingo.TranslateAsync(new LingoTranslate(text.Value, language.Code), ct))
            .Bind(t => NoteText.From(t.TranslatedText) is { IsSuccess: true } translated
                ? translated
                : Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, "Lingo answered an empty translation."));
}

// Adapter: its setup, which the project's generated registration calls wherever the app composes (LEVEE118)
[AdapterSetup]
internal static void AddLingo(IServiceCollection services, IConfiguration configuration) =>
    services.AddLeveeProvider<LingoApi>(http => http.BaseAddress = new Uri(configuration["Lingo:Url"]!),
            options => configuration.GetSection("Lingo:Calls").Bind(options))
        .AddHttpMessageHandler(() => new LingoKey(configuration["Lingo:Key"]!));
```

`tests/Sample` holds this whole, with its tests.

A typed client several adapters share (one vendor's transport behind two ports) lives in an Infrastructure project, and
`[AdapterSetup]` is an Adapter project's alone: the shared client's registration is a public `IServiceCollection`
extension of the Infrastructure project's (`services.AddAcmeTransport(configuration)`), called from Composition, or from
the Host when it composes itself. Neither LEVEE013 nor LEVEE015 holds an Infrastructure project's code, so that call is
the Host's to make; the adapters over the client take it in their constructors, as an adapter takes its own.

## Scaffolding an adapter

`dotnet levee generate adapter` writes that shape for a port and a vendor, from the port's own signatures:

```sh
dotnet levee generate adapter AcmePrices --port IHomePrices --transport http --acts reads           # the diff it would write
dotnet levee generate adapter AcmePrices --port IHomePrices --transport http --acts reads --write   # written
```

It builds the Application project and reads the port from its build. In the Adapter project it writes `AcmePrices.cs`:
the typed client (`AcmePricesApi`, an action per port method, each answered by a record of the vendor's), the adapter
(`AcmePricesHomePrices`, named `[Adapter("acme_prices")]` when a setting or a set chooses among adapters) implementing
each method with its real signature, and its setup (`[AdapterSetup] AddAcmePrices`, taking `IConfiguration?` so a root
that passes none composes, and reading the rest as the adapter is resolved: the base address from
`AcmePrices:Url`, a bearer key from `AcmePrices:Key`, timeouts and retries from `AcmePrices:Calls`), which the project's
generated registration calls wherever the app composes, so no Host or Composition is edited to register it. In the Test
project it writes `AcmePricesTests.cs`: the port composed as the app composes it, over a fake of the vendor's wire, as
[Testing an adapter](#testing-an-adapter) has it. Then it adds `Levee.Http` to the Adapter project (at Levee's own
version), the Adapter project to the Test project and to the composition root if it's the one root and doesn't reference
it, and the port's setting naming the adapter to the Host's `appsettings.json` when nothing of the setting is there and
the port has no default, since the Host won't start without it. Anything of the setting there, as configuration reads
keys (a value, a section, a key written flat with colons, in any case), or a file written another way than .NET writes
JSON (comments, its own layout, an encoding but UTF-8), is the deployment's: it's left as it is, and the step is
listed. Which adapters serve the port, and whether a file of the vendor's name is its own, are read from the Adapter
projects' builds, by the port's full name and the interfaces each type implements, never from how a source spells them.

Each adapter method answers `not_implemented` from what the vendor answered until its mapping is written, and each test
holds the port's answer to a value it leaves unwritten (`Unwritten<HomePrice>(...)`, which throws), so what's written
builds (warnings as errors, Levee's rules) and each test is red until the value the vendor's answer means is written and
the adapter maps the answer to it, not merely to something. The test is xUnit v3's: a Test project on another framework
is named before anything is written. What's left needs the vendor's documentation or the product, and the command
lists it: each action's request (its method, path and query) and
its answer's members, the mapping into the app's types, how the vendor authenticates if not by a bearer key, the
deployment's settings, whether the vendor bills each call (`--billed` declares it), and the arguments, answer and value
each test holds.

It prints the diff and writes nothing until `--write`. It never overwrites: a file it would create that's there is kept,
whatever it holds, what it adds to a project or `appsettings.json` it doesn't add twice, so a rerun writes only what's
missing, and an edited file keeps its line breaks and byte-order mark. A file that changed after it was read is written
over by nothing. A file of the vendor's name that's there is held to being the vendor's adapter of the port: one of
another port's is refused, since a vendor's client is written once. A destination it can't choose (two Adapter
projects, two Test projects, a port two namespaces name) is named before anything is written, with what chooses it
(`--project`, `--tests`, by its path or a name only it has, the port's full name). A port it can't scaffold buildable is
refused first: two methods naming one action (`Lookup`, `LookupAsync`), a set with an unnamed adapter (LEVEE108), a
generic port.

`--acts reads` is asked for because what an action does at the vendor is the one thing the port can't tell, and a read
is the one kind it scaffolds: an action that changes the vendor's state is sent only from an External operation's
handler, and a test of the adapter alone runs in none, so one is declared by hand
([Every action is sent again](#every-action-is-sent-again)). A port it scaffolds answers `Task<Result<T>>` or
`ValueTask<Result<T>>` from each method, so a vendor's failure reaches the handler as an `Error`.

## The typed client

A class marked `[Provider("name")]` that takes `ProviderClient<itself>`: the vendor's contract, as the vendor writes it.
The name is what its calls are logged and traced under. `Naming` is the vendor's naming of members on the wire
(`SnakeCaseLower`, say), where a record's `[JsonPropertyName]` doesn't say; camelCase when it's unset.

Each of the vendor's actions is a method marked `[ProviderAction("name", Acts.Reads)]`, `Acts.Idempotently` or
`Acts.ByKey` that sends through `ProviderClient<T>.SendAsync`. An `Acts.ByKey` action's key names one send the app
decides on: give each intended send its own stable key, made of what durably names it (the subscription and its billing
period, the id of the event that calls for a message) and carried in the input of the job that sends, so every rerun of
one send repeats it and the next send gets its own; the entity's id alone only for an action meant once per entity,
ever ([what a key names](#what-a-key-names)).

The method is the action: the compiler names it to `SendAsync` (`[CallerMemberName]`), so the declaration reaches the
send without the call restating it. A send from anywhere else, or one that names its action by hand, fails the build
(LEVEE023), and fails at run time if it gets past it.

## Every action is sent again

An action is sent again, whatever it is: by Levee's own retries after a transient failure, by a job's retry, by a
process's next run, by a run after a crash or a shutdown, and by a parent operation's job whose run is retried. Each of
them runs at least once, and nothing in the platform can tell whether the vendor acted on a send whose answer never
came. So an action declares what it does at the vendor, as one of three kinds, each harmless to send again, and there's
no fourth to hold to one send:

- **`Acts.Reads`**: changes nothing at the vendor (a lookup, a quote, a translation). Sent again, it reads again.
- **`Acts.Idempotently`**: changes the vendor's state to the same state however often it's sent (an upsert by the
  caller's own id, a delete by id).
- **`Acts.ByKey`**: changes the vendor's state, held by the vendor to the idempotency key it carries, so every send of
  it is one act there (a charge, a message). The action takes the key as an argument and sends what
  `.WithIdempotencyKey(key)` returns, in the IETF's `Idempotency-Key` header, or the one it names
  (`KeyHeader = "X-Request-Key"`). Each intended send gets its own stable key, taken from what the operation was asked
  (a send id its input carries), so every run sends the same one and the next send its own; the entity's id alone only
  for an action meant once per entity, ever ([what a key names](#what-a-key-names)). One made where it's sent
  (`Guid.NewGuid()`, a random number) is a new act each run.

```csharp
[ProviderAction("charge", Acts.ByKey)]
public Task<Result<AcmeCharge>> ChargeAsync(AcmeChargeRequest charge, string sendId, CancellationToken ct) =>
    acme.SendAsync<AcmeCharge>(ProviderRequest.Post("charges", charge).WithIdempotencyKey(sendId), ct);
```

A keyed send is written one way, and the build holds it to that shape rather than following values (LEVEE023): the
request is built in the send, `.WithIdempotencyKey(...)` on it, and the key is a tree of `+` and interpolation (holes
aligned by a constant, never formatted) over constants and stored values of the action's own parameters. A stored value
is a parameter taken by value and never written in the action, read through members that keep what they were made with
(a record's positional members, `readonly` fields, get-only or `init` auto-properties, never a computed getter, an
override or a settable member), of types nothing can change once made. Each part is text the culture can't change: a
string, a `Guid`, a `bool`, a `char` or an unsigned integer. Take anything else (a signed id, an amount, a date, an enum)
as a string the caller made, since a key written one way on one worker and another on the next is a new act at the
vendor. LEVEE023's section of [rules.md](rules.md) has the whole language and what it refuses, so there's no way of
writing a key that may change the rule doesn't see. What the caller passes
those parameters is the caller's: take it from what the operation was asked. The client holds the rest before anything
is sent: a keyed action without a key, any other with one, or a key header set by `.WithHeader` is a bug. And at the last handler
before the wire, on every attempt, the key is held to the one value it was taken with: a handler that rewrites, adds to
or drops it is a bug, thrown before it's sent, since each attempt it changed would be a new act at the vendor. A vendor
that offers no key for an action that acts can't be called through `Levee.Http` as one: what it does would happen twice,
and the platform can't prevent it (see [the open decisions](https://rkingon.github.io/Levee/decisions/#open)).

### What a key names

A key is one act at the vendor, so it names each distinct send the app means: every send of one act carries the same
key, and no two acts share one. A key of too little makes two sends one: a subscription's monthly charge keyed by the
subscription alone goes through in its first billing period and never again, since the vendor answers the second
period's charge as the first's. A key of too much (a time, an attempt's count) makes each run of one send a new act.

So give each intended send its own stable key: a send id made of what durably names the send (the subscription and
its billing period, the id of the event that calls for a message), kept where every run of the send reads it, in the
input of the job that sends, or on the aggregate when the send is recorded there. Made of what names the send, it's the
same however often the send is run: a job's retry, a run after a crash, and the operation that decided it run again,
as a process's step is when its run dies after the step committed but before it was recorded (the step's operation is
sent again with no idempotency key, so its handler runs again; see [the open decisions](https://rkingon.github.io/Levee/decisions/#open)). The next send
the operation decides on gets its own:

```csharp
// The operation that decides to charge copies what the charge is into the job's input: its send id names the
// subscription and the period it's for, so the operation run again makes the same one.
var queued = await jobs.EnqueueAsync(new ChargeSubscription(subscription.Id, period.Amount, SendId: $"{subscription.Id}:{period.Id}"), null, ct);

// The job's operation hands the send id to the adapter, which keys on it.
[ProviderAction("charges.create", Acts.ByKey)]
public Task<Result<AcmeCharge>> ChargeAsync(AcmeChargeRequest charge, string sendId, CancellationToken ct) =>
    acme.SendAsync<AcmeCharge>(ProviderRequest.Post("charges", charge).WithIdempotencyKey(sendId), ct);
```

`context.NewId()` is a send id only in an operation that runs once, held by its caller's idempotency key: a client's
retry under a live key gets the committed answer back, and a run rolled back took its job with it. Anywhere it runs
again, it makes another. The entity's id alone is the key only for an action meant once per entity, ever. A version the caller read (an
`IVersionedOperation`'s `ExpectedVersion`) is one only if no edit decides two sends: it's the version before the edit,
which two sends from one edit share, and Postgres's `xmin` wraps.

### A send the vendor bills for

A vendor that charges for each send it receives (a price lookup billed per call) isn't harmless to send again: the
answer comes back the same, but each send is a charge. Declare the action by what it does, and `Billed = true`:

```csharp
[ProviderAction("price", Acts.Reads, Billed = true)]
public Task<Result<AcmePrice>> PriceAsync(string sku, CancellationToken ct) =>
    acme.SendAsync<AcmePrice>(ProviderRequest.Get($"prices/{Uri.EscapeDataString(sku)}"), ct);
```

Levee's retries are the one repeat the app can't see, so a billed action is sent again within its call only after an
attempt that failed before the wire (a handler of the provider's, its authentication). An attempt handed to the wire
may have reached the vendor whatever it ended in (a 5xx, a timeout, a connection's failure, which may follow a send
.NET's own handler made on a pooled connection that closed under it), so its failure is answered as it is otherwise,
transient, and its caller decides: a client's retry, a job's, a process's next run is a run of the operation's handler, which records
the lookup as it records every one. `Retries` stays the deployment's, and isn't how a billed read is held: it would
hold every action of the provider, and an operator who raises it bills twice again.

A billed read is still `Acts.Reads`, sent from wherever a read is: what it changes at the vendor is the bill, and the
app keeps its own record of that. `Billed` says what a send costs, apart from what it does, so it goes on any kind: a
keyed charge whose every request the vendor bills is `Acts.ByKey` with `Billed = true`.

What changes the vendor's state, `Acts.Idempotently` or `Acts.ByKey`, is sent only from the handler of an operation that
declares it acts outside the platform (`Effects = Effects.Write | Effects.External`): the catalog is what an operation is
known by, and one that charges, messages or deletes says so there, however harmless its repeat. Such an operation
declares `Idempotency.Idempotent`, since a repeat of it is harmless, and then a client, a job and a process's next run
try it again after a failure ([jobs.md](jobs.md)). Sent from anywhere else (a read's handler, a write that doesn't say
it's external, an admission or an access policy, which run as no operation, or outside any operation) it's a bug,
thrown before anything is sent. `Acts.Reads` is sent from anywhere an operation's code runs.

### Coming from SafeToRepeat or Repeats

Builds of `Levee.Http` from before alpha.4 shipped declared `SafeToRepeat = true/false`, then `Repeats.Safely` or `Repeats.ByKey`. Neither compiles now;
declare each action by what it does at the vendor:

- a lookup, a quote, anything that changes nothing there: `Acts.Reads`;
- an upsert by your own id, a delete by id, anything that lands the same state however often it's sent:
  `Acts.Idempotently`, sent from an External operation;
- anything the vendor holds to an idempotency key: `Acts.ByKey`, keyed by a send id the operation's input carries, each
  intended send its own stable key (the entity's id alone only for an action meant once per entity, ever);
- an old `SafeToRepeat = false` has no automatic replacement: find the vendor's idempotency key for it and declare it
  `Acts.ByKey`, or, if it has none, it can't be called through `Levee.Http` yet.

`ProviderRequest` is what an action sends: `Get`, `Post`, `Put`, `Patch`, `Delete`, with a path under the base address
(never an absolute one), `.WithQuery` (escaped), `.WithHeader`, `.WithIdempotencyKey`, and a body that's one of the
vendor's records. A request is sent only to its provider's origin, held on the address as it resolves, not the path as
written: a path that leads elsewhere (`" //host"`, which resolves to another host) is a bug of the action, thrown before
anything is sent. Escape what's put into a path (`Uri.EscapeDataString`).

## Reading the answer

`SendAsync<TResponse>(request, ct)` reads a 2xx's body as `TResponse`, and anything else is unexpected. An action whose
vendor answers more than one way reads its answer itself:

```csharp
[ProviderAction("find", Acts.Reads)]
public Task<Result<AcmePart?>> FindAsync(string number, CancellationToken ct) =>
    acme.SendAsync(ProviderRequest.Get($"parts/{Uri.EscapeDataString(number)}"), reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<AcmePart>().Map<AcmePart?>(p => p),
        HttpStatusCode.NotFound => Result<AcmePart?>.Success(null),
        HttpStatusCode.UnprocessableEntity => reply.Read<AcmeRefusal>().Bind<AcmePart?>(r => r.Code == "discontinued"
            ? Error.Validation("part.discontinued", "That part isn't made any more.")
            : reply.Unexpected($"a refusal Acme doesn't document, {r.Code}")),
        _ => reply.Unexpected(),
    }, ct);
```

The read is handed whatever Levee doesn't answer itself (below). `reply.Read<T>()` reads the body into one of the
vendor's records, `reply.Header(name)` a header (a `Location`), and `reply.Unexpected(why)` names an answer the action
doesn't read. A body, sent or read, is a record class of the vendor's that the wire writes as an object, or `Unit`
for nothing: never text, a `JsonElement`, a collection, a record that's enumerable (written as an array) or names its
own `[JsonConverter]`, a class with settable members or a record struct, none of which holds the vendor to members of
its own. One predicate decides, compiled into both LEVEE023, at the build, and the client, before it sends, each
handing it the same facts of the type.

A record is its schema. The vendor's wire is as strict as the contract's where strictness makes it so: a required member
missing (a positional parameter, or `required`), a null where the record has none, a member sent twice, a number as a
string, an enum by number, or what isn't JSON is `provider.unexpected_response`. A member the record doesn't name is
skipped: vendors add fields without notice, and a field renamed is still a required one missing.

The adapter's `Bind` step is where the vendor's record becomes the app's own type, so none of the vendor's leaves its
adapter. A value the app's type refuses (an empty translation for a note's text) is the vendor breaking its contract:
`Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, ...)`, not the domain's validation error, which would tell the
caller their input was wrong. A refusal's text for people (the vendor's message) isn't the app's to repeat: map its code.

## Failures

| What happened | Code | Kind | Transient |
|---|---|---|---|
| A 429 | `provider.rate_limited`, with the vendor's `Retry-After` | Unavailable | yes |
| A 408, a 5xx, a timeout, a vendor never reached, an exchange or an answer's body cut off, a provider's handler failing before anything left | `provider.unavailable`, with any `Retry-After` | Unavailable | yes |
| An answer the action doesn't read (a status, a body that isn't its record) | `provider.unexpected_response` | Conflict | no |

Every action is safe to send again, so every failure that sending again may help is transient: a job tries it again,
and the call's own retries do first. A body the record wouldn't read tells no one what it held: the error says only that
it wasn't read, and the log its record's name and the exception's type, never its message or path, which may quote a
value or a key. That's whatever reading it throws, of any kind (the wire's refusal, a converter's, a record's
constructor refusing a value): no body is logged, so nothing a body made an exception say is either, and none of it
reaches the dispatcher as a bug whose log would quote it. The codes are Levee's own (`LeveeErrors`), so an operation whose port a vendor serves declares none of
them, and nothing in its contract says its port is a vendor. The caller's cancellation is thrown, never answered; an
exception of anything else's (a read that throws, an auth handler's bug that isn't the transport's) is a bug, answered
`internal` by the dispatcher.

## Timeouts and retries

Levee's resilience handler is the provider's outermost: a total timeout over the whole call (30 seconds), retries (3,
from 2 seconds, doubling, with jitter), and each attempt's own timeout (10 seconds), each attempt's answer read whole
within it, so a body that stalls or breaks off is the attempt's failure. `ProviderOptions` sets them per deployment;
they're checked as the client is registered. The total timeout is the call's one deadline: the provider's
`HttpClient.Timeout` (100 seconds unless set) is off, whatever its registration sets, so it can't cut a longer call short.

Every action is retried, a keyed one with its one key on every attempt, held there by the last handler, for what may succeed if it's sent again now: a
5xx or 408 that names no wait, a transport's failure, an attempt's timeout. A billed one is retried only after an attempt
that failed before the wire (above). A rate limit, or any answer that names its
wait (`Retry-After`), isn't waited for inside the call: it's answered with the wait, so its caller (a job) comes back
then (see [jobs.md](jobs.md)).

No redirect is followed: .NET's own primary handler, however it's configured, has redirects off for a provider, since one
followed carries the body and every header but `Authorization` (a vendor's API key) wherever the vendor pointed. A
redirect is an answer its action doesn't read. A rate limit's or a 5xx's body is never read, so one that stalls or breaks
off doesn't cost the wait its headers name.

The provider's retries are Levee's: any other resilience handler is taken out of its pipeline (one added to the builder,
or every client's from `ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler())`, as Aspire's service
defaults add), since it would wait out a vendor's `Retry-After` inside the call and spend the call's total timeout on
retries of its own. The app's own handlers (its authentication) run inside it, so for every attempt, each a message of
its own copied from what the client prepared (its key among its headers), so what one attempt's handlers add (an API key
header) doesn't carry into the next. A retry policy Levee doesn't know, between its handlers (a Polly handler added to
every client), sends the same message again, key and all: one act at the vendor. The last handler before the wire holds
where a request goes and the key it carries: a handler that points it away from its provider's origin, or changes its
key, is a bug, thrown before it's sent.

## Authentication

Configured once, where the client's registered: the base address in `AddLeveeProvider`'s `configure` (ending in `/`, so
an action's path goes under it), and authentication as a `DelegatingHandler` added to what it returns
(`.AddHttpMessageHandler<T>()`). A handler that needs a token from another endpoint gets it through that endpoint's own
typed provider client; an `HttpClient` of its own is refused.

## Logs and events

`IHttpClientFactory`'s own request logs are off for a provider, since they'd write each address whole, and an address
holds what was put into it. Levee logs instead, under `Levee.Http`, the shape of each exchange and never a body:

- each attempt, at Information: its provider, action, attempt, status and the length of what was read (or how it
  failed) and time, its call's id and the operation it's made in. An attempt is told around every handler of the
  provider's, so one its authentication fails before anything leaves is an attempt too;
- a call that failed, with its code, never its message, which an action may make of what the vendor said (a refusal's
  text, a name in it): at Warning when the code is Levee's own (the vendor failing), at Information when it's the
  action's (a refusal the vendor documents);
- a body its record wouldn't read, at Warning: the record's name and the exception's type.

No body is logged, sent or read, at any level: a log has no way to hide what a body holds that its record's marks don't
model, so it holds none of it. To see what a vendor was sent, read the vendor's own request log, by the call's id or the
key. What a call tells can't change how it ended: a log sink that throws loses the line, and a span listener that throws
as a call's span starts or stops is logged, never the vendor's answer, since the span is started and stopped as the
dispatcher's are. A call that ends in a bug (an action's read that throws) ends its span as one, as the dispatcher's does.

Each call is a span of the `Levee` activity source ([telemetry.md](telemetry.md)): `lingo translate`, a client span,
under the operation's, tagged with `levee.provider`, `levee.provider.action`, `levee.provider.call`, `levee.operation`
and `levee.provider.attempts`, and a failure's `levee.error.kind` and `levee.error.code` as the dispatcher's spans have
them. A vendor's failure is no bug, so its status stays unset. Each attempt is an event on it
(`levee.provider.attempt`: its number, status or `error.type`, `http.response.body.size`, and time). The operation is
the one whose handler is running, which Levee carries to the provider's handlers itself: an app's code reads its
operation only from the context it's handed.

## Testing an adapter

The vendor's wire is the one thing faked: compose as the app does, and give every client a fake primary handler.

```csharp
var services = new ServiceCollection().AddLogging().AddLeveeOperations(configuration);
services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => fakeLingo));
```

Everything above it (the typed client, its retries, its reading, the adapter's mapping) is what runs in production. Set
`RetryDelay` to zero in the test's configuration, and the retries don't wait.

## Where it stops

A vendor's SDK that builds its own transport isn't seen, and has none of this; one that asks to be handed an
`HttpClient` is refused, since the client would be one of the adapter's own. A vendor that takes its key in the body,
not a header, can't be keyed by Levee yet, nor one that offers no key for an action that acts (see
[the open decisions](https://rkingon.github.io/Levee/decisions/#open)).

<!-- guide: pending -->
