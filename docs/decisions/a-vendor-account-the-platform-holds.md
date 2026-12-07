---
status: built
release: 0.0.1-alpha.6.9
from: a consumer
---

# A webhook from a vendor account the platform itself holds (its CMS), processed through the inbox

Built: `InboundBinding.Platform(namespace)`, its caller a `SystemPrincipal` made where the app composes. Its deliveries
are kept, answered and processed as any other, as the system at no tenant's level, so the hook sends only `Platform` or
`Unscoped` operations: one in a tenant's scope is refused `scope.violation`, whatever the policy lets the system do, and
one at a parent's level `scope.caller`, since the system is held to no parent. The database holds each write to the same,
as the system. A connection bound to the platform whose caller isn't the system is the app's bug, thrown as it's
accepted; one whose caller has stopped being the system by the time its delivery is processed is refused
`inbound.binding_changed`. Only the platform lists and replays them.

**Why:** a binding was a tenant's scope or an organization's parent, so a vendor account no tenant holds had nowhere to
bind, and every send from its deliveries was refused; such an app went back to a hand-written route, with no inbox,
duplicate or replay. The binding holds the level an operation runs at, not the rows its handler reaches: a `Platform`
operation reaches every tenant's, as it does from anywhere.

Not taken:
- **A delivery's caller carried through its hook and its streams:** [built since](a-deliverys-caller-through-its-hook-and-its-streams.md).
- **A tenant's write from its deliveries:** [built since](a-platforms-delivery-handed-to-one-partition.md), handed to one
  partition the app's routing chose.
- **The jobs it enqueues held to the binding as they run:** each is held to the platform's level as it's enqueued, and
  runs after as any platform or unscoped job does, as a tenant binding's job runs as that tenant's.
