---
status: built
release: 0.0.1-alpha.6.7
from: a consumer
---

# A webhook's delivery kept before it's acknowledged, then processed as the connection

Built: a vendor's source is declared once (`IInboundSource<TRecord>` in a Projection, `AddLeveeInbound` where the app
composes, `MapLeveeWebhook` in the Host): the connection and its secrets read from one lookup, the delivery verified from
its raw body, named from what the signature covers, kept sealed in Levee's inbox with its processing job in one
transaction, and answered 2xx only once that commits. A redelivery is a duplicate for as long as the source's `Retain`.
The delivery is processed after, as the connection: read again and refused if it no longer binds as it did, every send
held to that binding, each write a step whose answer commits with it, a read that decides what follows recorded, its
attempts counted across jobs, and a stranded one given a job again. `IInboundDeliveries` reads and replays them.

**Why:** every app that takes a vendor's callbacks writes this, differently: a signature compared in constant time,
a timestamp's skew, a secret rotated with the old one still valid, an event id deduplicated for longer than the
dispatcher's keys live, and an answer the vendor reads as delivered only once it's durable. Today a webhook runs its
operations inside the request: a burst or a short deadline has the vendor retry, then disable the endpoint, and a caller
held to a parent can't enqueue to defer them. Leaving it out lets each of those compile.

Not taken:
- **Polling and held connections:** polling [built on its own](a-vendor-polled-into-the-inbox.md), a held connection [held](a-vendors-held-connection.md).
- **Registering the webhook with the vendor, and its secret:** the app's, as a provider action declared by what the
  vendor's endpoint does (one that appends a webhook isn't `Acts.Idempotently`).
- **A metric per connection:** connections are unbounded; a connection gone quiet is the app's to watch from its rows.
- **An order across a connection's deliveries:** not promised; a conversation is ordered by the vendor's own sequence.
