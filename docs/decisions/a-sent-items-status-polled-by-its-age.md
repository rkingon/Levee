---
status: built
release: 0.12.0
from: a consumer
---

# A status poll per sent item, tracked with its vendor by its age

Built: each item the app sent is a child of its connection with an age
(`o.PolledPer<TRoot, TItem>(i => i.<RootKey>, i => i.<VendorId>, where: i => !i.<Settled>, age: i => i.<SentAt>)`), polled on
`InboundCadence.ByAge((until, every), ...)`: often while it's young, less as it ages, not at all past its last age or once
settled. The poll stays a read, answering a changed status as an event and the status as its cursor; the status is written
by the hook through `send.WriteAsync`, held to the connection's binding, kept once per step and retried with the delivery's
attempts. The next poll is due by the item's age as its page is kept, and a refusal backs off from that step.

**Why:** a consumer tracks each text's delivery status with its vendor, often at first and rarely after; every app wrote the
age schedule, the per-item cursor and the write by hand, and a poll that wrote its own status had no step to keep it once.

Not taken:
- **The poll writing the status itself:** a second write path beside the hook's, with a once-per-status key Levee would keep
  outside the inbox; through the inbox it's listed, replayed and retried as every delivery is.
- **Levee ordering statuses:** each status is a delivery of its own, and a page's run at once, so an earlier one may land
  after a later; the item's aggregate keeps the later, as its transition is the app's. A status whose write lost the race to
  another is retried, reading what won ([a delivery that lost a race](a-delivery-that-lost-a-race-is-retried.md)).
