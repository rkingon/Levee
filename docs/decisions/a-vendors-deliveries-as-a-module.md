---
status: built
release: 0.17.0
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
- **A root held by holder** was refused at start, named as such, until a delivery carried its holder:
  [a vendor's delivery bound to a held root](a-vendors-delivery-bound-to-a-held-root.md) built it.

Not taken:
- **`AddLeveeInbound` as the module's options** (`o.Inbound(...)`): each source is a registration of its own, generic over its
  hook and record, as it was; a Host registering one without the module is refused at start, naming the reference.
- **The Host side referencing the module:** a Host would take the module's tables through its Host side's reference,
  where every root takes them through the project that declares the context.
- **Core's grants kept for the inbox's functions:** the module records them, and `LeveeSchema.Grants` gives them back after its
  reset, so the app's role holds them only where the module is installed.

**Why:** an app that takes no vendor's deliveries got the inbox's tables, its jobs and its start checks from core all the
same. As a module they come where the app composes it, and an installation's deliveries, cursors and claims carry on.

## Since: a delivery bound to a held root

Built in [a vendor's delivery bound to a held root](a-vendors-delivery-bound-to-a-held-root.md), as this extraction left each part:
the receipt's holder and the accepts' overloads in the module's schema (version 2), the namespace in its roots, the root read in
two steps across core and the module, the caller an `IHeldPrincipal` and the binding's holder in core, and a held root over a
partition's table refused by the module's start check.
