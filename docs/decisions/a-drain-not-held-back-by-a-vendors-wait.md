---
status: built
release: 0.11.0
from: a consumer
---

# A drain held back by a handler waiting on a vendor

Built: a drain reads in passes, each up to a snapshot it takes as it opens, the records committed in it that the last
pass's didn't hold. A transaction still running then is read by a later pass once it commits, never skipped, and no drain
waits for it. Its cursor keeps the open pass beside what a drain read by before, and refuses a worker from before 0.11.0
in the middle of one ([The cursor](../events.md#the-cursor)).

**Why:** a consumer found its drains held back while a handler waited on a vendor. The drain didn't wait on the attempt's
lock: a job's unit takes that lock (`for share` on Oxbow's job row) before its handler runs, a row lock gives the
transaction an id, and a drain read only below the oldest transaction still running, cluster-wide. So any transaction
holding an id across a vendor's wait (the attempt's lock, a step write's key, a versioned write's hold) held back every
drain, whatever committed meanwhile. The wait wasn't the price of never skipping a record, only of a cursor that's one
position; a cursor that keeps the snapshot it read up to reads past a running transaction and reads that transaction once
it commits. The attempt's lock is unchanged: taken later, a superseded attempt could reach the vendor.

**Not changed:** an app's feed (`HasFeed`, `AfterAsync`) still reads below the oldest running transaction, and a
transaction held open across a vendor's wait still holds back Postgres's own horizon. Work that waits long runs outside
any transaction, as [a long step](../jobs.md#a-step-that-runs-for-minutes) does.
