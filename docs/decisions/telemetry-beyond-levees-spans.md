---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# Exception text, trace headers and caller baggage beyond the request's span

Built: the spans Levee enlists carry no exception text of Levee's. Levee's own never did (a bug is told by its kind and
code, its detail only in the log under its trace). Oxbow writes the message of the exception a job ended in into its
span's status, as the span is still running, so what Levee hands Oxbow of a failed job is its code and trace alone,
never its message: no listener, made before Levee's or after, ever sees a handler's text there.

Open: an exception of Oxbow's own (its enqueue's, its store's) still writes its message into the status. A listener
Levee makes as Oxbow is registered takes it off as the span stops, which an exporter whose listener was made before it
has already read. Holding it whatever the order is Oxbow's to change at the source.

Built: a vendor is sent no trace context: no `traceparent`, `tracestate` or baggage item, a caller's or the app's.
.NET's own handler writes them into every request an `HttpClient` sends, with no OpenTelemetry SDK in the process;
OpenTelemetry's HttpClient instrumentation writes them from the same handler's events, even under a propagator that
writes nothing; and ASP.NET Core's header propagation copies a caller's onto each request. So the transport a provider's
call goes out on is held as the call first goes out on it, whatever a factory filter put there after Levee's: a
`SocketsHttpHandler` has no such handler (`ActivityHeadersPropagator = null`), an `HttpClientHandler`, whose propagation
is the process's alone, is refused before anything is sent, and the headers are taken off every attempt just before it,
whoever added them. The call is told by Levee's span, in the caller's trace; .NET's own span of each attempt isn't made
for it, as the factory's logs aren't. A transport of the app's own making (a test's fake, a vendor SDK's handler) is
handed the request without them, and what it writes itself is the app's: refusing a transport Levee doesn't know would
refuse the fake an adapter's test sends through. A call under a caller's trace and baggage, to a vendor over a socket,
with each primary handler, a filter that replaces it, OpenTelemetry's instrumentation, and header propagation on an
attempt and its retry, fails a test on any trace header the vendor received.

There's no opt-in, as there's none for a client's address on a request's span: the trace's id would join a third party's
logs, kept under its retention, to the platform's traces. A keyed send carries its key and a billed one its send id,
which the vendor keeps; a lookup carries no id the vendor shares, so a vendor that correlates by a request id of its own
is sent one by a handler of the provider's, as its authentication is.

Held: what an exporter ships of the app's own spans and logs (an exception processor that strips messages), and whether
the app's own code reads a caller's baggage and its own `HttpClient`s pass it on. ASP.NET Core reads a caller's trace
and baggage through the `DistributedContextPropagator` in the host's container, which an app replaces for its requests
alone (one that extracts no baggage), apart from what its `HttpClient`s write by .NET's propagator for the whole process
(`DistributedContextPropagator.Current`) and the OpenTelemetry SDK's configuration, which the app composes ([through
.NET's own APIs](telemetry-through-dotnets-own-apis.md)). Levee reads no baggage and carries none onward: a job keeps
its enqueuer's W3C `traceparent` alone, and a vendor is sent nothing.

**Why:** what Levee starts, hands to what it enlists, or sends, it answers for, whatever exporter the app picks. A
vendor is a third party: the trace's id joins its logs to the platform's, and baggage is whatever a caller or the app
put there. What a caller's baggage means to the app's own code is the app's to decide, and nothing of Levee's reads it;
Levee cuts the trace where its own calls leave, and an adapter's calls are all a provider's
([LEVEE023](../rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)).
