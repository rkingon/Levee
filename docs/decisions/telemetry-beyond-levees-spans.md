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

Held: what an exporter ships of the app's own spans and logs (an exception processor that strips messages), which trace
headers its HTTP clients propagate to third parties, and whether anything reads a caller's baggage are the
OpenTelemetry SDK's configuration, which the app composes ([through .NET's own APIs](telemetry-through-dotnets-own-apis.md)).
Levee reads no baggage, and a vendor call's span is Levee's, with no header of the caller's.

**Why:** what Levee starts, or hands to what it enlists, it answers for, whatever exporter the app picks. The rest is
the SDK's pipeline, which Levee doesn't reference: a processor or a propagator of Levee's would take a dependency on the
SDK, and choose for every app what its backend may see.
