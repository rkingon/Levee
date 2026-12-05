---
status: declined
release: 0.0.1-alpha.6.8
from: a consumer
---

# Keep a value derived from an aggregate: its stamp, when it's stale, and its recompute (a household's forecast)

Declined: Levee doesn't keep the value, its stamp or its staleness. The app keeps them in a table of its own, append-only
(`MakeAppendOnly`), written to [the guide's pattern](../derived.md), with the three pieces Levee adds: a write held to the
root it only read (`IReadVersionedOperation<TId>`), a job's own timeout (`JobOptions.Timeout`,
`ProcessContext.HeartbeatAsync`), and a backfill a page at a time (`ProcessContext.EachPageAsync`).

**Why:** what a value depends on, what its fingerprint holds (the root's inputs, an engine, a policy, a market's data) and
what stale means (shown marked, hidden, recomputed on read) are the domain's, and differ from one value to the next even
in one app. Kept by Levee, each would be a declaration that says what the code already says, and drifts from it.
Tracking what a value reads automatically (the members a recompute touched, the rows its query read) is implicit: no
build can check it, and a value that reads one more member than was tracked is stale with nothing to say so. What every
such app gets wrong is narrower, and wrong code compiles without it: a slow recompute landing over a newer one, a long
one killed at the node's timeout, and a backfill that floods the queue or holds one transaction over every row. Those
three are Levee's; the rest is a page of the app's code.
