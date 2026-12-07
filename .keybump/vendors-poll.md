---
bump: minor
---

## Upgrading
- **A source's hook is `IInboundHook<TRecord>`, which `IInboundSource<TRecord>` extends:** `DeliverAsync` moved there, so a source compiles as it did; code that names `IInboundSource<TRecord>.DeliverAsync` explicitly names `IInboundHook<TRecord>.DeliverAsync`. A source polled needs the owner's schema upgrade (`LeveeSchema.Upgrade`) and the runtime role's grants again; a Host with a polled source over an inbox from before 0.9.0 doesn't start.

## Levee
- **A vendor polled into the inbox:** `o.PolledBy<TPoll>(every)` beside `ConnectFrom`, or `o.PollFrom<TRoot>(where)` for a vendor with no webhook (its source an `IInboundHook<TRecord>` alone); `IInboundPoll<TRecord>.PollAsync(poll, ct)` reads the connection's events since `poll.Cursor` with `poll.ReadAsync(read)`, as the connection, and answers an `InboundPage<TRecord>` of `InboundPolled<TRecord>(eventId, record)` and the next cursor. Each event is kept under its webhook's key, so what both bring is one delivery ([guide](docs/inbound.md#polled), [decision](docs/decisions/a-vendor-polled-into-the-inbox.md)).
- **Refused as a source is registered:** a poll from `Connect` or of an `IdentifyByBody` source, a poll of another record, one every less than a second, a `PollFrom` with no poll, a hook alone that takes webhooks, and a connection named twice; `MapLeveeWebhook` refuses a source that takes no webhook, and a poll's read that writes is refused.

## Levee.EntityFrameworkCore
- **`levee_inbound_cursor`:** each polled connection's cursor and lease, by source and owner's namespace, reached through Levee's functions alone; a delivery records the way it came in (`via`, `webhook` or `poll`). A poll's page is kept, and its cursor advanced, in one transaction that holds the root for share, or none of it is.

## Levee.Oxbow
- **A fan-out per polled source** (`levee_inbound_poll:<source>`, every `every`, on the source's queue), enqueueing one connection's poll at a time.
