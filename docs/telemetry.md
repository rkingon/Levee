# Telemetry

## Levee decides

Levee emits a span for every operation sent, subscription opened, stream rechecked and process run, one histogram of how
each call ended, counts of what an operator watches beside it, and a log of each bug under its trace, through .NET's own `ActivitySource` and `Meter`, with nothing for
the app to instrument. A trace is shipped and kept under another store's retention, so Levee's own spans and metric carry
only what it decided (no body, input, subject, scope key or id), and ASP.NET Core's server spans keep only what can't
name a caller ([A request's span](#a-requests-span)); what the app writes there itself is the app's to keep clean.

## You write

An exporter, subscribed to Levee's names. `dotnet levee new` writes this into the app's Host (with the packages
`OpenTelemetry.Extensions.Hosting`, `.Instrumentation.AspNetCore` and `.Exporter.OpenTelemetryProtocol`), so a new app
has telemetry before anyone asks for it:

<!-- snippet: telemetry-exporter -->
```csharp
var telemetry = builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(LeveeTelemetry.ActivitySourceName, "Oxbow").AddAspNetCoreInstrumentation())
    .WithMetrics(m => m.AddMeter(LeveeTelemetry.MeterName, "Oxbow").AddAspNetCoreInstrumentation());
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    telemetry.UseOtlpExporter(); // Aspire's dashboard, or the product's collector
}
```
<!-- end-snippet -->

No OpenTelemetry package is a dependency of Levee's: the exporter subscribes by name (`"Levee"` for both), and the same
spans go to Aspire's dashboard on a laptop and to the product's backend in production. ASP.NET Core's spans are
subscribed too, so a problem's `trace` is its request's and Levee's span is that request's child. An app with Aspire's
service defaults has all of this but the two `Add*` calls naming Levee. Oxbow's spans (`oxbow.insert`, `oxbow.work`) sit
around Levee's when `"Oxbow"` is subscribed.

ASP.NET Core's request logs name the path at `Information` (`Microsoft.AspNetCore.Hosting`), so the scaffold's
`appsettings.json` keeps them at `Warning`:

```json
{ "Logging": { "LogLevel": { "Default": "Information", "Microsoft.AspNetCore": "Warning" } } }
```

## A request's span

A path holds what's the caller's (a link's token in `GET /shared/{token}`, an id), a query holds a subscription's input,
and OpenTelemetry's ASP.NET Core instrumentation records both, the user agent and the Host header too, as ASP.NET Core
does itself with its `Microsoft.AspNetCore.Hosting.SuppressActivityOpenTelemetryData` switch off. So in a Levee app every
server span of ASP.NET Core's source, on Levee's routes and the app's own alike, in a Host (`AddLevee`, which
`AddLeveeOperations` calls) and a Web (`AddLeveeWeb`) alike, ends with these attributes and no others:

| Attribute | What it says |
|---|---|
| `http.route` | The route template that answered (`/shared/{token}`); none when no route was named. |
| `url.path` | The same template, for a backend that reads the path; none when no route was named. |
| `http.request.method` | The method, or `_OTHER` for one HTTP doesn't know (the caller's text, `http.request.method_original`, goes). |
| `http.response.status_code`, `error.type` | How it ended. |
| `url.scheme`, `network.protocol.version` | `http` or `https`, and the HTTP version. Another scheme (a caller's own over HTTP/2, when Kestrel's `AllowAlternateSchemes` is on) goes. |

Everything else goes as the span stops, whoever wrote it: `url.query` and `url.full`, `client.address` and
`network.peer.address` (the caller's IP), `user_agent.original`, `server.address` and `server.port` (the Host header,
which can name a tenant), a header the instrumentation was asked to record, an enrichment callback's tag, and a
handler's own tag on the request's span. Its status still says whether it failed, never why: a description goes. It's an
allowlist, so what a later release of the instrumentation records goes too. ASP.NET Core's metric,
`http.server.request.duration`, is by route already.

The allowlist is of names: a value the app writes under one of them (an enrichment callback setting `error.type` to an
exception's message) is kept as written. What the listener doesn't take back: an exception event (the instrumentation's
`RecordException`, off unless asked for), since .NET can't remove an event; baggage, which no exporter ships unless told
to; and the caller's `tracestate`, the trace's propagation context, which OTLP exports with every span of the trace.
Neither, nor the trace's id, reaches a vendor ([Vendor calls](providers.md#logs-and-events)), and a job keeps W3C's
`traceparent` alone (the trace's id, the enqueuing span's and its flags).

The cut is a listener of the process, made as `AddLeveeOperations` registers Levee. Listeners are told a span stopped in
the order they were registered, and an exporter reads the span as it's told, so Levee's is registered before the
container that builds the exporter. It holds whatever answered (a middleware that answered first, a throw) and
OpenTelemetry's own replacement span (a propagator that chose another parent). An exporter whose listener exists before
Levee is registered is told first and ships what it read: a `TracerProvider` built by hand at the top of `Program.cs`,
automatic instrumentation loaded before the app starts, or an earlier host's exporter in the same process. Build it from
the container, as `AddOpenTelemetry()` does.

## Operation spans

One span per call, named by the operation, a child of whatever is current (the request, a job's attempt), from the moment
its contract is found: input refused as it's read, or a scope that can't be read, is a call too.

| Attribute | What it says |
|---|---|
| `levee.operation` | The operation's name in the catalog. |
| `levee.call` | `send` (by a client, the host or a job), `open` (a subscription, as it's scoped, authorized and admitted) or `recheck` (a stream checked again while it runs, named `notes.watch recheck`). |
| `levee.scope.kind` | `scoped`, `unscoped` or `platform`: where it ran, never whose scope it was. |
| `levee.client` | The third-party client that acted, a member's or staff's ([connectors](sign-in.md#third-party-clients)): on a read as on a write, where the audit keeps it for a write alone. |
| `levee.refused_by` | `access_policy` or `admission`, when one refused it before its handler. |
| `levee.access_policy`, `levee.admission` | The type that refused it: which admission, of every one registered. |
| `levee.handler.ran` | A send's: false for a refusal, a scope or key that didn't hold, a handler that couldn't be built, and a repeat answered from its key. |
| `levee.idempotency.claim` | `claimed`, `kept` (answered with the first result), `replayed` or `mismatch`, for a write sent with a key. |
| `levee.read_cache` | A `[Cached]` read's: `hit` (answered what was kept, its handler not run) or `miss`; absent for a read nothing keeps. |
| `levee.transaction.outcome` | `committed`, `rolled_back` or `unknown`, as the store confirmed it; absent when no transaction opened. Admissions that read in a transaction of their own as a subscription opens or rechecks report `rolled_back`. |
| `levee.error.kind`, `levee.error.code` | A failure's kind (as the problem names it: `forbidden`, `notFound`) and code. |
| `error.type` | `internal`, for a bug alone. |

A refusal adds an event as it happens, `levee.access.refused` or `levee.admission.refused`, with the refusing type, kind
and code.

**A refusal is not an error.** A refusal, a validation failure, a conflict, any outcome the domain expects, leaves the
status unset, its kind and code in the attributes. Only a bug (`internal`: a handler, policy or admission that threw) is
`Error`, and its exception is logged once under the trace. A dashboard's error rate is the platform's bugs, not its
callers being told no.

**A lost commit is unknown, not guessed.** The unit of work tells the observation what the store answered to COMMIT,
taken on the connection itself, so nothing that runs after the answer can make a durable commit look rolled back. An
ERROR answered to COMMIT, or a transaction the store had already aborted, is `rolled_back`; no answer, or one that ends
the session, is `unknown`. The caller is answered `store.unavailable`, transient, so a retry under the same idempotency
key learns which it was ([postgres.md](postgres.md)).

A vendor's call through `Levee.Http` is a client span of the same source, `<provider> <action>`, under its operation's,
with a `levee.provider.attempt` event per attempt, and the vendor is sent no trace context
([providers.md](providers.md#logs-and-events)). Its operation is the one whose handler is running: a call's own
admissions and policy run as no operation, so an operation sent from inside another's handler never counts as that
handler's. A stream's close has no span of its own (it's an observed product event,
`subscription.close`); a stream's failure mid-way is logged under its request's trace.

What's told to an app's listeners never changes a call: one that throws as it's told a span started or stopped, or a
measurement, is logged as a warning, and the call ends as it would have, its result decided first.

## The metric

`levee.operation.duration`, a histogram in seconds, from the call's dispatch to its outcome (the `IOperationOutcome`
recorders included, since the caller waits for them), with OpenTelemetry's advised boundaries for a request's duration.
Its count is the outcomes, by `levee.operation`, `levee.call`, `levee.entry` (how the call came: `http`, `mcp`, `assistant`, `app`,
`job`, `process`, `operation` for one sent from another's handler, `subscription`, `check`), `levee.transaction.outcome`,
`levee.error.kind`, `levee.error.code` and `error.type`; a `[Cached]` read's that looked for a kept result carries
`levee.read_cache` too (`hit`, or `miss` with `levee.handler.ran`). Every one is bounded by the catalog: a code is one the operation, Levee or a refusal
declares, or `_OTHER` (a code built at run time stays on its span, and in the log that names it undeclared); a kind is
one of `ErrorKind`'s. Nothing that grows with callers is ever a dimension. It's recorded while the call's span is
current, so an exemplar can point at its trace (as sampling and exemplar collection allow).

## Jobs and processes

A job carries the trace that enqueued it: W3C's `traceparent`, kept in Levee's job envelope beside the operation's input,
never in it, and nothing else of the trace's (no `tracestate`, no baggage). The job's span links to the enqueuing span
rather than continuing its trace, as OpenTelemetry's messaging conventions do by default: a job runs at least once,
maybe long after, each attempt under the worker's own context, and as the request's children its retries would stretch
a trace that ended when the request did. The link is how a backend shows "enqueued by". The trace is no part of a unique
job's key, so the same work enqueued from two requests is one job.

Oxbow's own spans, which Levee enlists, tell a failure as Levee's do: as each stops, its status keeps its code and loses
the exception's text Oxbow wrote there (an operation's refusal, a constraint quoting the value it refused), as a
request's span does.

A process's run is a span of its own, named by its input's type (`levee.process` its full name) and linked to the
operation that started it; every step it sends is a child of the run.

### The queue's metrics

Oxbow's meter, `"Oxbow"`, which the exporter above subscribes to, measures the queue itself:

| Instrument | Type | Tags | What it says |
|---|---|---|---|
| `oxbow.jobs.inserted` | counter, `{job}` | none | Jobs inserted; a unique job's duplicate isn't one. |
| `oxbow.jobs.attempts` | counter, `{attempt}` | `queue`, `kind`, `outcome` | Attempts by how each ended: `completed`, `snoozed`, `interrupted`, `cancelled`, `discarded` or `errored`. |
| `oxbow.job.duration` | histogram, `s` | `queue`, `kind`, `outcome` | How long an attempt ran. |
| `oxbow.job.queue_wait` | histogram, `s` | `queue`, `kind` | From when a job was due to when an attempt started: how far behind a queue is. |
| `oxbow.queue.depth` | gauge, `{job}` | `queue`, `state` | Jobs by queue and state, published by the elected leader every ten seconds. |

Every operation's job is one Oxbow kind (`levee_operation`, `levee_operation_sealed`) and every process another
(`levee_process`, `levee_process_sealed`), so `kind` says which of those an attempt was, never which operation:
an operation's own outcome is Levee's metric, `levee.operation.duration`, whose calls a job sends are counted with every
other. A queue's backlog is `oxbow.queue.depth` in `available` and `retryable`; a run cancelled at its timeout is a
`discarded` attempt on its last attempt, an `errored` one otherwise.

## Why the handler never ran

The sample holds one note per tenant on its plan: an admission, `NotesQuota`, that reads the tenant's notes in the
operation's own transaction and refuses a second with `notes.quota`. A tenant's second `POST /ops/notes.create` is
refused, and the caller holds nothing but the problem:

```json
{ "status": 403, "code": "notes.quota", "kind": "forbidden", "detail": "The plan holds one note: delete one, or upgrade.", "trace": "4bf92f3577b34da6a3ce929d0e0e4736", "...": "" }
```

That trace, as a collector holds it (the request's own attributes left out):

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
status is unset because nothing broke.

The demo is the integration test `The_trace_a_problem_quotes_says_on_its_own_why_the_handler_never_ran`: it serves the
sample over `/ops` with a listener standing in for the exporter, takes the trace from the problem, and prints its spans:

```sh
dotnet test tests/Levee.IntegrationTests --filter "FullyQualifiedName~handler_never_ran" --logger "console;verbosity=detailed"
```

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

## Product events

Every dispatched call is also a product event, from one of two sources: a committed write's is read from its audit
record, and every other call's is observed, from the same observation its span and the metric are written from
([Product events](events.md)).

## What an operator watches

What every operator asks of a Host as it runs, each on the meter the exporter already subscribes to, with nothing for the
app to write. Each tag is a name the app declares (an operation, a quota, a provider and its action) or one of a fixed
set; a tenant, a caller, a connection, a key or an input is never one.

| Asks | Instrument | Tags | What it says |
|---|---|---|---|
| Operations by outcome | `levee.operation.duration` (histogram, `s`) | [above](#the-metric) | Its count: each call by how it came and how it ended. A bug is `error.type` `internal`; a refusal is its code, and no error. |
| Jobs failing | `levee.operation.duration` with `levee.entry` `job` | as above | The operation calls a job sent and how each ended, its discard's included: which operation's runs fail. How the attempt itself ended (Oxbow's `errored`, `snoozed`, `discarded`, `cancelled`), and a run that never reached its operation (a deadline passed), is Oxbow's `oxbow.jobs.attempts`. |
| Jobs waiting | `oxbow.queue.depth`, `oxbow.job.queue_wait` | `queue`, `state` / `kind` | [The queue's metrics](#the-queues-metrics): its backlog and how far behind it runs. |
| Quota pressure | `levee.quota.calls` (counter, `{call}`) | `levee.quota`, `levee.operation`, `levee.quota.outcome` | Each take of a quota: `counted`, `exceeded` (answered `quota.exceeded`), `uncounted` (a read let through, as it declares `WhenUncounted = Uncounted.Allow`), or `failed` (the store couldn't count it, and the call failed). A write's take its rollback gives back stays `counted`: it was taken. |
| Kept reads' hits and fills | `levee.operation.duration`'s `levee.read_cache` | `hit`, `miss` | A `hit` answered what was kept, its handler not run, a waiter on another caller's fill included; a `miss` found nothing usable, and is a fill's attempt where `levee.handler.ran` is true: refused, or reading beyond its partition, it hands the store nothing. |
| What the read cache took | `levee.read_cache.writes` (counter, `{write}`) | `levee.operation`, `levee.read_cache.write` | Each fill's result handed to the store, what a fill attempt kept: `stored`, or `failed` where the store threw (logged, the read stands). That it's still there when asked is the store's. |
| Billed sends | `levee.billed.sends` (counter, `{send}`) | `levee.provider`, `levee.provider.action`, `levee.billed.outcome`, `levee.billed.reached` | Each billed send's end as Levee.Http hands it to its record: `answered`, `failed` or `unsent`, and whether the vendor may have received it. A send whose process stopped before its end measures nothing, and its record reads `Unknown`; the invoice's own account is [`IBilledSends`](providers.md#a-send-the-vendor-bills-for). |
| Metered usage | `levee.usage` (counter, in each meter's unit) | `levee.meter`, `levee.meter.unit`, `levee.operation`, `levee.entry` | What adapters reported of each declared meter (`IUsage`), summed by meter: a sum across meters adds tokens to dollars. A recorded meter's report counts once its record commits. Never a scope, holder or subject, which grow with callers; a tenant's own usage is [`IUsageRecords`](providers.md#usage-an-adapter-meters) or the `usage` product event. |
| Metered usage | `levee.usage.unrecorded` (counter, `{report}`) | `levee.meter`, `levee.meter.unit`, `levee.operation`, `levee.entry`, `error.type` | A recorded meter's reports that weren't recorded, or couldn't be confirmed recorded (`store.unavailable`, or the step's caller refused its scope), each logged as a warning too, so an adapter that discards `RecordAsync`'s result loses nothing an operator needs. While the store fails, readiness's `Levee: recorded usage` is Degraded. |

A count is told as it's decided, under the call's span where there is one, so an exemplar can point at its trace. Like
every measurement, one a listener throws on is logged and the call goes on as it would have.

## A Host's readiness

What a Host's readiness probe found is logged, never a span or the metric: ASP.NET Core's health checks log each check
that isn't healthy, by name, with its reason (a role that doesn't reach the database, a producer stopped, the queue's
leader absent), at Warning for Degraded and Error for Unhealthy. What each check asks is in
[a Host's health](deploying.md#a-hosts-health).

## What holds it

- **No rule:** the app writes nothing against Levee's telemetry that could compile wrong. ASP.NET Core's server spans
  are cut to the allowlist as they stop; Levee's own spans are written only with the attributes above, from what the
  dispatcher decided. Neither has anything for the app to write or forget.
- **No startup or run-time check:** none of the [startup checks](reference/startup-checks.md) or
  [run-time checks](reference/run-time-checks.md) is this area's.
- **Tests:** `ServerSpanTests` exports through OpenTelemetry's SDK as the scaffold wires it, and as OpenTelemetry's
  replacement span, ASP.NET Core's native tags and a host with no `/ops`, and fails if any exported span holds a value the
  request carried or an attribute outside the allowlist. `TelemetryTests` in `Levee.Tests` holds each attribute, the
  status of a refusal and of a bug, and a metric tagged only with declared codes; `MeasureTests` moves each measure
  through a failure and its recovery (a handler's bug, a quota's store, a read cache refusing a write), and a listener
  that throws on a count changes no decision; `KeptReadFillTests` reads one fill and its waiters as hits, and
  `ProviderTests` a billed send lost mid-wire, then one answered. In `Levee.IntegrationTests`, the transaction's outcome
  as Postgres answers COMMIT, a job's and a process's links, a job that keeps none of its enqueuer's baggage or
  `tracestate`, a retried job's calls measured as a job's (failed, then recovered), a quota the database stops counting
  and counts again, the demo above, and that no failed job's text reaches a span of Levee's or Oxbow's.
  `VendorTraceTests` sends a vendor over a socket a call under a caller's trace and baggage, from `/ops` with header
  propagation on an attempt and its retry, with each primary handler, a factory filter that replaces it, and
  OpenTelemetry's HttpClient instrumentation, and fails on any trace header it received.

## Your choice

The exporter and the backend (OTLP, any exporter of OpenTelemetry's, or none: without one, spans aren't shipped), how traces
are sampled (Levee's listener asks for nothing, so the app's sampler decides), log levels, and the app's own spans. What
the app wants said about a request goes on a span of its own, a child of the request's, held by the app to Levee's rule:
no subject, id or input. What a request's span holds, Levee's attribute names, the metric's dimensions and what counts as
an error aren't the app's: there's no opt-in for a client's address, which is the proxy's and the access log's to keep,
under their own retention.

## Not here

- [A listener whose `ShouldListenTo` throws](decisions/listener-failure-is-dotnets.md): .NET's to hold; keep
  `ShouldListenTo` to a comparison of the source's name.
- [Client addresses on the request's span](decisions/request-span-attribute-allowlist.md): no opt-in; read them where the
  proxy and the access log keep them.
- [Exception text, trace headers and baggage beyond Levee's spans](decisions/telemetry-beyond-levees-spans.md): what the
  exporter ships and what the app's own calls pass on are the app's; Levee's spans and those it enlists carry no
  exception text, and a vendor is sent no trace.
