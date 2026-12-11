---
status: built
release: 0.13.0
from: a consumer
---

# A feed's page says rows are still to come

Built: `FeedPage<T>(Rows, Next, Pending)`. `Pending` says rows the query keeps are committed past the page but held back
behind an older transaction still running, so a reader at the end of the feed asks again soon rather than on a fixed
interval. It's read in the page's own statement, the same filters, cursor and horizon inverted, so of one snapshot with
its rows in read committed too, and an empty page answers it as a full one does. A row a running transaction writes is
unseen until it commits, and a write's own inserts, which it sees, aren't committed: false says only that nothing
committed is waiting. A page whose `Pending` is true keeps nothing of any `[Cached]` read it's part of, since what's held
back shows once the older transaction ends, and one that rolls back moves no generation. `Pending` is positional, so a
mapping to another page (`new FeedPage<NoteView>(rows, page.Next)`) that drops it fails to build rather than reading
false.

**Why:** `AfterAsync` hands nothing above the oldest running transaction, so an empty page read the same whether nothing
was coming or a row was about to commit, and a reader polled blind.

Not taken: a second statement for the flag. In read committed (a write reading its feed) a row could commit, change or go
between the two, and the flag would describe another snapshot than the rows.
