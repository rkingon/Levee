---
status: built
release: next
from: the maintainer
---

# A vendor's deliveries as a module of Levee's own

Built ([A module of Levee's own](../modules.md#a-module-of-levees-own)): a vendor's deliveries are the module `Levee.Inbound`
(`inbound`), composed by one reference from the Adapter project that declares the app's context. Its tables keep their names
(`levee_inbound`, `levee_inbound_decision`, `levee_inbound_platform_write`, `levee_inbound_cursor`, `levee_inbound_socket`)
and their rows: its install is the SQL core's upgrade ran until 0.17.0, so it takes over an earlier installation's inbox, its
polls' cursors and its sockets' claims, and its jobs keep their kinds, so work queued before resumes where it was. Its webhook
route is its Host side, `Levee.Inbound.Host`, which a Host maps with `MapLeveeWebhook<TSource>(pattern)` as before, the
route per source the app's to choose. What an app's code names stays in `Levee` (`IInboundSource`, `IInboundHook`,
`InboundOptions`, `InboundSender`, `IInboundPoll`, `IInboundSocket`, `IInboundDeliveries`, `ConnectionInScope`,
`AddLeveeInbound`).

- **What stays core:** the binding a delivery holds its caller to (`Dispatcher.BindToDelivery`, the job's `DeliveryBound`,
  the read cache's key), a guarantee of the pipeline's as joins and quotas are; the proof of how a root's table is isolated
  (`InboundRootIsolation`), which sealed rows, declared isolation and holders read too; the dev replay's signers and its mark.
- **Seams core keeps and the module fills:** its Host side reaches the acceptor through a port of core's, so a Host
  references the Host side alone; `Levee.Testing`'s faked wire and socket drive a poll and a hold through another, so a test
  root composes the module only where its context's project does; a held socket's envelope reaches the inbox through a third.
- **Its start checks are the module's** (`IModuleCheck`): the inbox's shape and grants with the isolation check, each source's
  roots and children at start. A Host with a source and no module, or a webhook mapped with none, doesn't start.
- **Its jobs are the module's:** the workers, and where the process works a queue, the settling, each polled source's fan-out
  and each held source's supervisor, read from the sources however late the app registers them.
- **A root held by holder stays refused at start**, now named as such: binding a delivery to one holder's row is the next step.

Not taken:
- **`AddLeveeInbound` as the module's options** (`o.Inbound(...)`): each source is a registration of its own, generic over its
  hook and record, as it was; a Host registering one without the module is refused at start, naming the reference.
- **The Host side referencing the module:** a Host would take the module's tables through its Host side's reference,
  where every root takes them through the project that declares the context.
- **Core's grants kept for the inbox's functions:** the module records them, and `LeveeSchema.Grants` gives them back after its
  reset, so the app's role holds them only where the module is installed.

**Why:** an app that takes no vendor's deliveries got the inbox's tables, its jobs and its start checks from core all the
same. As a module they come where the app composes it, and an installation's deliveries, cursors and claims carry on.

## Next: a delivery bound to a held root

A root whose table is held by holder (`EnableScopeHolderIsolation`) is refused at start (`InboundRootChecks.RootHeld`) until
a delivery carries its root's holder. What that takes, and where each part lands after this extraction:

- **The inbox's receipt carries the holder** (`InboundSchema`, module): a `bound_holder` column, null for none, so 0.16's
  rows read as unheld; `levee_inbound_hold` compares it with `levee_holder()` as it compares the scope, so a superseded or
  foreign attempt's write rolls back. The accept, poll-accept and socket-accept functions take the holder as a new overload;
  the old signatures stay, binding none, for a 0.16 Host through a rolling deploy, and the module's version rises to 2.
- **The namespace carries the holder** (`PostgresInboundRoots.Bind`, module): `…@scope:{owner}` gains the row's holder, so a
  delivery's dedupe (`(source, namespace, key_kind, event_key)`), a poll's cursor and a socket's claim, each keyed by the
  namespace, are one holder's; a row moved to another holder is another namespace, as a reassigned row is today.
- **The root read in two steps** (`InboundSource.ConnectAsync`, core, and `PostgresInboundRoots.ReadAsync`, module): first,
  reaching every holder (`WorkScope.EveryHolder`), the row's owner and holder alone; then its keys read and opened in a unit
  holding exactly that holder in that scope, under `SealedSlot.PurposesHeldTo(origin, holder)`. Never opened while reaching
  every holder: manage ≠ use (`HeldOpen.Refusal`). The proof (`InboundRootIsolation.ProveAsync`) and the locking rereads
  (`TableAsync`, `LockAsync`, listing and children) prove with `held: true`.
- **The caller holds it** (core): `ConnectionInScope` an `IHeldPrincipal` (public API), its `Holder` the row's, so the
  dispatcher's unit sets `levee.holder` and #294's cache key, idempotency key, audit and job binding follow from
  `HeldBy(principal)`; `InboundBinding` and `DeliveryBound` gain the holder (a nullable job arg, written only when set, so
  queued jobs keep their unique key), and `Dispatcher.HoldToBinding` and `InboundReceipt.Binds` compare it.
- **Children** (`PostgresInboundRoots.ChildrenAsync`/`ChildAsync` and `Fits`, module): a child's table held by holder fits its
  root only under the root's holder; an unheld child under a held root is the scope's, read as today.
- **A held root on a partition-isolated table stays refused** (`InboundAtStartChecks`, module): a held caller acts only in its
  own scope's key (`Dispatcher.HolderRefused`), so a partition's delivery couldn't write into the partition's subscopes. A
  parent's is refused already, as a holder is inside a scope's or a partition's isolation.
- **Proof:** a webhook, a poll and a held socket bound to a held root, processed as its holder; a write into a sibling
  holder's rows refused; the same event id under two holders two deliveries; a 0.16 receipt processed as unheld.
