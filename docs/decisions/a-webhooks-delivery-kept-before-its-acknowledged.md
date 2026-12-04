---
status: open
release: 0.0.1-alpha.6.7
from: a consumer
---

# A webhook's delivery kept before it's acknowledged, then processed as the connection

Open, building in this release: a vendor's source is declared where the app composes (the verification material and
the binding for a connection, the event's key from what the signature covers), its delivery verified from its raw body
and kept in Levee's inbox, its processing queued in the same transaction, and answered 2xx only once that commits. A
redelivery is a duplicate for as long as the app keeps it. The delivery is processed after, as the connection, by a
hook that sends through the pipeline: a write is a step whose result commits in the write's own transaction, a read
that decides what follows is recorded, and every send is held to the binding the delivery was accepted under.

**Why:** every app that takes a vendor's callbacks writes this, differently: a signature compared in constant time,
a timestamp's skew, a secret rotated with the old one still valid, an event id deduplicated for longer than the
dispatcher's keys live, and an answer the vendor reads as delivered only once it's durable. Today a webhook runs its
operations inside the request: a burst or a short deadline has the vendor retry, then disable the endpoint, and a caller
held to a parent can't enqueue to defer them. Leaving it out lets each of those compile.
