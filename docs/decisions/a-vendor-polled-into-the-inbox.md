---
status: built
release: 0.9.0
from: a consumer
---

# A vendor polled on a schedule, once per connection across nodes

Partly superseded by [A poll's cursor bound to its consent, kept when its root leaves the filter](a-poll-cursor-bound-to-its-consent.md):
since 0.22.0 a connection left out by `where` keeps its cursor, and one gone, moved, or under another consent drops it.

A source's connections are polled into the inbox its webhook feeds (`o.PolledBy<TPoll>(every)` beside `ConnectFrom`, or
`o.PollFrom<TRoot>(where)` for a vendor with no webhook), each event kept under the key its webhook's delivery would be,
so what both bring is one delivery. One fan-out per source, as the platform, enqueues a poll per connection; each takes a
lease in a short transaction, reads the vendor as the connection in no transaction (so a billed read is its scope's), then
keeps the page and advances Levee's cursor in one transaction that holds the root, or keeps nothing. A refused poll backs
off; a connection gone, left out or moved is no longer polled, and its cursor dropped.

**Why:** a webhook is missed (a vendor's outage, an endpoint it disabled), and some vendors have none, so apps poll as a
backstop or as their only way in. Each app hand-rolled the periodic job, the fan-out, the cursor, the overlap and the one
reader per connection, and a cursor advanced before its page was kept, or a page kept as a connection since moved, compiled.
Not polled: a connection from settings (`o.Connect`), which has no row to bind and keep a cursor for, and a source named by
its body (`IdentifyByBody`), whose polled event re-encoded would be another delivery.
