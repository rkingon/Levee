---
bump: minor
---

## Upgrading
- **The inbound module's schema is 2:** the owner's deploy step installs it as it does every release
  (`LeveeSchema.Modules(LeveeComposition.Modules)`, then the grants), adding `bound_holder` to the inbox with every row kept;
  a delivery from before is bound to no holder and processed as it was. The accepts a Host from before calls stay, binding
  none, through a rolling deploy ([deploying](docs/deploying.md#from-016-to-017)).
- **Holding an existing root's table by holder is a step of its own:** once every Host runs this release, run the migration
  (`EnableScopeHolderIsolation`), then restart every Host, which proves each root's table as it starts
  ([a vendor's delivery bound to a held root](docs/decisions/a-vendors-delivery-bound-to-a-held-root.md);
  [from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).

## Levee
- **`ConnectionInScope` is an `IHeldPrincipal`:** its `Holder` is its root's row's (blank for none), so a delivery to an agent's
  own connection runs as that agent: its writes, kept reads, keys, audit and jobs are the agent's.
- **A `Connect` from settings whose caller holds a holder** is refused before anything's kept: only a root's row names one.

## Levee.Inbound
- **A root held by holder** (`EnableScopeHolderIsolation` over `EnableScopeIsolation`) is a connection like any other: each
  delivery, poll cursor and socket claim is its row's holder's, the same event id for two agents two deliveries, its keys
  opened only as that holder, and a row given to another agent another connection. `IInboundDeliveries` lists and replays a
  held delivery to its holder, or an operation reaching every holder, alone. A row given back to an agent it had before is that
  agent's connection again; a different account is a new row. A held root over a partition's isolation doesn't start.

## Levee.Testing
- **`InboundCallers.InScope(source, table, connection, scope, holder)`:** a held connection's caller, for a test of the
  operations its deliveries send.

## Docs
- **[An agent's own connection](docs/inbound.md#an-agents-own-connection)** in the inbound guide.
