---
bump: major
---

## Upgrading
- **Run `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`), then the grants:** the inbox keeps a delivery bound
  to a partition apart from one bound to a scope (`bound_partition`), and `levee_inbound_accept` and
  `levee_inbound_poll_accept` take it; it records where a platform's delivery was handed (`handed_to`) and which wrote at
  the platform's level. A Host with an inbound source over an inbox from before 0.10.0 doesn't start, and one of 0.9.x
  over the upgraded inbox answers every webhook 503 (the vendor retries) and polls nothing, so upgrade every Host that
  accepts or processes deliveries with it; one an older worker refused `inbound.binding_changed` in between is replayed
  with `IInboundDeliveries.ReplayAsync`.
- **A connection whose root's table is isolated by partition (`EnableScopePartitionIsolation`) now sends into any scope of
  its partition,** where it sent into the partition's own key alone: the access policy still grants each operation, and
  Levee still refuses another partition. A delivery kept before the upgrade is processed as it was accepted, in the
  partition's own key.

## Levee
- **`InboundDelivery.Partition` and `InboundPoll.Partition`:** the partition a connection's root is bound to, so the hook
  names the subscope it writes into, `WorkScope.Partitioned(delivery.Partition, "live")`, and a poll's read the one it's
  billed in. See [Three levels](docs/inbound.md#three-levels).
- **A `[Cached]` read keys a delivery's caller by the binding it's held to:** one held to a partition's own key isn't
  answered what one held to the whole partition read.

## Levee.EntityFrameworkCore
- **A partition's root binds its deliveries and polls to the partition:** `ConnectionInScope`, its scope the partition,
  runs in the bare key or any subscope; the dispatcher refuses another partition, every scope, no one's and a parent's
  level `scope.violation`, and `levee_inbound_hold` refuses a write outside the partition. A scope of the partition lists
  and replays its deliveries.
