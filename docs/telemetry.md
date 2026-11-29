# Telemetry

Levee writes what the dispatcher observes as spans and a metric, through .NET's own `ActivitySource` and `Meter`. No
OpenTelemetry package is a dependency of Levee's: an app's exporter subscribes by name, and the same spans go to Aspire's
dashboard on a laptop and to a product's own backend in production.

`dotnet levee new` writes the exporter into the app's Host, so a new app has telemetry before anyone asks for it:

```csharp
// Host: OpenTelemetry's SDK (OpenTelemetry.Extensions.Hosting, .Instrumentation.AspNetCore, .Exporter.OpenTelemetryProtocol)
var telemetry = builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(LeveeTelemetry.ActivitySourceName, "Oxbow").AddAspNetCoreInstrumentation())
    .WithMetrics(m => m.AddMeter(LeveeTelemetry.MeterName, "Oxbow").AddAspNetCoreInstrumentation());
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    telemetry.UseOtlpExporter();   // Aspire's dashboard, or the product's collector
}
```

ASP.NET Core's spans are subscribed too: a problem's `trace` is its request's, and Levee's span is that request's child.
An app with Aspire's service defaults has this already, but for the two `Add*` calls naming Levee.

## A request's span

A request's span holds what Levee's own spans hold: what the platform decided, never a value the caller sent or who they
are. A path holds what's the caller's (a link's token in a Projection's `GET /shared/{token}`, an id), a query holds a
subscription's input, and OpenTelemetry's ASP.NET Core instrumentation (as ASP.NET Core does itself, with its
`Microsoft.AspNetCore.Hosting.SuppressActivityOpenTelemetryData` switch off) records both, the user agent and the Host
header too. So in a Levee app every server span of ASP.NET Core's source, on Levee's routes and the app's own alike, ends
with these attributes and no others:

| Attribute | What it says |
|---|---|
| `http.route` | The route template that answered (`/shared/{token}`); none when no route was named. |
| `url.path` | The same template, for a backend that reads the path; none when no route was named. |
| `http.request.method` | The method, or `_OTHER` for one HTTP doesn't know (the caller's text, `http.request.method_original`, goes). |
| `http.response.status_code`, `error.type` | How it ended. |
| `url.scheme`, `network.protocol.version` | `http` or `https`, and the HTTP version (`2`). Another scheme, one a caller chose over HTTP/2 when Kestrel's `AllowAlternateSchemes` is on, goes. |

Everything else goes as the span stops, whoever wrote it: `url.query` and `url.full`, `client.address` and
`network.peer.address` (the caller's IP), `user_agent.original` (the caller's text), `server.address` and `server.port`
(the Host header, which can name a tenant), a header the instrumentation was asked to record, an enrichment callback's
tag, and a handler's own tag on the request's span, under any other name. Its status still says whether it failed, never why: a description goes.
It's an allowlist, so what a later release of the instrumentation records goes too. The app writes nothing for it: no
processor stripping tags, no enrichment callback. ASP.NET Core's metric, `http.server.request.duration`, is by route already.

The allowlist is of names: a value the app writes under one of them (an enrichment callback setting `error.type` to an
exception's message) is kept as written, so leave them to the instrumentation. What the app wants said about a request
goes on a span of its own, a child of the request's, held to Levee's rule by the app: no subject, id or input. A client's address for abuse or rate limiting is the proxy's and the access log's to keep,
under their own retention, not a trace's. What the listener doesn't take back: an exception event (the
instrumentation's `RecordException`, off unless asked for), whose message can quote input, since .NET has no way to
remove an event (the exception is already in the log under the trace); baggage, which no exporter ships unless told to;
and the caller's `tracestate`, which OTLP exports with every span of the trace, the request's and Levee's alike: it's
the trace's propagation context, which a vendor's own tracing reads, not an attribute. ASP.NET Core's
request logs name the path at `Information` (`Microsoft.AspNetCore.Hosting`); the scaffold keeps `Microsoft.AspNetCore` at
`Warning`.

It's a listener of the process, made as `AddLeveeOperations` registers Levee: a span stopping is told to listeners in the
order they were registered, and an exporter reads the span as it's told, so this one is registered before the container that
builds the exporter. It holds whatever the pipeline did (a middleware that answered first, a throw, a failure answered again) and
OpenTelemetry's own replacement span too (a propagator that chose another parent). An exporter whose listener exists before Levee is
registered is told first and ships what it read: a `TracerProvider` built by hand at the top of `Program.cs`, automatic
instrumentation loaded before the app starts, or an earlier host's exporter in the same process. Build it from the
container, as `AddOpenTelemetry()` does, in a process that has none before.

## Spans

One span per call, named by the operation, a child of whatever is current (the request, a job's attempt), from the moment
its contract is found: input refused as it's read, or a scope that can't be read, is a call too.

- an operation sent, by a client, the host or a job (`levee.call`: `send`);
- a subscription opened, as it's scoped, authorized and admitted (`open`);
- a stream checked again while it runs (`recheck`), named `notes.watch recheck`.

A vendor's call through `Levee.Http` is a span of the same source, under its operation's, with an event per attempt
([providers.md](providers.md)). Its operation is the one whose handler is running, a subscription's as its handler makes
each item: a call's own admissions and policy run as no operation, as does a policy a handler asks alone (a job's enqueue),
so an operation sent from inside another's handler never counts as that handler's until its own runs. That holds from
before its span starts until after it stops, so a listener told of either never sees the sender's operation.

What's told to an app's listeners never changes a call: one that throws as it's told a span started or stopped, or a
measurement, is logged as a warning, and the call ends as it would have, its result decided first. Levee's histogram is
made at its first measurement, not with the types every call needs, so one that throws as the meter publishes it is
logged, that measurement skipped, and nothing else is touched: `Dispatcher.Source` and every call go on.

One listener failure is .NET's to hold, not Levee's: an `ActivityListener` whose `ShouldListenTo` throws breaks making any
`ActivitySource` in the process, Levee's `Dispatcher.Source` among them (shipped public API, made as the dispatcher's type
is), and every library's alike. Keep `ShouldListenTo` to a comparison of the source's name.

| Attribute | What it says |
|---|---|
| `levee.operation` | The operation's name in the catalog. |
| `levee.call` | `send`, `open` or `recheck`. |
| `levee.scope.kind` | `scoped`, `unscoped` or `platform`: where it ran, never whose scope it was. |
| `levee.refused_by` | `access_policy` or `admission`, when one refused it before its handler. |
| `levee.access_policy`, `levee.admission` | The type that refused it: which admission, of every one registered. |
| `levee.handler.ran` | Whether the handler ran (a send's). False for a refusal, a scope or key that didn't hold, a handler that couldn't be built, and a repeat answered from its key. |
| `levee.idempotency.claim` | `claimed`, `kept` (answered with the first result), `replayed` or `mismatch`, for a write sent with a key. |
| `levee.transaction.outcome` | `committed`, `rolled_back` or `unknown`, as the store confirmed it to the unit of work; absent when no transaction opened. An opening or recheck whose admissions read in a transaction of their own reports it: `rolled_back`, since a read has nothing to commit. |
| `levee.error.kind`, `levee.error.code` | A failure's kind (as the problem names it: `forbidden`, `notFound`) and code. |
| `error.type` | `internal`, for a bug alone. |

A refusal adds an event as it happens, `levee.access.refused` or `levee.admission.refused`, with the refusing type, kind
and code. No span or event names a subject, a scope key, an id or an input: what a trace holds is shipped and kept
elsewhere, so it holds none of it.

**A refusal is not an error.** The status follows the failure model's line: a refusal, a validation failure, a conflict, any
outcome the domain expects, leaves the status unset, its kind and code in the attributes. Only a bug (`internal`: a handler,
policy or admission that threw) is `Error`. A dashboard's error rate is then the platform's bugs, not its callers being told
no.

**A lost commit is unknown, not guessed.** The unit of work tells the observation what its transaction did, as the store
answers it; no caller reports it. `committed` is the store's answer to COMMIT, taken on the connection itself: EF's
interceptors and diagnostics would run after that answer, inside the same call, so one failing there could make a durable
commit look rolled back ([postgres.md](postgres.md)). An ERROR answered to COMMIT (a deferred constraint, a serialization
failure) is `rolled_back`, confirmed, and so is a transaction the store had already aborted: Postgres answers COMMIT there
with ROLLBACK and no error, so the statement before COMMIT in the same round trip asks, and is refused (a statement failed
and its handler carried on; the caller is answered `internal`, a bug). No answer (a connection that broke or timed out
mid-COMMIT), or one that ends the session, is `unknown`: a backend terminated as it waits on a synchronous replica has
committed locally and says so only in a FATAL. The caller is answered as before, `store.unavailable` and transient, so a
retry under the same idempotency key learns which it was: its first result, if it committed, or a first run, if it didn't.

## The metric

`levee.operation.duration`, a histogram in seconds, from the call's dispatch to its outcome (the caller waits for the
`IOperationOutcome` recorders, so they're in it), with OpenTelemetry's advised boundaries for a request's duration. Its
count is the outcomes: by `levee.operation`, `levee.call`, `levee.transaction.outcome`, `levee.error.kind`,
`levee.error.code` and `error.type`. Every one is bounded by the catalog: a code is one the operation, Levee or a refusal
declares, or `_OTHER` (a code built at run time stays on its span, and in the log that names it undeclared); a kind is one
of `ErrorKind`'s, since no `Error` holds another (`Error.Of` refuses a number cast to one). Nothing that grows with callers
is ever a dimension.

## Jobs and processes

A job carries the trace that enqueued it: W3C's `traceparent`, kept in Levee's job envelope beside the operation's input,
never in it (the input is the domain's language; a trace is infrastructure). The job's span links to the enqueuing span
rather than continuing its trace, as OpenTelemetry's messaging conventions do by default: a job runs at least once, maybe
long after, each attempt under the worker's own context, and as the request's children its retries would stretch a trace
that ended when the request did. The link is how a backend shows "enqueued by". The trace is no part of a unique job's
key, so the same work enqueued from two requests is still one job.

A process's run is a span of its own, named by its input's type and linked to the operation that started it; every step
it sends is a child of the run.

Oxbow's own spans (`oxbow.insert`, `oxbow.work`) sit around Levee's when the app subscribes to `"Oxbow"` too.

## With Aspire

Aspire is the recommended local experience, and optional: nothing in Levee depends on it. With an AppHost, its dashboard
receives every resource's OTLP; without one, the dashboard runs alone:

```sh
docker run --rm -it -p 18888:18888 -p 4317:18889 mcr.microsoft.com/dotnet/aspire-dashboard   # prints a login URL
OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317 dotnet run --project src/Acme.Billing.Host
```

An agent reads a trace with the Aspire CLI, from the trace id a problem quotes:

```sh
aspire otel spans --trace-id <trace> --format Json                                   # an AppHost's dashboard
aspire otel spans --dashboard-url <login url> --trace-id <trace> --format Json       # a dashboard on its own
```

## Why the handler never ran

The sample holds one note per tenant on its plan: an admission, since it reads the tenant's notes in the operation's own
transaction.

```csharp
[Refuses("notes.quota")]
internal sealed class NotesQuota(SampleDbContext db) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        operation is CreateNote && await db.Set<Note>().AnyAsync(ct)
            ? Error.Forbidden("notes.quota", "The plan holds one note: delete one, or upgrade.")
            : null;
}
```

A tenant's second `POST /ops/notes.create` is refused, and the caller holds nothing but the problem:

```json
{ "status": 403, "code": "notes.quota", "kind": "forbidden", "detail": "The plan holds one note: delete one, or upgrade.", "trace": "4bf92f3577b34da6a3ce929d0e0e4736", "...": "" }
```

That trace, as a collector holds it (attributes, events and parents; the request's own attributes left out):

```json
[
  { "name": "Microsoft.AspNetCore.Hosting.HttpRequestIn", "spanId": "6b67fe86eaa57f42", "parentSpanId": null, "status": "Unset" },
  {
    "name": "notes.create", "source": "Levee", "spanId": "88309898a8160da1", "parentSpanId": "6b67fe86eaa57f42", "status": "Unset",
    "attributes": {
      "levee.operation": "notes.create", "levee.call": "send", "levee.scope.kind": "scoped",
      "levee.refused_by": "admission", "levee.admission": "Levee.IntegrationTests.NotesQuota",
      "levee.handler.ran": false, "levee.transaction.outcome": "rolled_back",
      "levee.error.kind": "forbidden", "levee.error.code": "notes.quota"
    },
    "events": [ { "name": "levee.admission.refused", "attributes": { "levee.admission": "Levee.IntegrationTests.NotesQuota", "levee.error.kind": "forbidden", "levee.error.code": "notes.quota" } } ]
  }
]
```

From that alone, with no code and no logs: the request reached `notes.create`, the `NotesQuota` admission refused it with
`notes.quota`, so the handler never ran, and the transaction the admission read in rolled back with nothing written. The
status is unset because nothing broke: the platform told a caller no, as it's meant to.

The sample has no host of its own (its tests compose it), so the demo is the integration test
`The_trace_a_problem_quotes_says_on_its_own_why_the_handler_never_ran`: it serves the sample over `/ops` with a listener
standing in for the exporter, takes the trace from the problem, and prints that trace's spans as above:

```sh
dotnet test tests/Levee.IntegrationTests --filter "FullyQualifiedName~handler_never_ran" --logger "console;verbosity=detailed"
```

## What's next

The observation each span and the metric are written from (who refused, whether the handler ran, the transaction's
outcome) is what alpha.5's product analytics reads too: one event per dispatched call. A subscription's close isn't
observed or logged today; a stream's failure mid-way is logged under the request's trace. Both become observations with
alpha.5.

<!-- guide: pending -->
