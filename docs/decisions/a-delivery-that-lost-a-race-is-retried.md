---
status: built
release: next
from: a trial
---

# A delivery refused because another delivery of the same aggregate committed first

Built: a delivery whose hook's write lost a race to another delivery is retried with the delivery's attempts, as a failure
that may pass is, and its fresh run reads what won. That covers `store.stale` (the aggregate changed since the write read
it) and `conflict` (the store refused a duplicate of a unique key the other delivery created first). A `conflict` the app
declares under a code of its own, and `store.constraint`, still end the delivery refused.

**Why:** a page's deliveries run at once on the Host's workers, and so do a webhook's. Three statuses of one sent item, or
two first texts from one sender, are writes to one aggregate together. Each loser was refused for good, so a status never
reached the item, or a received text was dropped, though a fresh call would have read the winner and succeeded
([Concurrency, case by case](../aggregates.md#concurrency-case-by-case)). Both codes are Levee's own, made only by the store
when a write meets another, so a retry never repeats a refusal the app meant. A declared conflict is the app's answer, and
a check or foreign key refuses the same write every time.

Not taken:
- **Delivering a page's events one at a time:** that orders one page but not a webhook's copy racing a poll's, nor two
  pages, and it holds every connection's deliveries behind its slowest.
- **Retrying every `ErrorKind.Conflict`:** an app's own conflict is a refusal it chose, and retrying it would only spend the
  delivery's attempts before ending it failed.
