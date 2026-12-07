---
status: built
release: 0.10.0
from: a consumer
---

# A platform-bound poll or webhook writing into the project it routed to

Built: `InboundSender.HandToAsync(partition)`. A delivery bound to the platform (a vendor account no tenant holds, one
short code or polled inbox every project shares) routes at the platform's level, then hands itself to the one partition
the app's routing chose; from there everything it sends runs in that partition's own key or one of its subscopes, the
operation's input naming which, as the system still. The handoff is recorded on the delivery by the attempt that makes
it, before anything is sent there, so every later attempt and a replay hand it to the same partition, and one naming
another ends the delivery refused `inbound.handed_elsewhere`. A delivery writes at the platform's level or in its one
partition, never both: the database holds each write to the one the delivery was handed to, and refuses a handoff after
a platform write, or a platform write after a handoff. Once handed, a job isn't enqueued and a process isn't started,
since either would run later where nothing holds it to the partition. Which partition, and which of its subscopes, are the
app's; that the delivery stays there is Levee's.

**Why:** a vendor account the platform holds was held to no tenant's scope, so the shape every texting app needs, one
number every project shares, each text written into the project it belongs to, was a `scope.violation`. Writing into
tenants as the platform would reach every tenant's rows with nothing but the app's routing to hold it; handed to one
partition, the delivery reaches that partition and none other, as work handed from a parent to one of its partitions does.

Not taken:
- **A partition per operation, as a parent's caller names one:** that caller is held to its parent by the database, which
  pins the partition under it; the platform has no parent to hold it to, so the delivery is held to one partition instead.
- **The handed partition listing or replaying the delivery:** the connection is the platform's vendor account, and its
  payload may carry more than the partition's (a number's other conversations); the platform lists and replays it, and a
  replay keeps the partition it was handed to.
- **A job's run carrying the handoff:** a job runs later as whoever the app restores, where nothing holds it to the
  partition, so it's refused as it's enqueued, as a parent's caller's is.
- **A caller of its own for the handed delivery** (a partition's connection principal): the caller is the platform's vendor
  account, the system, whose subject the inbox holds every write to; the binding, not a new principal, holds the partition.
- **A delivery accepted before 0.10.0 handed after the upgrade:** what it wrote before left no trace of where (a replay
  resets its attempts, not its committed steps), so it's taken to have written at the platform's level and is handed nowhere.
- **A stream a handler keeps open past its own call:** a handoff waits for no send of the hook's, and none starts during one;
  an enumerator a handler leaks past its call is outside every hold Levee has, its transaction's and its scope's alike.
