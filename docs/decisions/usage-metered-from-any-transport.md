---
status: built
release: 0.23.0
from: the maintainer
---

# Usage metered from any transport, not just Levee.Http's sends

Built: an adapter declares its meters (`[Meter("assistant.tokens.input", "{token}")]`, `Recorded = true` for a durable row)
and reports what a vendor counted through `IUsage.RecordAsync(meter, quantity, ct)`, a `decimal` in its own unit, its
calculations its own. Levee attributes each report to the call running, as `provider.attempt` is: an operation's handler (a
job's), a process's step or long step, under its operation, scope, holder, subject, entry and credential; a report outside
any is refused. Every report is a `usage` product event and the `levee.usage` metric, by meter, unit, operation and entry; a
recorded meter's is a row committed in a transaction of its own beside the operation (or, for a step, held to its run) before
it's observed, read back with `IUsageRecords` in the operation's own transaction and scope, and summed exactly by
`TotalsAsync`. LEVEE145 holds the meters to adapter-side classes and a name the build sees to the class reporting it; the
catalog lists them, and `diff` holds a meter removed or its unit changed as breaking
([Usage an adapter meters](../providers.md#usage-an-adapter-meters)).

**Why:** a port whose adapter isn't `Levee.Http` (a CLI, a gRPC or WebSocket sidecar, a voice pipeline) was invisible to
Levee's metering, so every app counted its tokens per tenant by hand, naming the tenant from the adapter, where nothing held
it to the call that ran. Who a report is for is the dispatcher's to know, as it is for a vendor's send; what was counted is
the adapter's.

**After a trial (Chassis, 0.23's feed):** a record now says whose it is (its holder as the call held it, its entry and its
subject's kind beside its scope, operation and subject), and `TotalsByHolderAsync` sums by holder too, so what each agent
cost is one call; a total per day stays one `TotalsAsync` per window, a bucketed read being the app's to want. A report its
store didn't record is logged (the meter, the operation, the entry and the error's code, never whom), counted on
`levee.usage.unrecorded`, and, while the store fails, Degraded in readiness, so discarding `RecordAsync`'s result is
supported: an agent that acted doesn't fail its turn over metering, and an adapter that can't log loses nothing. The
record's columns were amended in place, `levee_usage` being unreleased. Reading back observed `usage` events in a test is
[Levee.Testing's capture](observed-events-captured-in-a-test.md).

**Instead of:** unifying `Levee.Http`'s sends onto the seam, left as they are (`provider.attempt`, a billed send's record);
and a meter declared on the port, which is the application's need and says nothing of a vendor's units.
