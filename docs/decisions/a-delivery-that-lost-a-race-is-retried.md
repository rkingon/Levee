---
status: built
release: 0.12.0
from: a trial
---

# A delivery refused because another delivery of the same aggregate committed first

Built: a delivery whose hook's write may have lost a race to another delivery is retried, and its fresh run reads what won.
`store.stale` (the aggregate changed since the write read it) is retried with the delivery's attempts; `conflict` (the
store refused a duplicate of a unique key) is retried once, and refused `conflict` again on that fresh run, it ends the
delivery refused `conflict`. A race still lost on the delivery's last attempt ends it refused with its code, never
`inbound.attempts_spent`. A `conflict` the app declares under a code of its own, and `store.constraint`, end the delivery
refused at once.

**Why:** a page's deliveries run at once on the Host's workers, and so do a webhook's. Three statuses of one sent item, or
two first texts from one sender, are writes to one aggregate together. Each loser was refused for good, so a status never
reached the item, or a received text was dropped, though a fresh call would have read the winner and succeeded
([Concurrency, case by case](../aggregates.md#concurrency-case-by-case)). Both codes are Levee's own, made only by the
store, so a retry never repeats a refusal the app declared. A declared conflict is the app's answer, and a check or foreign
key refuses the same write every time.

The two codes resolve differently, so they're bounded differently. Postgres raises a unique violation only once the
duplicate's writer has committed, so the next run's read holds the winner's row, and every racer for that key finds it
then, however many there were: a duplicate on that fresh run is the write's own (a create the handler never looks before),
and retrying it would only spend the delivery's attempts and end it `inbound.attempts_spent`, its code hidden. A stale
write's racers resolve one a round instead: the first of N saves, and the other N-1 race again on their fresh runs, so a
second `store.stale` is as likely another racer's commit as the write's own, and bounding it at one retry would refuse the
third status of a page. Which attempt came before is read from the job's own record of it, the code Levee told Oxbow.

Not taken:
- **Delivering a page's events one at a time:** that orders one page but not a webhook's copy racing a poll's, nor two
  pages, and it holds every connection's deliveries behind its slowest.
- **Retrying every `ErrorKind.Conflict`:** an app's own conflict is a refusal it chose, and retrying it would only spend the
  delivery's attempts before ending it failed.
- **The store telling a lost race from the write's own duplicate:** a unique violation doesn't say whether its row was
  committed before the write read or after, and the transaction it would ask in has aborted.
