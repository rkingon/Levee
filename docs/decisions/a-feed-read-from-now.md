---
status: open
release: next
from: a consumer
---

# A feed read from now

Open, for [0.13.0](../roadmap.md#0130) if there's room, else the release after: a cursor at what's committed now, so a
reader that only wants what comes next starts there without paging every row before it.

**Why:** `FeedCursor.Start` is before every row, and the only way to the end is to read to it; a live view opening on a
long feed pays for its whole history.
