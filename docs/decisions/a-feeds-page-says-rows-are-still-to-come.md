---
status: open
release: next
from: a consumer
---

# A feed's page says rows are still to come

Open, for [0.13.0](../roadmap.md#0130) if there's room, else the release after: `FeedPage.Pending` says committed rows matching
the query are held back behind an older transaction still running, so a reader at the end of the feed knows to ask again
soon rather than on a fixed interval. It can't see a row that running transaction itself writes: false says only that
nothing committed is waiting.

**Why:** `AfterAsync` hands nothing above the oldest running transaction, so an empty page reads the same whether nothing
is coming or a row is about to commit; a reader polls blind.
