# Provider calls

`Levee.Http` is how an adapter calls a vendor over HTTP: a typed client per provider, built from .NET's own pieces
(`IHttpClientFactory`, `Microsoft.Extensions.Http.Resilience`, System.Text.Json), with what .NET doesn't hold added on top:
retries only for actions declared safe to repeat, the vendor's failures as Levee's, logs redacted by `[Secret]` and
`[Personal]`, and an event per attempt linked to the operation it's made in. It's referenced by Adapter and
Infrastructure projects (LEVEE002), and nothing else in them sends HTTP (LEVEE023).

The shape has three parts, and the port never learns HTTP exists:

```csharp
// Application: what's needed
[Port(SelectedBy = "Sample:Translations", Default = "none")]
public interface ITranslations { Task<Result<NoteText>> TranslateAsync(string text, Language language, CancellationToken ct); }

// Adapter: the vendor's API as the vendor writes it, each action declared once
[Provider("lingo", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class LingoApi(ProviderClient<LingoApi> lingo)
{
    [ProviderAction("translate", SafeToRepeat = true)]
    public Task<Result<LingoTranslation>> TranslateAsync(LingoTranslate request, CancellationToken ct) =>
        lingo.SendAsync<LingoTranslation>(ProviderRequest.Post("v1/translations", request), ct);
}

internal sealed record LingoTranslate([property: Personal] string Text, string TargetLang);
internal sealed record LingoTranslation([property: Personal] string TranslatedText, string DetectedSourceLang);

// Adapter: the anti-corruption layer, the vendor's record mapped into the app's own type
[Adapter("lingo")]
internal sealed class LingoTranslations(LingoApi lingo) : ITranslations
{
    public async Task<Result<NoteText>> TranslateAsync(string text, Language language, CancellationToken ct) =>
        (await lingo.TranslateAsync(new LingoTranslate(text, language.Code), ct))
            .Bind(t => NoteText.From(t.TranslatedText) is { IsSuccess: true } translated
                ? translated
                : Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, "Lingo answered an empty translation."));
}

// Adapter: its registration, which Composition calls (LEVEE015)
public static IServiceCollection AddLingo(this IServiceCollection services, IConfiguration configuration)
{
    services.AddLeveeProvider<LingoApi>(http => http.BaseAddress = new Uri(configuration["Lingo:Url"]!),
            options => configuration.GetSection("Lingo:Calls").Bind(options))
        .AddHttpMessageHandler(() => new LingoKey(configuration["Lingo:Key"]!));
    return services;
}
```

`tests/Sample` holds this whole, with its test.

## The typed client

A class marked `[Provider("name")]` that takes `ProviderClient<itself>`: the vendor's contract, as the vendor writes it.
The name is what its calls are logged and traced under. `Naming` is the vendor's naming of members on the wire
(`SnakeCaseLower`, say), where a record's `[JsonPropertyName]` doesn't say; camelCase when it's unset.

Each of the vendor's actions is a method marked `[ProviderAction("name", SafeToRepeat = ...)]` that sends through
`ProviderClient<T>.SendAsync`. The method is the action: the compiler names it to `SendAsync` (`[CallerMemberName]`), so
the declaration reaches the retries for every request without the call restating it. A send from anywhere else, or one
that names its action by hand, fails the build (LEVEE023), and fails at run time if it gets past it.

`SafeToRepeat` is knowledge about the vendor's contract, so it's declared once, on the action: a read, an upsert by key,
or a write the vendor holds to an idempotency key the action sends (`.WithHeader("Idempotency-Key", ...)`) is safe; a
charge without one isn't. The key is the same however often the work is done again: taken from the operation's or the
job's own input (its id), never minted per send, since a job's retry or a process's replayed step sends the action again
as a new call, and only a key that stays the same makes that a repeat.

An action not safe to repeat is sent only from the handler of an operation that declares it acts outside the platform
(`Effects = Effects.Write | Effects.External`): a caller tries any other operation again on its own (a read freely, a
write by its idempotency key), and each try would send the action again, while one declared `External` is tried again,
by a client, a job or a process's next run, only when it also declares `Idempotency.Idempotent`, however it failed (a
bug in what follows the send, a transient failure of the store's). That holds a failure, not an interruption: a job or a
process stopped after the send (a shutdown, a crash) runs again, since delivery is at least once, so an action that must
never happen twice carries the vendor's idempotency key, taken from the operation's input, and is declared
`SafeToRepeat`. Sent from anywhere else (a read's handler, a write that doesn't say
it's external, an admission or an access policy, which run as no operation, or outside any operation) it's a bug,
thrown before anything is sent.

`ProviderRequest` is what an action sends: `Get`, `Post`, `Put`, `Patch`, `Delete`, with a path under the base address
(never an absolute one), `.WithQuery` (escaped) and `.WithHeader`, and a body that's one of the vendor's records. A
request is sent only to its provider's origin, held on the address as it resolves, not the path as written: a path that
leads elsewhere (`" //host"`, which resolves to another host) is a bug of the action, thrown before anything is sent.
Escape what's put into a path (`Uri.EscapeDataString`).

## Reading the answer

`SendAsync<TResponse>(request, ct)` reads a 2xx's body as `TResponse`, and anything else is unexpected. An action whose
vendor answers more than one way reads its answer itself:

```csharp
[ProviderAction("find", SafeToRepeat = true)]
public Task<Result<AcmePart?>> FindAsync(string number, CancellationToken ct) =>
    acme.SendAsync(ProviderRequest.Get($"parts/{Uri.EscapeDataString(number)}"), reply => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<AcmePart>().Map<AcmePart?>(p => p),
        HttpStatusCode.NotFound => Result<AcmePart?>.Success(null),
        HttpStatusCode.UnprocessableEntity => reply.Read<AcmeRefusal>().Bind<AcmePart?>(r => Error.Validation("part.refused", r.Message)),
        _ => reply.Unexpected(),
    }, ct);
```

The read is handed whatever Levee doesn't answer itself (below). `reply.Read<T>()` reads the body into one of the
vendor's records, `reply.Header(name)` a header (a `Location`), and `reply.Unexpected(why)` names an answer the action
doesn't read. A body, sent or read, is one of the vendor's records: never text, a `JsonElement` or a collection at its
root, which have no members to mark, and gathering nothing into `[JsonExtensionData]`, which no mark can name, so what's
logged of it is what its marks redact. LEVEE023 refuses anything else at the build, and the client before it sends.

A record is its schema. The vendor's wire is as strict as the contract's where strictness makes it so: a required member
missing (a positional parameter, or `required`), a null where the record has none, a member sent twice, a number as a
string, an enum by number, or what isn't JSON is `provider.unexpected_response`. A member the record doesn't name is
skipped: vendors add fields without notice, and a field renamed is still a required one missing.

The adapter's `Bind` step is where the vendor's record becomes the app's own type, so none of the vendor's leaves its
adapter. A value the app's type refuses (an empty translation for a note's text) is the vendor breaking its contract:
`Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, ...)`, not the domain's validation error, which would tell the
caller their input was wrong.

## Failures

| What happened | Code | Kind | Transient |
|---|---|---|---|
| A 429 | `provider.rate_limited`, with the vendor's `Retry-After` | Unavailable | yes |
| A 408 (the vendor never had the request whole) | `provider.unavailable`, with its `Retry-After` | Unavailable | yes |
| Never sent (a handler of the provider's failed, or time ran out, before an attempt left) | `provider.unavailable` | Unavailable | yes |
| Never reached (its name, the connection, TLS or a proxy's tunnel failed as the attempt left, before a byte was written) | `provider.unavailable` | Unavailable | yes |
| A 5xx (a 503 included), a timeout, an exchange or an answer's body cut off (after the vendor answered, too), a repeat a handler between sent, for an action safe to repeat | `provider.unavailable`, with any `Retry-After` | Unavailable | yes |
| The same, for an action not safe to repeat | `provider.outcome_unknown` | Conflict | no |
| An answer the action doesn't read (a status, a body that isn't its record) | `provider.unexpected_response` | Conflict | no |

A transient failure is one a job tries again, so it's transient only when repeating is safe: for an action not safe to
repeat, a failure after the request may have reached the vendor leaves whether it happened unknown, and nothing tries it
again. Whatever fails after it was sent (the handler's own bug, the store's commit), the operation that sent it declares
`External`, and a job or a client tries one again only when it also declares `Idempotency.Idempotent`. Only what proves
nothing happened is transient for every action, and the client knows how far each exchange got: a connection that fails
after the vendor answered (a `201` whose body breaks off) proves nothing. A 503 doesn't either: a vendor, or a gateway in
front of it, may answer one after the write took effect.

A body the record wouldn't read tells no one what it held: the error says only that it wasn't read, and the log the
exception's type and where it broke, with the vendor's own keys masked (`$.prices[*]`), never the exception's message,
which may quote a value. The codes are Levee's own (`LeveeErrors`), so an operation whose port a vendor serves declares none of them, and
nothing in its contract says its port is a vendor. The caller's cancellation is thrown, never answered; an exception of
anything else's (a read that throws, an auth handler's bug) is a bug, answered `internal` by the dispatcher.

## Timeouts and retries

Levee's resilience handler is the provider's outermost: a total timeout over the whole call (30 seconds), retries (3,
from 2 seconds, doubling, with jitter), and each attempt's own timeout (10 seconds), each attempt's answer read whole
within it, so a body that stalls or breaks off is the attempt's failure. `ProviderOptions` sets them per deployment;
they're checked as the client is registered.

Only an action declared safe to repeat is retried, and only for what may succeed if it's sent again now: a 5xx or 408
that names no wait, a transport's failure, an attempt's timeout. A rate limit, or any answer that names its wait
(`Retry-After`), isn't waited for inside the call: it's answered with the wait, so its caller (a job) comes back then
(see [jobs.md](jobs.md)).

No redirect is followed: .NET's own primary handler, however it's configured, has redirects off for a provider, since one
followed carries the body and every header but `Authorization` (a vendor's API key) wherever the vendor pointed. A
redirect is an answer its action doesn't read. A rate limit's or a 5xx's body is never read, so one that stalls or breaks
off doesn't cost the wait its headers name.

The provider's pipeline is Levee's: any other resilience handler is taken out of it (one added to the builder, or every
client's from `ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler())`, as Aspire's service defaults
add), since its retries wouldn't be held to what each action declares. The app's own handlers (its authentication)
run inside it, so for every attempt, each a message of its own copied from what the client prepared, so what one
attempt's handlers add (a key header) doesn't carry into the next. What goes out is held at the last handler before the
wire, whatever the handlers before it do: each attempt's message leaves once, so a retry policy Levee doesn't know (a
Polly handler added to every client) can't send an action again; its repeat is refused, logged as an error naming the
fix, and the call ends as one that may have reached the vendor. And it leaves only for its provider's origin, so a
handler that points it elsewhere is a bug, thrown before it's sent.

## Authentication

Configured once, where the client's registered: the base address in `AddLeveeProvider`'s `configure` (ending in `/`, so
an action's path goes under it), and authentication as a `DelegatingHandler` added to what it returns
(`.AddHttpMessageHandler<T>()`). A handler that needs a token from another endpoint gets it through that endpoint's own
typed provider client; an `HttpClient` of its own is refused.

## Logs and events

`IHttpClientFactory`'s own request logs are off for a provider, since they'd write each address whole, and an address
holds what was put into it. Levee logs instead, under `Levee.Http`:

- each attempt, at Information: its provider, action, attempt, status (or how it failed) and time, its call's id and the
  operation it's made in;
- a call that failed, with its code, never its message, which an action may make of what the vendor said (a refusal's
  text, a name in it): at Warning when the code is Levee's own (the vendor failing), at Information when it's the
  action's (a refusal the vendor documents);
- what a call sent and read, at Debug, redacted by `[Secret]` and `[Personal]` as the audit is, from the bytes that were
  sent and read, so no getter of a record runs again; a member the record doesn't name isn't logged, and an answer that
  wasn't read into a record isn't logged at all.

What a call tells can't change how it ended: a log sink that throws, or a redaction that fails, loses the line, never
the vendor's answer, which a caller would otherwise try again. A call that ends in a bug (an action's read that throws)
ends its span as one, as the dispatcher's does.

Each call is a span of the `Levee` activity source ([telemetry.md](telemetry.md)): `lingo translate`, a client span,
under the operation's, tagged with `levee.provider`, `levee.provider.action`, `levee.provider.call`, `levee.operation`
and `levee.provider.attempts`, and a failure's `levee.error.kind` and `levee.error.code` as the dispatcher's spans have
them. A vendor's failure is no bug, so its status stays unset. Each attempt is an event on it
(`levee.provider.attempt`: its number, status or `error.type`, and time). The operation is the one whose handler is
running, which Levee carries to the provider's handlers itself: an app's code reads its operation only from the context
it's handed.

## Testing an adapter

The vendor's wire is the one thing faked: compose as the app does, and give every client a fake primary handler.

```csharp
var services = new ServiceCollection().AddLogging().AddLeveeOperations(configuration).AddLingo(configuration);
services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => fakeLingo));
```

Everything above it (the typed client, its retries, its reading, the adapter's mapping) is what runs in production. Set
`RetryDelay` to zero in the test's configuration, and the retries don't wait.

## Where it stops

A vendor's SDK that builds its own transport isn't seen, and has none of this; one that asks to be handed an
`HttpClient` is refused, since the client would be one of the adapter's own (see [decisions.md](decisions.md#open)).
