---
status: open
release: 0.8.0
from: a consumer
---

# A vendor polled on a schedule, once per connection across nodes

Slotted into 0.9.0, now that the webhook inbox it feeds is built: a source's connections polled into the same inbox,
under the same event keys, so a delivery a webhook dropped is found by the poll and one it didn't is a duplicate. One
periodic job per source fans out a job per connection, each held to one reader by a lock of the connection's, its
cursor Levee's and advanced only from the one it read. The vendor's read is an operation as the connection, so a billed
read is recorded in its scope.

**Why:** a webhook is missed (a vendor's outage, an endpoint it disabled), and some vendors have none, so apps poll as a
backstop or as their only way in. Today that's a periodic job and a fan-out of the app's own, with its cursor, its
overlap and its one reader per connection each hand-rolled. Its design is settled once the inbox it feeds is built.
