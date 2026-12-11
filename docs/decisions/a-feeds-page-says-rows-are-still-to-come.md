---
status: open
release: next
from: a consumer
---

# A feed's page says rows are still to come

Open, for [0.13.0](../roadmap.md#0130) if there's room, else the release after: `FeedPage.Pending` says rows matching the
query wait on a transaction still running, so a reader at the end of the feed knows to ask again soon rather than on a
fixed interval.

**Why:** `AfterAsync` hands nothing above the oldest running transaction, so an empty page reads the same whether nothing
is coming or a row is about to commit; a reader polls blind.
