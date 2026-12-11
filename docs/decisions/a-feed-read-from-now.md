---
status: built
release: 0.13.0
from: a consumer
---

# A feed read from now

Built: `db.Notes.NowAsync(ct)`, the cursor after exactly what's committed in the reader's snapshot (a read operation's
own, taken by its first statement, so after what the rest of that read saw). A page past it hands every row committed
after, a transaction running then included however long it runs, and none committed before, without reading them. The
cursor carries the snapshot's end and the transactions running below it, the reader's own uncommitted one among them,
until a page passes the last of them; past that it's an ordinary cursor. A cursor's "every row of this transaction" is
said in the cursor's text, never by a smallest key, which no key type shares. Cursors handed out before keep their
meaning. It's refused on a standby, whose snapshot doesn't name what's running.

**Why:** `FeedCursor.Start` is before every row, and the only way to the end was to read to it; a live view opening on a
long feed paid for its whole history.

Not taken: a cursor at the feed's horizon. With one write open and a later one committed, a cursor made then must still
hand the first, so paging from the horizon hands the later one again: every row behind the oldest running transaction,
with no age bound, replayed, and an `HxFeed` appends each one it's sent. The exact boundary costs length instead: each
transaction running at now is its distance from the next one, a digit or two apiece for writes that began together and
up to twenty for one that began long before, so a dozen writes in flight add a few dozen characters, and every connection
of a server at its default 100 mid-write stays under 3 KB.
