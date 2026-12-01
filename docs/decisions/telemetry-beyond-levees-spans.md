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

Built: a vendor is sent no trace context. .NET's own handler writes the current trace into every request an `HttpClient`
sends (`traceparent`, `tracestate` and each baggage item, a caller's among them, as ASP.NET Core read them from its
request), with no OpenTelemetry SDK in the process, and OpenTelemetry's HttpClient instrumentation writes them from the
same handler's events, even under a propagator that writes nothing. So a provider's primary `SocketsHttpHandler` has
none (`ActivityHeadersPropagator = null`), set after the app's own configuration of it, and a primary
`HttpClientHandler`, whose propagation is the process's alone, is refused. The call is told by Levee's span, in the
caller's trace; .NET's own span of each attempt isn't made for it, as the factory's logs aren't. There's no opt-in: a
call is found at the vendor by its id or its key, which Levee's log of each attempt and the vendor's own both hold. A
call made under a caller's trace and baggage, to a vendor over a socket, with each primary handler and with the
instrumentation, fails a test on any trace header the vendor received.

Held: what an exporter ships of the app's own spans and logs (an exception processor that strips messages), and whether
the app's own code and `HttpClient`s read and pass on a caller's baggage, are .NET's propagator for the whole process
(`DistributedContextPropagator.Current`) and the OpenTelemetry SDK's configuration, which the app composes
([through .NET's own APIs](telemetry-through-dotnets-own-apis.md)). Levee reads no baggage and carries none onward: a job
keeps its enqueuer's `traceparent` alone, and a vendor is sent nothing.

**Why:** what Levee starts, hands to what it enlists, or sends, it answers for, whatever exporter the app picks. A
vendor is a third party: the trace's id joins its logs to the platform's, and baggage is whatever a caller or the app put
there. A caller's trace and baggage arrive through the one propagator every `HttpClient` of the app's uses too, so
dropping them there would choose for the app's own calls; Levee cuts them where its own calls leave, and an adapter's
calls are all a provider's ([LEVEE023](../rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)).
