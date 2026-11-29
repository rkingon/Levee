---
status: built
release: 0.0.1-alpha.4.1
from: a trial
---

# A request's span names its route, never its path; the scaffold exports

Levee holds every server span of ASP.NET Core's source: `url.path` becomes its `http.route`, goes when no route was
named, and `url.query` and `url.full` go (a query holds a subscription's input). It's an `ActivityListener` of the
process, made as `AddLeveeOperations` registers Levee, told as each span stops. `dotnet levee new`'s Host listens to
Levee's, Oxbow's and ASP.NET Core's sources, exporting over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set (Aspire's service
defaults' shape), so telemetry is on before anyone asks; OpenTelemetry is the app's Host's dependency, never Levee's.

**Why:** `docs/telemetry.md` had apps take ASP.NET Core's spans too, and OpenTelemetry's instrumentation records
`url.path`: on a Projection's route with a token in its path (`GET /links/{token}`), that's the customer's bearer token.
Both of a trial's agents found it and redacted it by hand, differently (one dropped tags in a processor, one
rewrote the path in an enrichment callback); an agent that didn't would send the token to its trace backend. Listeners are
told in the order they were made and an exporter reads a span as it's told, so the one place that holds for every
exporter is a listener made before the container that builds it. It reads only the span (its source's name,
OpenTelemetry's conventions), so it's Levee's core, with no ASP.NET Core type and no OpenTelemetry package, and holds a
host that maps no `/ops` too. It sees the span whatever made or tagged it: OpenTelemetry's replacement when a propagator
picks another parent, and ASP.NET Core's own tags when its switch is off. Its sampling answer is none, and .NET takes
the most any listener asks, so it never makes or records a span an exporter didn't ask for; the cost is ASP.NET Core
asking it per request.

Rejected, each with a case that shipped the token: the host's `DiagnosticListener` (OpenTelemetry's replacement span
isn't the host's activity, and with native tags and no instrumentation no stop event is written); a middleware (misses
what answers before it); an endpoint filter (Levee's routes alone); a processor or enrichment callback (OpenTelemetry's
API, and the app's code to forget). An exporter whose listener exists first (one built by hand before Levee is
registered, automatic instrumentation, an earlier host's) is told first; [telemetry.md](../telemetry.md) names them. No
rule: the span is held with nothing written, so no wrong shape compiles.
