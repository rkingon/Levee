---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# Exception text, trace headers and caller baggage beyond the request's span

Built: the spans Levee enlists carry no exception text. Levee's own never did (a bug is told by its kind and code, its
detail only in the log under its trace); Oxbow's, which wrote an errored job's or a failed enqueue's exception message
into its status, now keep the status's code alone as each stops, by a listener made where Oxbow is registered, before any
exporter, as a request's span is cut. A failed job's text reaching a span of Levee's or Oxbow's fails a test.

Held: what an exporter ships of the app's own spans and logs (an exception processor that strips messages), which trace
headers its HTTP clients propagate to third parties, and whether anything reads a caller's baggage are the
OpenTelemetry SDK's configuration, which the app composes ([through .NET's own APIs](telemetry-through-dotnets-own-apis.md)).
Levee reads no baggage, and a vendor call's span is Levee's, with no header of the caller's.

**Why:** what Levee starts, or enlists, it answers for, whatever exporter the app picks. The rest is the SDK's pipeline,
which Levee doesn't reference: a processor or a propagator of Levee's would take a dependency on the SDK, and choose for
every app what its backend may see.
