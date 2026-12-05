---
status: built
release: 0.0.1-alpha.6.8
from: a consumer
---

# Recompute every row (a new engine's value for every root) without flooding the queue or one transaction

Built: `ProcessContext.EachPageAsync`. A process walks the roots a page at a time, each page one step sending an
operation of the app's that reads the roots past a cursor (keyset), enqueues one job per root (`Unique`, on a queue of
its own) in its own transaction, and answers an `IPageQueued<TCursor>`: how many it queued, the next cursor, and whether
it was the last page. A page's write runs once, so a run that ends between pages resumes at its next page and queues
none twice; a page that fails is answered as its failure; one that isn't done and doesn't move its cursor is thrown.

**Why:** every app that keeps a derived value recomputes all of it some day (a new engine, a new policy), and writes the
same two wrong shapes: one operation that reads every row and enqueues them all, a transaction as long as the table; or
a loop that enqueues outside a step, which queues everything again when its run is retried. One operation per page bounds
each transaction to a page, and makes each page a step whose write Levee already keys, so the resume is Levee's, not the
app's bookkeeping. The page stays the app's operation: which rows are still to do, in what order and in which scope is the
domain's, and its own `Unique` jobs and its "still to do" filter are what make a rerun queue nothing new.

The throttle is the queue's workers, not the walk: `QueueOptions.MaxWorkers` bounds how many run at once on each node and
Oxbow's `QueueOptions.RateLimit` how many start per period across them, already configured where the app composes. The
walk applies no backpressure on the backlog: the app's role sees only the jobs its own transaction enqueued, so a page
can't read the queue's depth, and a waiting walk would hold a run (and its timeout) open for nothing. A backlog in
`oxbow_job` is rows, which the queue drains at the rate it's given.
