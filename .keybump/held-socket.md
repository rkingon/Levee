---
bump: minor
---

## Upgrading
- **Hold a socket only once every process that works its source's delivery queue runs 0.11.0:** the owner upgrades the
  schema and grants, then those processes, then the Host that holds the source. A worker from before 0.11.0 takes a
  socket's delivery for a webhook's, and settles it `inbound.binding_changed` where its connection has no webhook key.

## Levee
- **A vendor's socket held open, by one node at a time:** `o.HoldFrom<TRoot>(where)` and `o.HeldBy<TPort>(term, queue)` on
  `AddLeveeInbound`, `TPort` a port of the app's over `IInboundSocket`, marked `[Port(RunsLong = true)]`, whose adapter
  connects with the connection's credential (`ICredentialHandover`), hands each envelope to `InboundSocket.AcceptAsync`,
  acknowledged only once it's kept, and reconnects until its term ends. A supervisor starts, replaces and succeeds holders,
  each a long step on the holders' own queue, and sweeps claims no root names. Registration refuses a socket from settings,
  one named by its body's hash, a port not marked to run long, a term outside a minute to a day, and a holders' queue any
  source delivers on; a Host whose socket port isn't bound, or whose root is isolated under a parent, doesn't start
  ([decision](docs/decisions/a-vendors-socket-held-for-a-term.md)).
- **A held socket's long step is handed its own connection's credential alone:** asking for another's is refused.

## Levee.EntityFrameworkCore
- **The inbox holds a socket's term:** its claim's end of term (`held_until`), no lease live past it, a fence its
  credential's read holds, and the supervisor's due holders and sweep; an inbox from before it doesn't start a Host with a
  held source.

## Levee.Oxbow
- **A held socket's supervisor and holders:** a periodic job per held source on its delivery queue, and a job per
  connection's term on its holders' queue, alive by its long step's heartbeat.

## Levee.Testing
- **`VendorSocket`:** a vendor's push socket faked on loopback, for an app's socket adapter's test: started alone
  (`VendorSocket.StartAsync`) for its Host's holders to run on their own, or registered (`services.AddLeveeVendorSocket()`)
  for a test to hold a connection's term itself (`HoldAsync`), playing the vendor on each connection the adapter opens.

## Levee.Analyzers
- **LEVEE142** holds `IInboundSocket` as it holds a port marked to run long: never held or called outside a long step.

## Docs
- [A vendor's deliveries](docs/inbound.md#a-held-socket) shows a socket held open, and [Testing](docs/testing.md) its fake.
