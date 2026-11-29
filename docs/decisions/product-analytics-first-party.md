---
status: built
release: 0.0.1-alpha.5
from: the maintainer
---

# Product analytics, first-party

Every dispatched operation is a product event, with nothing tracked by hand, delivered redacted to the app's drains
(`IEventDrain`); Levee knows nothing downstream: no funnels, destinations, identity resolution or consent. Committed
writes are read from the audit, which the write's own transaction keeps; what leaves no row (reads, refusals, failures,
cancels, a stream's opening and close) is observed in the process, best effort, its losses counted. Drains run on Oxbow,
one periodic job each, reading past their own cursors below the oldest running transaction, as a role of their own. See
[Product events](../events.md).

**Why:** An emit from a handler is what didn't reliably fire, and a sync of the tables (reverse ETL) never sees the states
between two reads, so the guaranteed half comes from a log written in the write's own transaction: ten updates are ten
records are ten events, a rollback sends nothing, and a drain added later backfills by its cursor. No outbox, and no job
per event per drain: either would add a write to every write, and a delivered job replays nothing. The audit gains what
an event needs as facts of when it happened (its result, how the caller was established, the entry point, the trace, the
release that wrote it as the event's schema version, the transaction), added by a column's definition, so no record from
before is rewritten: history is immutable. The transaction's id isn't commit order, so each aggregate's events carry its
version before and after, and a consumer orders an aggregate by that chain. A declared event is a record, never a name
and a bag of properties ([LEVEE119](a-string-named-track.md)); `[Secret]` is `"[secret]"` in an event as in the audit, one
redaction everywhere. How a caller was established is a closed set (`CredentialKind`), so it means the same in every app,
and a job's is its enqueuer's, kept with the job.
