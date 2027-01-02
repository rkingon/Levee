---
bump: minor
---

## Upgrading
- **Each module keeping partitions' rows is installed again before any partition is ended:** the Tool's
  `LeveeSchema.Modules(LeveeComposition.Modules)` brings Levee.ApiAccess to 6, Levee.Inbound to 5, Levee.Invitations to 7,
  Levee.Plans to 2 and Levee.Webhooks to 4, then Levee's grants. Until then an ending refuses, changing nothing, naming the
  module and the fix, and a Host of this release refuses to start on the module's older version.

## Levee.ApiAccess
- **A partition ended revokes its API keys and registered clients, every scope's**, and is refused (`scope.partition_held`)
  while a credential receipt for one is open, which only the staff who asked may cancel
  ([A partition ended](docs/security.md#a-partition-ended)).
- **Nothing is issued into an ended partition:** a key or a client issued in its write after `EndAsync`, and one the platform
  issues, revokes, changes or redeems a receipt for there, is refused `scope.ended`; one begun before the ending commits first
  and is revoked by it.

## Levee.Invitations
- **A partition ended revokes its pending invitations**, and an invitation to it, or its acceptance, is refused
  `scope.ended`, its own write's after `EndAsync` included.

## Levee.Webhooks
- **A partition ended retires its endpoints and ends each delivery still to send unsent**, its outcome `scope.ended`: a
  claimed one opens nothing after, one on the wire finishes and records nothing after, and a replay, the tenant's or staff's,
  is refused. A subscription after `EndAsync` in the same write is refused.

## Levee.Inbound
- **A partition ended settles each delivery still to process `refused`, code `scope.ended`**: a running job's writes are
  refused and its settle answered quietly, a delivery loaded or handed to the partition after is settled the same, and a
  replay is refused. A vendor's delivery for an ended partition is answered as declined and kept nowhere, and its polls and
  held sockets stop; `replayable` is false for an ended partition's.

## Levee.Plans
- **A partition ended removes its plan, flags and settings**, refused while a row of another table references one, and the
  platform's `SetPlanAsync`, `SetFlagAsync` and `SetSettingsAsync` for it are refused `scope.ended`.
