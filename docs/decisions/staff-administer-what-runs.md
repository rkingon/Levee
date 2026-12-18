---
status: built
release: 0.18.0
from: the maintainer
---

# Staff administer what runs

Built: Levee ships staff's admin operations over what runs, so an AI's MCP client connected as staff runs the admin
the way a back office would: every tenant's jobs listed and inspected, one retried or cancelled
(`levee.jobs.list`, `.inspect`, `.retry`, `.cancel`); a vendor's received deliveries listed and replayed
(`levee.inbound.list`, `.replay`); a tenant's outbound webhook deliveries listed and replayed (`levee.webhooks.list`,
`.replay`); the audit read a bucket and a window at a time (`levee.audit.query`); each drain's place, what it rejected,
and a rejection asked again (`levee.events.drains`, `.rejected`, `.replay`). Each is a platform operation, staff's alone,
read by the access words `levee.jobs.read|write`, `levee.deliveries.read|write`, `levee.audit.read` and
`levee.events.read|write`, a mutation never under a read's word.

Each reaches the runtime through functions the owner's grants give the app's role, which refuse any transaction but the
platform's marked `levee.admin`, a mark Levee's admin operations set around their one call and LEVEE004 refuses to the
app's SQL. What's answered is what a person may see and nothing a model shouldn't read: never a job's arguments, a
delivery's payload, body, vendor key or endpoint path, an error's or a receiver's own words, an audit record's input or
result; codes only Levee's own. A change acts on exactly what staff saw: a job's retry and cancel name the execution
(`attemptedAt`), checked under the row's lock; a webhook's replay names its tenant; an inbound replay names its source and
holds to its window. A retried job or a replayed delivery keeps its row whole, so it runs as whoever enqueued or sent it,
authorized again as it runs, never as staff.

**Why:** the owner wants an app's staff to administer it from any MCP client, and every app ends up writing these same
operations over Levee's own tables, each its own way, with Levee's tables reached by hand or not at all (the runtime role
sees no queued job but its own transaction's, and no drain's cursor). Held where the database can hold it: a retry that
raced a worker, an end decided as staff retried, a write that rolled back.

**Not here:** a job's arguments or an error's text, which may hold what the handler was given: they stay in the row,
read by the owner. Who may connect as staff, and with which words: the staff
connection's own decision.
