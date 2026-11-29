---
status: built
release: 0.0.1-alpha.4
from: the maintainer
---

# Telemetry, through .NET's own APIs

Built from `ActivitySource` and `Meter` alone, so no OpenTelemetry package is Levee's dependency; `LeveeTelemetry`
publishes both names (`"Levee"`). One observation per call (a send, a subscription's open, a stream's recheck) holds who
refused it (the access policy or which admission), whether the handler ran, the idempotency claim and the transaction's
outcome; its span and its metric are written from it alone as it ends. No rule. See [telemetry.md](../telemetry.md).

**Why:** Every app wires an exporter, and an agent debugging one needs the dispatcher's decisions in the trace, not in
its code; alpha.5's analytics reads the same record instead of the dispatcher. A refusal is no error: the span's status
follows the failure model, so only a bug (`internal`) is `Error`, and an error rate counts the platform's bugs, not
callers told no. A lost commit is `unknown`: the unit of work says so when COMMIT was sent and nothing confirmed it (no
answer, or a FATAL, which a backend terminated while it waits on a synchronous replica sends after committing locally),
and the caller's answer stays transient, so alpha.3's [idempotency key](idempotency-keys-for-retryable-writes.md) is
what resolves it. The unit of work tells the observation its own transaction as the server answered COMMIT, the one
source: committed on the connection, so nothing runs between the answer and the telling, in one round trip with a
statement before COMMIT, since Postgres answers COMMIT in an aborted transaction with ROLLBACK and no error. Callers had
forgotten to tell it (an admission's unit), and EF's commit callbacks ran after the answer inside the same call, so EF
transaction interceptors, as EF runs them, are refused; work after a commit is a job. A listener's failure is logged and
never the call's, and every decision on a call comes before it's told. Each call is its own: a call sent from a handler
runs its policy and admissions as no operation, so an effect is held to the operation whose handler made it.

The metric is one histogram in seconds whose count is the outcomes, as OpenTelemetry's request durations are, rather
than a second counter saying the same; every dimension comes from the catalog (an undeclared code is `_OTHER`), never a
subject, scope key or id. Its meter is static, like the shipped `Dispatcher.Source`, since a per-container
`IMeterFactory` would bring `Microsoft.Extensions.Diagnostics` into the core. Kinds are named as the problem names them,
so a trace and a problem read alike; `error.type` is Levee's `internal`, the exception itself staying in the log under
the trace. A job's traceparent is kept in Levee's envelope beside the input, outside its unique key (two traces'
enqueues are one job, and an alpha.3 job keys as before); its span links to the enqueuer rather than continuing its
trace, OpenTelemetry's messaging default, since a job runs at least once and maybe much later. A process's run is a span
of its own, linked the same way, its steps beneath it. The demo, an admission refusal in the sample read back from the
problem's trace alone, is an integration test: the sample has no host, and an Aspire AppHost would be a project with no
role. No rule, because an app's own spans are its own, and nothing an app writes against Levee's telemetry compiles
wrong in a way the build could hold. A subscription's close and a stream's failure mid-way, unobserved here, are
alpha.5's product events (`subscription.close`, [product analytics](product-analytics-first-party.md)).
