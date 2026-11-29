---
status: built
release: 0.0.1-alpha.4.2
from: a trial
---

# A request's span holds only what's bounded and names no caller: an allowlist

The same listener cuts every server span of the source to an allowlist as it stops: `http.route`, `url.path` (the
route), `http.request.method`, `http.response.status_code`, `error.type`, `url.scheme` (`http` or `https` alone: Kestrel
takes a caller's own scheme over HTTP/2 with `AllowAlternateSchemes`) and `network.protocol.version`, each bounded by
the app's routes and types or by HTTP as the instrumentation writes them; a status's description goes, as Levee's own
spans never set one. No opt-in for client addresses.

**Why:** alpha.4.1 took the path's value off ASP.NET Core's server spans ([the route, never the
path](request-span-names-its-route.md)) but left the rest of what the caller sends or that identifies them:
`client.address` (an IP, personal data), `user_agent.original` (their text), `server.address` and `server.port` (the
Host header, which can name a tenant), `http.request.method_original`, and whatever an enrichment callback or a handler
adds. The trial's spec said nothing personal reaches the operator's backend; its agent read Levee's hook and still wrote
a processor keeping five tags, and one that trusted the hook would have shipped the IP and the user agent. An allowlist,
not a denylist: the instrumentation adds attributes across releases (its gRPC support records the client's address) and
an app's callbacks add their own, and a denylist ships whatever it hasn't named yet. The allowlist is of names, not
values: an app that writes its own value under a kept name (an enrichment callback setting `error.type` to a message)
keeps it, which telemetry.md says; checking each value's shape would be a second copy of the instrumentation's
conventions to drift. The cost is that whatever else the app writes on the request's span goes, an enrichment callback's
tag included: what an app wants said about a request goes on a span of its own, as Levee's are, and it keeps that one
clean.

No opt-in for client addresses: an operator countering abuse reads them where they're kept for it, the proxy's and the
access log's, under their own retention, and a trace shipped to a vendor and kept for search is the wrong store; a knob
would be the one line an agent copies. Not held, and said in [telemetry.md](../telemetry.md): an exception event the app
turns on (`RecordException`), since .NET can't remove an event; baggage, which exporters don't ship; and `tracestate`,
which OTLP does ship, on every span of the trace: it's propagation context a vendor's tracing reads, and clearing it as
the request's span stops would leave it on the children already exported. No rule, as before: nothing is written, so no
wrong shape compiles.
