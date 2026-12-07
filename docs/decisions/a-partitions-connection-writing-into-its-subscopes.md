---
status: built
release: 0.10.0
from: a consumer
---

# A project-bound poll or webhook writing into its Live subscope

Built: a connection whose root's table is isolated by partition (`EnableScopePartitionIsolation`) is bound to the partition,
not to its key alone. Its deliveries and polls send into any of the partition's scopes, the bare key or a subscope, and
Levee holds them there: the dispatcher refuses another partition, every scope, no one's scope and a parent's level
(`scope.violation`), and the database refuses a write the binding doesn't admit. The hook names the subscope per operation
(`WorkScope.Partitioned(delivery.Partition, "live")`, read from `InboundDelivery.Partition` or `InboundPoll.Partition`);
which subscope is "Live" is the app's meaning. The inbox keeps the partition binding apart from a scope's
(`bound_partition`), so acceptance, a poll's page, processing, a replay and the inbox's listing each read it as the
partition. A delivery kept bound to the partition's own key before 0.10.0 is processed as it was accepted: in that key
alone. The namespace (`…@scope:<partition>`) is unchanged, so a vendor's retry of an earlier event is still its duplicate
and a poll's cursor carries over.

**Why:** a partition's root is every subscope's row (a tenant's live and test modes share it), so binding its deliveries to
the partition's key alone made the shape every partitioned app needs, a vendor's event written into the mode it belongs to,
a `scope.violation`. Who decides the subscope is the app's choice; which partition it is the root's isolation's, so Levee
holds that.

Not taken:
- **The subscope named on `ConnectFrom` (`subscope: "live"`):** it would bind every delivery to one mode, when one vendor
  event may belong to either (a test-mode payment beside a live one); the hook names it from the record, or records it with
  `DecideAsync` so a retry names the same.
- **A new caller for a partition's connection:** `ConnectionInScope`, its scope the partition, keeps every access policy that
  grants it by `Source`, and a `CallerScoped` operation keeps running in the partition's own key.
- **An app's `Connect` binding a partition:** none has asked; it binds a scope, a parent or the platform, as before.
- **A partition's deliveries listed and replayed from one subscope alone:** they're the partition's, as its connection is, and
  a member of the partition is one in every subscope; any scope of the partition lists them (never a payload) and replays one,
  which processes it as the vendor's retry would.
- **Old and new inbox functions side by side through a rolling upgrade:** an older worker reads no partition binding, so
  it would refuse what a newer acceptor keeps whatever the functions; the inbox changes as it did in 0.0.1-alpha.6.9 and
  0.9.0, the schema then every Host that accepts or processes deliveries.

Not yet:
- **A job a delivery enqueues held to the delivery's binding:** the enqueue is held to the partition, but the job runs as
  the connection's caller restored afresh, without the binding, so what its handler sends or enqueues next is held by the
  access policy alone.
- **The poll hook held as the delivery hook is:** `DeliverAsync` runs under a guard that refuses a Composition service it
  calls sending as a principal of its own; `PollAsync` doesn't yet, so such a send from the poll hook isn't held to the
  partition.
