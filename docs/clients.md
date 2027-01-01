# Clients, catalog & MCP

## Levee decides

The platform's own clients and agents reach it through surfaces generated from its catalog (`/ops`, `Levee.Client`,
`Levee.Mcp`), with no logic of their own, so a client is typed by the same contract the platform reads. That contract is
published beside the Host as `catalog.json`, and a change that would strand a client, a queued job or an answer the
platform kept fails `dotnet levee diff` until the change records it. A public API, with routes, versions and names outside
customers rely on, is the app's own, a `Projection`, its routes answered and documented from the same contract.

## You write

A client, in a project of the Client role, typed by the Contracts project's own catalog (a web's is typed by every
Contracts project it references, [Webs](web.md#a-modules-operations)):

<!-- snippet: client-setup -->
```csharp
// Typed by the Contracts project's own catalog; the authentication is the app's, a handler on the HttpClient.
public static IServiceCollection AddNotesClient(this IServiceCollection services, Uri platform)
{
    services.AddLeveeClient(Examples.Contracts.LeveeCatalog.Catalog, http => http.BaseAddress = platform)
        .AddHttpMessageHandler<NotesAuth>();
    return services.AddTransient<NotesAuth>();
}
```
<!-- end-snippet -->

<!-- snippet: client-send -->
```csharp
// The platform's own answer or its Error; a write retried under one idempotency key, so it's written once.
public Task<Result<NoteView>> WriteAsync(string tenant, string text, CancellationToken ct) =>
    notes.SendAsync(new CreateNote(Guid.NewGuid(), tenant, text), ct);
```
<!-- end-snippet -->

The published catalog, written by the CLI and reviewed as a diff:

```sh
dotnet levee catalog --write      # publishes the Host's catalog: src/Acme.Notes.Host/catalog.json
dotnet levee diff                 # the build's catalog against it: fails on every change it doesn't record
dotnet levee check                # Levee's rules, and every published catalog against its build
```

A member removed from a contract's record leaves its name retired there:

<!-- snippet: retired-name -->
```csharp
// Was PlayerView(Guid Id, string Name, int Score = 0)
[Retired("score")]
public sealed record PlayerView(Guid Id, string Name);
```
<!-- end-snippet -->

Agents, through the app's MCP server:

<!-- snippet: mcp-server -->
```csharp
// Over stdio the server is a process the operator's agent launches, so the session has one caller, named where it's
// launched (Agent:Name); a server over HTTP resolves each request's own user instead (request.User).
public static IServiceCollection AddAgentTools(this IServiceCollection services, IConfiguration configuration)
{
    services.AddMcpServer()
        .WithStdioServerTransport()
        .WithAgentTools(configuration);
    return services;
}

public static IMcpServerBuilder WithAgentTools(this IMcpServerBuilder mcp, IConfiguration configuration)
{
    var agent = new Agent(configuration["Agent:Name"] ?? throw new InvalidOperationException("Agent:Name is who this session's calls run as."));
    return mcp.WithLeveeOperations(o =>
    {
        o.Principal = _ => ValueTask.FromResult<Principal?>(agent);
        o.Include = operation => operation.Effects == Effects.Read;
    });
}
```
<!-- end-snippet -->

**Held:** a Client project references only Kernel, Contracts and other Client projects
([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)); `SendAsync` refuses what the platform would before
sending it, and a write retried under one key is written once. `dotnet levee diff` fails on every change `catalog.json`
doesn't record. **You decide:** the authentication on the client's `HttpClient`, its retries and window
(`LeveeClientOptions`), and which operations it sends.

## A typed client

`MapLeveeOperations` (`/ops`) is the platform's own surface; `Levee.Client` is how its own clients reach it.
`SendAsync` writes the input on the contract's wire and refuses what the platform would refuse before sending it. It
retries a transient failure (`Retries`, 2; from `RetryDelay`, 200 ms, doubling, or the wait the platform names) within
`RetryWindow` (30 seconds) of the first send. By default (`IdempotencyKeys`) a write carries an idempotency key kept
across its retries, so what it commits in its own transaction, and each write it sent that committed on its own
([A record that outlives its operation's rollback](operations.md#a-record-that-outlives-its-operations-rollback)), is
written once; with keys off, a write is sent once,
never retried. A key is held by a caller who signs in, so a client of anonymous callers sets `IdempotencyKeys = false`:
an anonymous caller's key is `idempotency.invalid_key`. A web whose visitors may sign in leaves keys on: a signed-out
visitor's write goes with no key, once, any key it was given dropped, and a signed-in one's with its key
([decision](decisions/a-signed-out-visitors-write-goes-with-no-key.md)).

A caller that sends a write again itself, after its answer was lost, gives the key: `SendAsync(operation, key, ct)`,
kept across the client's own retries too. Sent again with that key by the same caller, in the same scope, with the same
input, within the platform's `IdempotencyKeyLifetime` (24 hours), it answers what the first committed rather than
writing twice; one whose answer carried a `[Secret]` is `idempotency.replayed`. Other input under a key that committed
is `idempotency.mismatch` (a change only to a `[Secret]` member isn't other input); under a key whose write was refused,
nothing was kept, so it's a new write. A key that isn't 1 to 255 visible ASCII characters, which a header carries
intact, or any key on a client with `IdempotencyKeys` off, is `idempotency.invalid_key` before anything is sent. A web's
form needs none of this: its post's writes go under the form's own key ([Failures and 422](web.md#failures-and-422)).

It reads an answer tolerantly, skipping a member it doesn't know, so a member the platform adds strands no
client. Anything that isn't the platform's own answer (a connection refused, a body cut off, a proxy's sign-in page) is
`platform.unreachable`, Unavailable; the caller's cancellation is thrown. `SubscribeAsync` opens a subscription's stream
([Subscriptions](subscriptions.md)).

Another platform's server is no client of its own: it calls this one as a provider, from its adapters, through a client
`dotnet levee connect` writes ([Another Levee platform](providers.md#another-levee-platform)).

## Over HTTP

What `Levee.Client` sends is plain HTTP, for a caller in any language. Each operation is `POST /ops/{name}`, its input the
JSON body, members camelCase as `GET /ops` lists its schema (`GET /ops/catalog` answers the same operations as
`catalog.json` has them); an empty body is an operation with no input. The caller is
its bearer token, and a write sent again carries the first send's `Idempotency-Key`. Done, it's 200 and the result as
JSON:

```shell
curl -X POST http://localhost:5100/ops/notes.create \
  -H "Authorization: Bearer $TOKEN" -H "Idempotency-Key: note-0193b1f4" \
  -d '{"id":"0193b1f4-7c2e-7a51-9d3e-2f6a1c8b4e10","tenant":"acme","text":"Call Ada back"}'
```

```json
{"id":"0193b1f4-7c2e-7a51-9d3e-2f6a1c8b4e10","text":"Call Ada back","createdAt":"2026-12-10T09:30:00+00:00"}
```

Refused, it's `application/problem+json` ([Failures](failures.md#every-kind-of-failure)), its status the kind's (400
validation, 401, 403, 404, 409, 503, 500 for `internal`; 429 for `quota.exceeded`) and its `code` what a caller branches
on:

```json
{"title":"Bad Request","status":400,"detail":"A note holds at most 2000 characters.","code":"notes.too_long","kind":"validation","transient":false,"trace":"4bf92f3577b34da6a3ce929d0e0e4736","errors":null}
```

## A public API

A public API, with routes and versions outside customers rely on, is designed in a `Projection` project
([roles](reference/roles.md)). Its routes are the app's; what each answers, how it fails and what its document says are
the operation's, so a partner's client reads the same contract `/ops` shows. `MapLeveeApi` groups them, the caller a
delegate the Host supplies, as `MapLeveeOperations` takes one; each route's handler returns the operation it sends, built
from its path, its query and its body, and the dispatcher answers it:

<!-- snippet: public-api-routes -->
```csharp
// The app's public routes: each handler returns the operation it sends, and the dispatcher answers it.
public static RouteGroupBuilder MapNotesApi(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller)
{
    var api = endpoints.MapLeveeApi("/v1", caller, document: "public");
    api.MapGet("/tenants/{tenant}/notes/count", (string tenant) => new CountNotes(tenant));
    api.MapPost("/tenants/{tenant}/notes", (string tenant, LeveeBody<NewNote> note) => new CreateNote(note.Value.Id, tenant, note.Value.Text))
        .Created((NoteView created, HttpRequest request) => $"{request.PathBase}{request.Path}/{created.Id}")
        .Translates("notes.too_long", "note.too_long"); // the code clients built before its rename still branch on
    return api;
}
```
<!-- end-snippet -->

A body the route reads is a `LeveeBody<T>`, read as `/ops` reads an input (an unknown member, a member sent twice or a
number in quotes refused), whatever the Host's own JSON options; the record is the Projection's own:

<!-- snippet: public-api-body -->
```csharp
// The body a route reads, the Projection's own: its id chosen by the client, so a retry under its key is the same request.
public sealed record NewNote([property: Description("The note's id, chosen by the client.")] Guid Id,
    [property: Description("What the note says.")] string Text);
```
<!-- end-snippet -->

The Host maps it beside `/ops` and serves its document:

<!-- snippet: public-api-document -->
```csharp
// The public API's document, its routes alone; how a caller signs in is the app's to add.
builder.Services.AddLeveeOpenApi("public");
```
<!-- end-snippet -->

<!-- snippet: public-api-map -->
```csharp
app.MapNotesApi(http => LeveeSignIn.Principal(http.User)); // the public API, as the same caller
app.MapOpenApi();                          // /openapi/public.json
```
<!-- end-snippet -->

- **What a route answers** is what the operation answered, as the wire wrote it: 200, or 201 with `.Created(...)`, its
  `Location` made from the result and the request. A GET is the caller's own (`Cache-Control: private`). A route that
  reshapes the answer, or sends more than one operation, is hand-written: it sends through the `Dispatcher` and fails
  through `LeveeProblems`, and its document is ASP.NET Core's own.
- **How it fails** is a problem, as on `/ops`: the operation's own failure, its caller's refusal, and a request the route
  can't read (a route value or query that isn't its type, a body that isn't its record) as `input.invalid`, whether or
  not the Host throws on a bad request. `.Translates("notes.too_long", "note.too_long")` keeps a code an operation
  stopped declaring for the clients built on it, its kind, fields and trace kept.
- **A retry** sends the request's `Idempotency-Key` on, so a write sent again answers what it first answered. Its input is
  built from the request alone: an id the client chooses (`NewNote.Id`), or one the handler makes with
  `context.NewId()`, never `Guid.NewGuid()` in the route, which makes each retry another request
  (`idempotency.mismatch`).
- **A write is never a GET:** a route whose operation writes, mapped on a method a browser or a cache may send unasked,
  is refused.

`AddLeveeOpenApi(document)` is ASP.NET Core's OpenAPI document of that group alone, never `/ops`. Each route the
dispatcher answers is shown as its operation: its body and answer by the same schemas `/ops` shows (a value object as its
scalar, a `[Secret]` input write-only and a secret answer shown), each member described by the contract's vocabulary, never
by XML comments; its failures as `application/problem+json`, the codes it's known to answer listed under `x-levee-codes`
(its declared codes, the access policy's and admissions' refusals and Levee's own, a translated one in place of what it
translates), as a string a client branches on, since a code a handler fails with undeclared still reaches it; an optional
`Idempotency-Key` on a write, saying whether a retry answers what was kept; and its operation, access and effects
under `x-levee-operation`, `x-levee-access` and `x-levee-effects`, and the word's line, where one describes it
([Sign-in](sign-in.md#an-access-words-line)), under `x-levee-access-description`. The access word is the app's vocabulary for its
policy, not an OAuth scope: how a caller signs in is the app's, added in `AddLeveeOpenApi`'s `configure`. Which code
answers which status isn't promised yet: a code's kind is chosen as it's returned.

**Held:** a Projection references only Kernel, Contracts and other Projections
([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)), and makes no principal of its own
([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)); as its routes are built, one
returning an operation the catalog doesn't serve, a subscription, a write on GET or HEAD, or a body ASP.NET Core binds
rather than `LeveeBody<T>` is refused ([What holds it](#what-holds-it)). **You decide:** the routes, their versions and
names, the caller the Host supplies, and how the document says a caller signs in.

### A webhook

A vendor's webhook (an inbound text, a payment's event) is a public route whose caller is its signature. The route is
mapped as any other, its body the vendor's payload:

<!-- snippet: webhook-route -->
```csharp
// A vendor's webhook: its caller is the connection whose signature the delegate verified, over the bytes LeveeBody binds.
public static RouteGroupBuilder MapNotesWebhook(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal?>> caller)
{
    var hooks = endpoints.MapLeveeApi("/webhooks", caller, document: "webhooks");
    hooks.MapPost("/{connection}/tenants/{tenant}/notes", (string tenant, LeveeBody<InboundNote> note) => new CreateNote(note.Value.Id, tenant, note.Value.Text));
    return hooks;
}
```
<!-- end-snippet -->

Its caller is a principal of the app's, where it composes:

<!-- snippet: webhook-principal -->
```csharp
// A vendor's connection, the caller its webhook runs as: what it writes is recorded as the connection, in its tenant.
internal sealed record WebhookConnection(string Id, string Tenant) : Principal($"connection/{Id}");
```
<!-- end-snippet -->

made by a delegate in the Host: it reads the body with `Request.LeveeRawBodyAsync(maxBytes, ct)`,
looks up the connection's secret, verifies the vendor's signature over those bytes (an HMAC compared in constant time,
or ed25519 over the timestamp and payload with the vendor's public key), and makes a principal for that connection, or
null for a 401. The body is read once and kept for the request, so the route's `LeveeBody<T>` binds the same bytes,
strictly, as any route's:

<!-- snippet: webhook-caller -->
```csharp
// Where the app keeps each connection's secret, the one the vendor was given when it was connected.
internal interface IWebhookConnections
{
    ValueTask<(string Tenant, byte[] Secret)?> FindAsync(string connection, CancellationToken ct);
}

internal static class WebhookCallers
{
    private const int MaxBytes = 64 * 1024;
    private const long SkewSeconds = 300;

    // The vendor signs "{timestamp}.{body}" with the connection's secret. Null, for a stale timestamp or a signature that
    // doesn't verify, answers 401; a body over the cap, 413.
    public static async ValueTask<Principal?> CallerAsync(HttpContext http) =>
        http.GetRouteValue("connection") is string id
        && await http.RequestServices.GetRequiredService<IWebhookConnections>().FindAsync(id, http.RequestAborted) is ({ } tenant, { } secret)
        && await SignedAsync(http, secret)
            ? new WebhookConnection(id, tenant)
            : null;

    public static async ValueTask<bool> SignedAsync(HttpContext http, byte[] secret)
    {
        var now = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds();
        if (!long.TryParse(http.Request.Headers["Webhook-Timestamp"], NumberStyles.None, CultureInfo.InvariantCulture, out var sent)
            || sent < now - SkewSeconds || sent > now + SkewSeconds)
        {
            return false;
        }
        var body = await http.Request.LeveeRawBodyAsync(MaxBytes, http.RequestAborted); // the bytes the route's LeveeBody<T> binds
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, secret);
        hmac.AppendData(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{sent}.")));
        hmac.AppendData(body.Span);
        var expected = Encoding.ASCII.GetBytes(Convert.ToHexStringLower(hmac.GetHashAndReset()));
        return CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(http.Request.Headers["Webhook-Signature"].ToString()));
    }
}
```
<!-- end-snippet -->

<!-- snippet: webhook-map -->
```csharp
app.MapNotesWebhook(WebhookCallers.CallerAsync);     // the caller, the connection whose signature verified
app.MapNotesFormWebhook(WebhookCallers.CallerAsync);
```
<!-- end-snippet -->

The access policy grants the connection what its webhook sends, in its tenant, and nothing else; what it writes is
recorded as the connection. A signature checked in the operation, or a `SystemPrincipal` sending what the payload says,
authenticates past the access policy ([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)).

- **Its size is held as it's read:** over `maxBytes`, by its `Content-Length` or as a chunked body arrives,
  `LeveeRawBodyAsync` throws `BadHttpRequestException` 413. In `MapLeveeApi`'s group that's answered as a problem
  (`input.invalid`, status 413) before anything is sent; a later call holds the kept bytes to its own cap.
- **A hand-written webhook** (a form body, an answer the vendor expects) answers the 413 itself, since the server in
  front of it may not:

<!-- snippet: webhook-hand-written -->
```csharp
// A vendor that posts a form and wants 204: hand-written, so its body over the cap is this route's to answer.
public static IEndpointRouteBuilder MapNotesFormWebhook(this IEndpointRouteBuilder endpoints, Func<HttpContext, ValueTask<Principal?>> caller)
{
    endpoints.MapPost("/webhooks/{connection}/tenants/{tenant}/forms", async (string tenant, HttpContext http, Dispatcher dispatcher) =>
    {
        Principal? connection;
        ReadOnlyMemory<byte> body;
        try
        {
            connection = await caller(http);
            body = await http.Request.LeveeRawBodyAsync(MaxBytes, http.RequestAborted); // the bytes the delegate verified, kept
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.Problem(e.Message, statusCode: e.StatusCode);
        }
        if (connection is null)
        {
            return LeveeProblems.Result(Error.Unauthenticated("The webhook's signature didn't verify."), http);
        }
        var form = QueryHelpers.ParseQuery(Encoding.UTF8.GetString(body.Span));
        if (!Guid.TryParse(form["id"], out var id) || form["text"] is not [{ } text])
        {
            return LeveeProblems.Result(Error.Validation(LeveeErrors.InvalidInput, "Send the note's id and text."), http);
        }
        var created = await dispatcher.SendAsync(new CreateNote(id, tenant, text), connection, http.RequestAborted);
        return created.IsSuccess ? Results.NoContent() : LeveeProblems.Result(created.Error, http);
    });
    return endpoints;
}
```
<!-- end-snippet -->

**Held:** the route's caller is the delegate the Host supplies, and a Projection that makes one of its own (a
`SystemPrincipal` sending what the payload says) fails the build
([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)); a body over the delegate's cap
is 413 as it's read, before anything is sent. **You decide:** the vendor's signature scheme, where each connection's
secret is kept, the cap, and what the policy grants the connection.

## The published catalog

`catalog.json`, beside the Host, is what clients and queued jobs were built against, written one way (ordered,
indented, a string's own line breaks kept) so a change reads as a diff in review. `dotnet levee diff` fails on every
change the build makes that the file doesn't record, and names each one that strands someone, with its fix; recording it
with `catalog --write`, in the same change, is the deliberate act, and no flag passes one otherwise. `check` holds every
project that publishes a catalog to it (in `--json`, each change an entry of rule `catalog`).

`catalog` and `diff` take a project (`dotnet levee diff src/Acme.Worker/Acme.Worker.csproj`), by default the app's one
Host, and build it unless told `--no-build`. `catalog --json` prints exactly what `--write` writes; `diff --json` lists
each change with its operation, whether it's breaking, and its message.

`dotnet levee new` writes the scaffold's catalog, so `check` is green on a new app and fails on its first change until
it's written. No client or job was built on that one, so a catalog exactly as any release's `new` wrote it is a
placeholder: replacing it strands no one. The first catalog the app writes is the first published.

### Changes made in parallel

Two changes that each add an operation between the same two neighbours conflict in `catalog.json` as lines, though
not as a catalog. `dotnet levee catalog merge` is git's merge driver for it: it merges entry by entry (an operation, an
event, a process, what's tested of each, the refusals every operation shares), keeping each side's change to an entry
the other left as it was, and writes the result as `catalog --write` would. `dotnet levee new` writes the attribute for the
Host's catalog, a line per catalog the app publishes; git takes no merge driver from a repository, since one runs code,
so each clone sets it up once (a worktree shares its clone's):

```sh
echo 'src/Acme.Notes.Host/catalog.json merge=levee-catalog' >> .gitattributes    # an app from before 0.10.1; new writes it
git config merge.levee-catalog.driver "dotnet levee catalog merge %O %A %B %P %L"
```

git runs the driver at the repository's root, so `dotnet levee` there is the tool that root's manifest pins, at 0.10.1 or
later. An app in a directory of the repository runs its own: `cd Acme.Notes && dotnet levee catalog merge ../%O ../%A
../%B %P %L`, a `../` for each directory down. A `catalog.json` that isn't one Levee writes is merged by lines, as git would
without the driver.

An entry both sides changed differently, an operation each side renamed its own way, or a type the base described once
that one side changed while an entry from the other still carries it as it was, leaves the file unmerged, each named: with git's markers where the lines
conflict, without them where they don't. Merge the code, take either side
(`git checkout --theirs -- src/Acme.Notes.Host/catalog.json`), write the merged build's catalog over it from its
project's directory (`cd src/Acme.Notes.Host && dotnet levee catalog . --write`), review what it says it records, and
`git add` it. GitHub's
"Update branch" runs no driver: rebase or merge the branch locally.

What no merge of the file can see is a change on one side that rewrites what the build writes for something only the
other side added: a term one branch changes in the [vocabulary](#field-descriptions), describing a member of a type
the other branch's new operation introduces. Both merge clean, and the catalog is stale on the merged commit, so `check`
has to run on the merged result before it lands: a merge queue, or a branch required to be up to date.

### What's in it

```sh
dotnet levee catalog              # builds the Host and lists every operation it serves
dotnet levee catalog --json       # what --write publishes, printed
```

What a target serves is what its composition root says: the generator writes on the Composition project, or on a Host
that composes itself, the operations it serves, so a Contracts project the Host only calls (another platform's SDK) isn't
in its catalog. Their contracts are read from the build (`LeveeContractAttribute`, written from the source, where a
reference's nullability still is), found among the assemblies the target references, as restore resolved them; a
reference that isn't where restore says is an error naming it, never a catalog quietly missing it. With nothing in reach
that composes (a Contracts project's own build), the catalog is the operations its assemblies declare.

One entry per operation served, internal ones included (a job runs them by name): its name, access, effects,
idempotency, scope, summary, input and result, whether a write retried under its key is answered what was kept
(`replayable`: not when its result may carry a `[Secret]`), the codes it declares, the refusals every operation may answer
with, and every type they reach. Its product events are on the same file: an operation's event name on its entry where
it isn't the operation's, and the events the app declares beside the operations, which makes the file an object rather
than a list ([Product events](events.md#in-the-catalog) has both shapes). Each access word's line
([Sign-in](sign-in.md#an-access-words-line)) is its `access`, by the word, read from the project that declares it beside
its operations; it makes the file an object too, and a line changed is listed by `diff`, never as breaking. A Contracts project also carries the catalog
itself for clients, `<AssemblyName>.LeveeCatalog.Catalog`, every operation but the internal ones, read offline by a
client, a CLI or an MCP server.

A type is named as the wire sees it:

- a scalar: `string`, `int`, `bool`, `Guid`, `DateOnly`, `DateTimeOffset`, `Unit`, ..., and `bytes` for a `byte[]`
  (a base64 string on the wire);
- `list<T>` for an array, a list or a set, and `map<K, V>` for a dictionary;
- a type of the app's by its full name (`Acme.Notes.Contracts.NoteView`; a nested one under its holder as it's closed,
  `Acme.Outer<int>.Row`; `global::Name` in the global namespace), described once in the entry's `types`: a record's
  members (each with its wire name, its type, its `default`, the JSON it's read as when left out, a member with no
  `default` being required, its `description`, [below](#field-descriptions), its `secret` or `personal` where it's marked so, and its `unit`, what its numbers are counted in,
  [Product events](events.md#in-the-catalog)) and its `retired` names, an enum's values, a choice's cases by their `$type`, or a value object's
  scalar, format, pattern and `unit`;
- `?` where the wire takes null, by the contract's annotation at every depth: a member, the result, a list's items, a
  map's values, a type's arguments; a generic record's member typed by its parameter as its argument says
  (`Box<string>`'s takes none, `Box<string?>`'s does), always where it's `T?`, never where the parameter is constrained
  `class` or `notnull`; a value type when it's `Nullable`. The wire holds each place to it: a caller's null where the
  contract takes none is `invalid_input`, naming where (`$.lines[2]`), and a handler's is its bug.

A default is a value the wire writes and reads back as itself, so LEVEE104 and the start check refuse one it can't (a
struct's `= default`, `null!` where the member takes none, an enum value no member names, a number that isn't finite,
text with half a surrogate pair). An enum is its members' names and nothing else: the wire writes each camel cased and
reads one back whatever its case, never a number or names joined by commas, so `[Flags]`, a System.Text.Json attribute
on an enum or its members, two members of one value, two names that differ only in case, and an enum behind a value
object are refused. Every value a caller sends or reads is one the catalog lists.

**Held:** a contract outside the wire's language, or a default it can't write and read back, fails the build
([LEVEE104](rules.md#levee104-operations-are-declared-whole)) and the start
([startup checks](reference/startup-checks.md#clients-catalog--mcp)); a reference restore placed elsewhere is an error,
never a catalog quietly missing it. **You decide:** nothing: what's in it is what the composition root serves, as its
contracts declare it.

### Field descriptions

A member's description is its own `[Description]` (`[property: Description("...")]` on a positional record) or, without
one, its wire name's term in its project's vocabulary, in `catalog.json` (each member's `description`) and in every
schema MCP's tools and `/ops` show. A description is what the contract says of a member, never what the wire carries,
so `levee diff` lists its change as never breaking: it's recorded as any change is, and strands no one.

An app that keeps one vocabulary of fields declares it once, on its Contracts project, rather than on each member:

<!-- snippet: vocabulary -->
```csharp
// Every member of this project's contract written as tenant or importedFrom is described by its term, in catalog.json and
// every schema, with no [Description] of its own.
[assembly: Vocabulary(typeof(Examples.Contracts.Terms))]

namespace Examples.Contracts;

public static class Terms
{
    public const string Tenant = "The tenant's key: whose rows the call reads and writes.";

    public const string ImportedFrom = "Where the notes came from, as the caller names it.";
}
```
<!-- end-snippet -->

A term is a `const string` named as the member it describes is (its name camel cased, or `[JsonPropertyName]` on the
term), and it describes every member of that project's contract written under that name. A member's own `[Description]`
that says otherwise is refused ([LEVEE122](rules.md#levee122-a-contracts-vocabulary-describes-its-members)): a wire name
means one thing across the contract, and a member that means something else takes a name of its own.
`[assembly: Vocabulary(typeof(Terms), Required = true)]` refuses a member the contract reaches with no term, so the
vocabulary stays closed. A term changed is a description changed. Synonyms and a term's type stay the app's: no schema
has a place a client reads them ([why](decisions/vocabulary-describes-members-by-wire-name.md)).

**Held:** a member's own `[Description]` that says otherwise than its term, and, under `Required = true`, a member with
no term, fail the build ([LEVEE122](rules.md#levee122-a-contracts-vocabulary-describes-its-members)). **You decide:** the
vocabulary's terms, and whether it's closed.

### What strands whom

```sh
dotnet levee diff                 # fails on each change catalog.json doesn't record, naming who it strands
dotnet levee catalog --write      # records it, in the same change
```

`diff` judges an operation's name, access, scope and effects by what a caller and a job call it by, its version
precondition by what refuses a client's stale edit, and its input and result by who writes them on one side of the
deploy and reads them on the other:

| Where | Written by | Read by | How it's read |
|---|---|---|---|
| An input | a caller built on the published catalog, which may leave out a member with a default | the platform you're deploying | strictly: a member it doesn't know is refused |
| An input | a job queued under the published catalog or any release before, so without a member added since (only an operation a job may run: answered once, not `Idempotency.None`) | the platform you're deploying | strictly |
| A result | the platform you're deploying, every member | a client built on the published catalog | tolerantly: a member it doesn't know is skipped |
| A result | the published platform: an answer a key kept, for a retry under the key (only a `replayable` write's) | the platform you're deploying | tolerantly |
| A result | the published platform: an answer a process's step recorded (only an operation a process may send) | the platform you're deploying | tolerantly |

A change is breaking when any reader can't read what its writer wrote. Every reader holds a member without a default as
required, holds a member to its nullability, refuses a value it can't name (an enum's, a choice's case), and reads names
whatever their case. A kept answer is judged as written by any release before, since a key's answer or a step's outlives
a release. Who reads across the deploy follows from the operation: an internal one has no client outside the build, only
its jobs and what it kept; one a job can't run (`Idempotency.None`) has no job and no step; a read keeps nothing under a
key; a result that may carry a `[Secret]` is never kept under a caller's key, though a sealed process keeps it as
ciphertext (in its step's record, and under the key its step's write was sent with) and reads it back, so a step's
reader remains; a subscription is never queued and its items never kept.

Every difference fails `diff`, breaking or not: a change left out of `catalog.json` would hide the next one (an optional
member added unrecorded, then removed).

A Host's catalog also records what the app's tests assert of it, every test project's together
([What the catalog declares, a test asserts](testing.md#what-the-catalog-declares-a-test-asserts)): under `tested`, each
operation a test sends (`sent`), each declared code it asserts (`codes`), and each vendor status it answers (`vendors`).
An outcome a test asserted that's still declared and none asserts now strands no client, but nothing holds it any more:
`diff` lists it apart, as no longer asserted, whatever deleted the test, and `catalog --write` says so as it records it.

**Held:** `dotnet levee diff` and `check` fail on every change `catalog.json` doesn't record, breaking or not, and name
each that strands a client, a job or a kept answer, with its fix; no flag passes one otherwise. **You decide:** when to
strand someone: recording a breaking change is the app's decision, made in review.

#### Operations

| Change | Breaking | Why |
|---|---|---|
| Removed | yes | A client calls it by name, and a job queued for it runs it by name. |
| Renamed (its input's type under a new name) | yes | The same: what's stranded is the old name. |
| Added | no | |
| Now internal | yes | No client can call it. |
| No longer internal | no | |
| Now streams, or no longer does | yes | A client sends the one and opens the other. |
| Access changed | yes | The access policy decides by it: a caller it allowed may be refused, and so may a job one queued, authorized again as it runs. |
| Scope changed | yes | Whose rows a call sees, and where a queued job runs, move with it. |
| A repeat less safe: from reads to a write, a write gaining `External`, or idempotency moving down (safe, idempotent, conflicts, none) | yes | A client retried it, and a job repeats it, by the promise it made. |
| A repeat as safe, or safer | no | |
| A declared error code removed | yes | A client that branches on it never takes that branch again. |
| An error code declared | no | A client reads a code it doesn't know by its kind. |
| A refusal (`[Refuses]`) removed | yes | As an error code, for every operation. |
| A refusal added | no | |
| Its result may carry a `[Secret]` now (`replayable` lost) | yes | What it answered is no longer kept: a write retried under its key is refused `idempotency.replayed`, where it was answered. |
| Its result carries no `[Secret]` now | no | A retry under its key is answered what was kept. |
| A write that's a read now | yes | A read's key is ignored: a retry under its key runs it again rather than answering what it did. |
| No longer held to the version its caller saw (`IVersionedOperation` removed) | yes | A client still sends the version its reader saw, and its stale edit, refused `store.stale` before, is applied over the one it never saw. |
| Now held to the version its caller saw | no | A stale edit is refused `store.stale`, which a client reads by its kind. |
| Its summary changed | no | |

#### Members, values and cases

For a write answered once that clients call and a key and a step keep; a type both input and result carry is judged
from each, so a new value in an enum both carry is breaking, from its result.

| Change | In an input | In a result | Why |
|---|---|---|---|
| A member added, without a default | breaking | breaking | A caller and a job are without it; an answer kept before it is read back without it. |
| A member added, with a default | no | no | A reader without it reads its default; a client skips an answer's member it doesn't know. |
| A member removed, that had no default | breaking | breaking | A caller and a job carry it, refused once it's unknown; a client requires it, and it isn't answered. |
| A member removed, that had a default | breaking | breaking, unless its name is retired | A caller and a job carry it; a client and a kept answer hold it as its type, so its name taken again by another shape strands them. |
| A name retired | no | no | |
| A name no longer retired | breaking | breaking | Anything written before it was retired may still hold it, and another member may take its name now. |
| A member gains a default | no | no | No writer left it out while it had none. |
| A member loses its default | breaking | breaking | A caller that left it out is refused; so are a job and an answer kept from before the member was added. |
| Its default changed | breaking | breaking | A caller that leaves it out is read as something else; so are a job and a kept answer. |
| Takes null now | no | breaking | A client refuses the null it may be answered. |
| No longer takes null | breaking | breaking | A caller or a job may hold null there, and so may an answer kept before. |
| Its type changed | breaking | breaking | A writer writes the old one; a widening (`int` to `long`) counts too. |
| Renamed only in case, a member or an enum value | no | no | Names are read whatever their case. |
| An enum value added | no | breaking | A client can't read a value it has no name for. |
| An enum value removed | breaking | breaking | A caller or a job may hold it, and so may an answer kept before. |
| A choice's case added | no | breaking | As an enum's value. |
| A choice's case removed | breaking | breaking | As an enum's value. |
| A value object for the scalar it writes, or back | no | no | Its type's name isn't on the wire. |
| A value object's format or pattern changed | breaking | breaking | Its converter holds it to them, which the diff can't see. |
| A record renamed or moved | no | no | Its name isn't on the wire; the file's text changed, so it still fails until recorded. |

With fewer readers, fewer changes strand anyone: an internal operation's result is read only from what it kept, so a
value added to it, or null taken now, strands no one; an internal operation that keeps nothing has no reader of its
result across the deploy at all; a subscription's item is read only by its client.

To add a value to an answer, every client first takes a contract that has it; then the server answers with it, and the
change is recorded. A value removed from an answer, or a member that no longer takes null, waits for what was kept with
it to be gone: an idempotency key's lifetime, a process's run. A client older than alpha.4 reads answers strictly, so
it's upgraded, with the contracts unchanged, before the server adds a member to an answer.

### A retired name

A member removed from a record leaves its name behind: a job queued with it, an answer a key or a step kept, and a client
built before it went each hold it as the type it had. Taken again by another shape, each step looks safe against the one
before, but what was written before both is read as the new one: a keyed retry answers `internal`, and a resumed process
is stuck. So the name stays retired on its record, as protobuf reserves a field. `diff` refuses a member removed without
its name retired, with the retirement as its fix, and a name no longer retired.

<!-- snippet: retired-name -->
```csharp
// Was PlayerView(Guid Id, string Name, int Score = 0)
[Retired("score")]
public sealed record PlayerView(Guid Id, string Name);
```
<!-- end-snippet -->

Taken again by another shape, it fails the build:

<!-- snippet: levee104-wrong -->
```csharp
[Operation("players.get", "member", Summary = "A player.", Unscoped = true)]
public sealed record GetPlayer(Guid Id) : IOperation<PlayerView>;

// Was PlayerView(Guid Id, string Name, int Score = 0): score retired, then taken again by another shape.
[Retired("score")]
public sealed record PlayerView(Guid Id, string Name, string Score);
```
<!-- end-snippet -->

LEVEE104, and the start check, refuse a member written under a retired name, by its wire name and whatever its case.
`catalog.json` lists each record's retired names because the build writes them from the record, so the file holds no
tombstone of its own. Retirement covers every record a contract carries: an input, a result, a subscription's item, a
record nested in any of them, and a choice's case (retired on the case's record; LEVEE104 refuses `[Retired]` on the
choice itself). An input's member removed is breaking either way; retiring it keeps the name from coming back, not the
platform from refusing it.

What a process keeps is published too, under `processes`, by the name a queued job finds it by (its input's type and
assembly): its input, and each step's result by its name (a template where it's built, `publish:{}`; a page of
`EachPageAsync` is `<name>:{}`; null where it's computed). `diff` and `check` hold the input as a queued job's (read
strictly by every run) and a step's result as a kept answer (read tolerantly by the run that resumes past it), so a
retirement dropped there, a member gone or one added without a default, is breaking as it is in an operation. A process
gone, or its input renamed, cancels every run still queued; a step gone leaves what it recorded unread, unless its name is
computed, when it's held by its result. Read back by its type alone, a step's result or a process's input takes null in its
own type's arguments (`list<string?>` for a step answering a `List<string>`), as the wire holds it.

**Held:** a member under a name its record retired fails the build and the start
([LEVEE104](rules.md#levee104-operations-are-declared-whole)); `diff` refuses a member removed without its name retired,
and a name no longer retired. **You decide:** nothing: a removed member's name is retired for good; a new shape is a new
member, newly named.

### What it can't see

The wire's shape, not what's done with it: a record's constructor or a value object's converter that refuses more than
it did, a handler that behaves differently, an `[OperationMetadata]` attribute, and Levee's own error codes (which come
with Levee's version).

## MCP

`Levee.Mcp` projects the catalog as MCP tools, for the platform's own agents (an app's own chat assistant takes the same
projection as Microsoft.Extensions.AI tools: [A chat assistant](assistant.md)). Like `/ops`, it's an internal surface; a
third-party MCP client (a connector) reaches it as a member who consented to it, once the Host marks it a resource
([Sign-in](sign-in.md#third-party-clients)). A Host serving it over HTTP makes each request's caller as `/ops` does:

<!-- snippet: mcp-http-server -->
```csharp
// MCP over HTTP: each call as its request's own caller, made from its token as /ops makes it (a member's consented app's
// delegate among them), through the pipeline.
var mcp = builder.Services.AddMcpServer().WithHttpTransport()
    .WithLeveeOperations(request => ValueTask.FromResult(request.User is { } user ? LeveeSignIn.Principal(user) : null));
```
<!-- end-snippet -->

- **One tool per operation a client may call**: not internal, answering once. Its name is the operation's with each dot
  an underscore (`notes.create` is `notes_create`); two operations that would share a name fail the build
  ([LEVEE103](rules.md#levee103-operation-names-are-unique)), and one over 64 characters the startup. A module of Levee's
  own's operation is a tool only where the Host serves it, shown to staff alone
  ([A module's operations](modules.md#a-modules-operations)); a destructive one runs once a person approved the call.
- **From the contract**: the description is the operation's summary, the input schema its input's (`[Secret]` members
  write-only, each member described as [the catalog describes it](#field-descriptions)), and the hints say whether it only reads, is safe to repeat, may overwrite or remove (anything that
  writes), and reaches outside the platform.
- **Through the dispatcher's client path**, as the principal `Principal` resolves: authorized, scoped, audited, never an
  internal operation. Over stdio that's the session's one caller (above); over HTTP, each request's own, made from its
  token as `/ops` makes it ([Sign-in](sign-in.md#third-party-clients) has the server). A failure answers as a tool error holding the problem body HTTP sends.
- **Listed by the caller's grants**: `tools/list` shows each caller the tools the access policy's `ListsAsync` lists to
  them, within their credential's access words, less what the app's admissions would refuse them whatever the input, so an agent holding one narrow grant isn't
  handed every tool it can never call; a delegate's, less what its member's roles in its partition don't grant; one a member
  connected to a whole organization, at the organization, every tool it may use somewhere in it, less what it could never run
  (a join, a stream, every scope's or no one's, its own scope's). It only
  hides: a hidden tool called anyway is judged as before
  ([Security](security.md#what-a-caller-is-shown)). `GET /ops` lists the same way, and at the place a member names
  (`?scope=<scope key>`, `?parent=<parent>`), by their roles there;
  the catalog a developer reads whole is the published `catalog.json`. A listing refused is a JSON-RPC error whose message
  is the problem body: coded as its HTTP status where the caller is refused (any under 500: `401` unauthenticated, `403`,
  `429 quota.exceeded`), `-32603` where the server failed (`caller.unconfirmed`, or a platform out of reach).
- **A client connected to a whole organization isn't asked which**: it needn't know the organization's key, so a tool at an
  organization's level is listed to it without the input that names one, and a call that names none runs at its connection's. One
  it does name is judged as it came: another organization's is `scope.parent`. Every other caller names it, as does this one where no
  input alone carries the key (joined from two, one standing in for another, or a part of one). Where `BoundInputs` binds that
  input, `Bind` fills it for every caller, as any other. In-process only: a server sending over the wire (`Send`) lists the input
  ([the decision](decisions/an-organizations-client-not-asked-which.md)).

**Held:** every call goes through the dispatcher's client path, authorized, scoped and audited, never to an internal
operation; two operations that would share a tool's name, or one over 64 characters, refuse the start. Every call is
still `AuthorizeAsync`'s, listed or hidden ([Security](security.md#what-a-caller-is-shown)). **You decide:** the
transport, the `Principal` each session or request runs as, `Include`, and what the policy's `ListsAsync` shows each
caller.

### Public MCP tools

A tool whose name clients outside the platform already call is a public API, the product's contract like a public route,
so it's a `Projection`'s, named there and kept when the operation behind it is renamed. It's a tool of the MCP SDK's
own, beside Levee's, that sends its operation through the `Dispatcher` as the request's caller and answers a failure as
the problem body `ProblemView.From` makes, the one Levee's own tools and `/ops` answer:

<!-- snippet: public-mcp-tools -->
```csharp
// A tool outside clients already call by name is the product's contract, so the Projection names it and keeps it named
// however the operation behind it is renamed. It sends that operation through the pipeline as the request's caller.
public static class NotesTools
{
    public static IMcpServerBuilder WithNotesTools(this IMcpServerBuilder mcp, Func<ClaimsPrincipal?, Principal?> caller)
    {
        // Made with the Host's services, so the dispatcher is injected, never an argument the client is asked for.
        mcp.Services.AddSingleton(services => McpServerTool.Create(
            async (RequestContext<CallToolRequestParams> request, Dispatcher dispatcher, [Description("The tenant's key.")] string tenant,
                CancellationToken ct) => Answer(caller(request.User) is { } principal
                    ? await dispatcher.SendAsync(new CountNotes(tenant), principal, ct)
                    : Error.Unauthenticated("Sign in first.")),
            new McpServerToolCreateOptions { Name = "note_count", Description = "How many notes the tenant has.", Services = services }));
        return mcp;
    }

    // A failure is the problem /ops and Levee's own tools answer, so a client reads one shape whichever it called.
    private static CallToolResult Answer<T>(Result<T> result) => result.Error is { } error
        ? new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(
                ProblemView.From(error, Activity.Current?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString()), LeveeJson.Options) }],
        }
        : new() { Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result.Value, LeveeJson.Options) }] };
}
```
<!-- end-snippet -->

The Host adds it to the server it serves Levee's tools from, with the caller it makes for them:

<!-- snippet: public-mcp-tools-host -->
```csharp
mcp.WithNotesTools(user => user is not null ? LeveeSignIn.Principal(user) : null); // the product's named tools, beside Levee's
```
<!-- end-snippet -->

It's the app's own beside Levee's, so only what the pipeline holds holds it: the policy decides each call, but its
listing doesn't ask the policy's `ListsAsync`, and its caller is what the Host's mapping makes of the request's claims
alone, where Levee's own tools also map a staff connection's credential. A tool a staff connection must reach stays an
operation, named by `Levee.Mcp`.

### Third-party clients

Claude's and ChatGPT's connectors, and any MCP client of someone else's, act for a member who consented to them, in a
partition they reach by a membership of their own or through their organization's, or, where the Host offers it, across a
whole organization of theirs ([Sign-in](sign-in.md#a-whole-organization)), once the Host takes them with Levee.Identity (`o.ThirdPartyClients()` in `AddLeveeHost(host => host.Identity(...))`). A client is known by its own metadata
document, its client id the https URL the Host fetches it from, or registers itself where the Host turns on dynamic
registration (`t.DynamicRegistration()`, off by default); an endpoint marked `LeveeResource` serves the resource's
metadata, and is the only one a token is issued for. All of it is [Sign-in](sign-in.md#third-party-clients)'s.

### Options

- **`Include`** narrows the tools for every caller (by an operation's effects, or its `[OperationMetadata]`:
  `d.Get<T>()`); what each caller is shown of them is the policy's.
- **`BoundInputs` and `Bind`**: inputs the server supplies rather than the model (a turn's id), taken out of every schema;
  anything the model sends for them, in any casing, is dropped, and `Bind` supplies each, or the call fails.
- **`Render`**: a result as content other than its JSON, such as an image the model should see.
- **`Send`, `List` and `Catalog`**: a server with no dispatcher of its own, beside the client (stdio), sending each call to
  the app's `/ops`, with the Contracts project's `LeveeCatalog` as its catalog. `List`, required beside `Send`, asks the
  app's `GET /ops` over the same wire as the same caller and hands its answer back as it came: `tools/list` shows only the
  tools it names (the platform's policy, admissions and flag gates decided them), and fails where it fails. It projects
  no module of Levee's own's operation, the platform's staff's: those are the Host's own server's. A server in the Host
  handed a `Catalog` projects one only where the Host's own catalog holds it. A failure the platform answers is read back
  with `Error.FromResponseAsync`, as `Levee.Client` reads it: its own kind, code and trace, `internal` too; a 401 or 403
  with no body (the Host's authentication refusing an expired key) `unauthenticated` or `access.not_granted`; and anything
  else that isn't its problem (a proxy's page, a bare 429 from a gateway, a body past 1 MiB, a problem whose `kind` isn't
  one of Levee's) `platform.unreachable`.

<!-- snippet: mcp-remote-server -->
```csharp
// A server beside the agent, with no dispatcher of its own: each call and each listing goes to the platform's /ops on
// the client the agent's key was set on, and a failure comes back as the platform's own error, internal and its trace
// too. operations is absolute, where the platform maps /ops, its path base included (https://platform.example/api/ops).
public static IMcpServerBuilder WithPlatformTools(this IMcpServerBuilder mcp, HttpClient platform, Uri operations) =>
    mcp.WithLeveeOperations(o =>
    {
        o.Catalog = Examples.Contracts.LeveeCatalog.Catalog;
        o.Send = async (request, name, input, ct) =>
        {
            using var post = new HttpRequestMessage(HttpMethod.Post, new Uri($"{operations.AbsoluteUri.TrimEnd('/')}/{name}"))
            {
                Content = JsonContent.Create(input),
            };
            return await SendAsync(platform, post, ct);
        };
        o.List = async (request, ct) =>
        {
            using var get = new HttpRequestMessage(HttpMethod.Get, operations);
            return await SendAsync(platform, get, ct);
        };
    });

private static async Task<Result<JsonElement>> SendAsync(HttpClient platform, HttpRequestMessage request, CancellationToken ct)
{
    // Headers first: a failure's body is read by Error.FromResponseAsync, which keeps its Retry-After if the body breaks off.
    using var response = await platform.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    if (!response.IsSuccessStatusCode)
    {
        return await Error.FromResponseAsync(response, ct);
    }
    return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
}
```
<!-- end-snippet -->

## What holds it

- **The build:** a contract is in the contract language, its defaults and enums written as the wire reads them, and no
  member under a name its record retired ([LEVEE104](rules.md#levee104-operations-are-declared-whole)); what a job keeps
  is too ([LEVEE115](rules.md#levee115-what-a-job-keeps-is-in-the-contract-language)); a Client project references only
  Kernel, Contracts and other Client projects, a Projection only Kernel, Contracts and other Projections
  ([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)); a member says nothing otherwise than its term in
  the project's vocabulary, and under a `Required` one has a term
  ([LEVEE122](rules.md#levee122-a-contracts-vocabulary-describes-its-members)).
- **The catalog:** `dotnet levee diff` and `check` fail on every change `catalog.json` doesn't record, and name each that
  strands a client, a job or a kept answer, with its fix.
- **Startup:** the catalog refuses, before the first operation, a contract outside the language, a read whose answer
  carries a `[Secret]`, and an External operation that doesn't declare its repeat harmless
  ([startup checks](reference/startup-checks.md#clients-catalog--mcp)); `Levee.Mcp` refuses two tools of one name. The
  same contract-language checks hold a process's step result at run time, before the step acts, since a process's
  types aren't in the catalog.
- **A public API's routes,** as they're built (the first request, or the document): a route whose handler returns an
  operation the catalog doesn't serve, a subscription, a write on GET or HEAD, or a body read by ASP.NET Core's own
  binding rather than `LeveeBody<T>` is refused, and so is `.Created` or `.Translates` on a route the dispatcher doesn't
  answer. A filter of the app's own on a route may still answer instead (a rate limit, a refusal); nothing is sent. A
  body over the cap its caller read it with is 413, never the caller's lookup failing (`caller.unconfirmed`).

`src/Shared/ContractLanguage.cs` holds the language's refusals (a choice's case, an enum, a retired name) once, compiled
into the analyzer, the start check and the CLI, so a build can't publish a catalog its own parse refuses: they're
LEVEE104's message, not startup checks of their own.

## Your choice

Which operations a client and an agent see (`Internal`, MCP's `Include`, and per caller the policy's and the admissions' `ListsAsync`), the
client's retries and window (`LeveeClientOptions`), the authentication on each surface, and when to strand a client:
recording a breaking change is the app's decision, made in review. A public API's routes, versions and names are a `Projection`'s, the app's own.

## Not here

- [A hand-built HTTP envelope for the app's own clients](decisions/own-clients-use-map-levee-operations.md):
  `MapLeveeOperations` and `Levee.Client`.
- [MCP tool names chosen per tool, for names outside clients call](decisions/public-mcp-tool-names-are-a-projection.md): a
  `Projection` of the app's own.
- [A shared refusal declared once](decisions/shared-refusal-declared-once.md): declared on each operation that returns
  it, the code shared as a constant.
- [An error code an operation stops declaring, recorded as replaced by another](decisions/removed-error-code-replaced-by.md):
  the change is recorded as breaking; a `Projection` that keeps the old code maps the new one back with `.Translates`.
- [The catalog generated at build time and checked, rather than committed](decisions/a-catalog-generated-at-build-not-committed.md):
  it stays committed, and changes made in parallel merge through `dotnet levee catalog merge`.
- [A hand-written MCP tool](decisions/a-hand-written-mcp-tool.md): an operation, shaped by `BoundInputs` and `Bind`, `Render`,
  `Include` and the policy's `ListsAsync`.
