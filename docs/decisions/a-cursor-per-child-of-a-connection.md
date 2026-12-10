---
status: built
release: 0.12.0
from: a consumer
---

# A cursor per child of a connection: an account polled per number, mailbox or channel

Built: `o.PolledPer<TRoot, TChild>(c => c.<RootKey>, c => c.<VendorName>, where)` polls a root's connection per child, each
a row of the app's own under it: its own cursor, lease and back-off (the cursor table keyed by source, namespace and child),
named to the poll as `InboundPoll.Child`. What a child's poll finds is kept in its root's namespace, so a webhook's copy is the
same delivery, and an event id is the connection's across its children. A child is listed only where its owner is its
connection's (its table isolated as Levee isolates one, its row's owner where the root's deliveries are bound) and its model's
own query for it takes the row (its query filters and `where` alike, so leaving `where` out never lists a row the model hides),
held for share and checked again as its page is kept, and swept once it's gone or left out. A poll job names its root, its namespace as
listed and its child, and reads nothing when any of them isn't one now. 0.11.0's poll functions stay, each its connection
whole, so a 0.11.0 Host polls through the schema's upgrade.

**Why:** a consumer's account carries several numbers (or mailboxes, channels), each with its own feed at the vendor; one
cursor per account mixed them, and a number the vendor refused held back the rest. Which children an account has is the
app's (rows it provisioned), so Levee reads them as it reads roots: through the model's own query, its query filters and
`where` alike, for the root a delivery or a poll names as for the rows a fan-out lists, so a row the model hides is no
connection and no child, `where` given or not.

Not taken:
- **Children the poll lists from the vendor on each fan-out:** a vendor read per root per tick, and no rows to hold the set to
  an owner or sweep a cursor by.
- **A parent's root's children kept in its partitions' tables:** a child's owner must be its root's own; an organization's
  line polled per number keeps its numbers at the organization's level.
- **A child's own namespace:** a webhook's delivery of the same event, in its root's namespace, would be another delivery.
