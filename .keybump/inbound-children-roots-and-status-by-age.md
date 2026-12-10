---
bump: minor
---

## Upgrading
- **A Host that polls needs the schema's 0.12.0 inbox** (a cursor per child of a connection): run `LeveeSchema.Upgrade`,
  then the grants, before it starts; 0.11.0's poll functions stay, so a 0.11.0 Host polls through the upgrade.
- **A source's roots, or the children it polls per, change as a deploy of their own:** every Host running the source switches
  together, or the source's queue isn't worked across it. A Host on the older configuration sweeps a new root's or child's
  cursor (read again from the start, what's kept answered as duplicates while the inbox keeps them) and spends a new root's
  deliveries' attempts (replayable).

## Levee
- **`o.PolledPer<TRoot, TChild>(c => c.<RootKey>, c => c.<VendorName>, where, age)`:** a connection polled per child of its
  own (a number, a mailbox, a channel), each its own cursor, lease and back-off, named to the poll as `InboundPoll.Child`;
  a child is polled only where its owner is its connection's, and what it finds is kept in the connection's namespace
  ([decision](docs/decisions/a-cursor-per-child-of-a-connection.md)).
- **One source over several roots,** each named (`o.ConnectFrom<TRoot, TKey>("<root>", ...)`, `o.PollFrom<TRoot>("<root>", where)`),
  told to the hook and the poll as `InboundDelivery.Root` and `InboundPoll.Root`; a kept delivery is processed against the
  root its namespace names, and a poll job names its root and namespace
  ([decision](docs/decisions/one-source-over-several-root-types.md)).
- **`o.PolledBy<TPoll>(InboundCadence.ByAge((until, every), ...))`:** each sent item's status polled by its age until it
  settles, its status written by the hook through the inbox
  ([decision](docs/decisions/a-sent-items-status-polled-by-its-age.md)).
- **A root polled alone whose table seals nothing is read:** its schema resolved where Postgres finds its name, not only
  where a sealed column's is.

## Levee.AspNetCore
- **`MapLeveeWebhook<TSource>(pattern, root)`:** a route per root of a source over several; a route naming none, for a source
  with several roots that take webhooks, stops the app as it's mapped.

## Levee.Testing
- **`VendorWire.PollAsync(source, connection, root, child, ct)`:** one poll of a named root's connection, or one of its children.

## Docs
- **A parent-bound delivery writing into a partition's subscopes,** held by a test through the real delivery path
  ([decision](docs/decisions/a-parent-bound-delivery-writing-into-a-partitions-subscopes.md)).
