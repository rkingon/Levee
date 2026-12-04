---
status: built
release: 0.0.1-alpha.6.6
from: a consumer
---

# Everything after a cursor, over the app's own rows, never skipping one that commits late

Built: `e.HasFeed()` in the model makes a table a feed: a `levee_txid` column, which the migration EF writes for it adds
with an index on it and the key, and `EnableFeed(table, key)` in that migration, whose triggers set each insert's
`levee_txid` to its own transaction and refuse an update of it or of the key. `query.AfterAsync(cursor, take, ct)`
reads the entity's set and its filters past a `FeedCursor` in `(levee_txid, key)` order, and only below the oldest
transaction still running, as a drain reads the audit. The cursor is a contract value, opaque text on the wire. A row
is covered if it matches the query's filters from its insert through paging; one that comes to match later can be
behind the cursor already. No order of commit is promised.

**Why:** a consumer asked for "everything after this cursor" over its own rows. `where id > last` skips a row whose
transaction took a lower id and committed after a later one: the cursor has passed it for good. Every app that hands
out what's new writes this cursor, and only the drain's horizon makes it skip nothing.

Not taken:
- **Commit order** (a sequence taken at commit, logical decoding): a write serialized on one counter, or a replication
  slot per reader, for an order a reader rarely needs; what's promised is that nothing is skipped.
- **An append-only feed**: a feed's rows are edited (a message's delivery status); only their transaction and key are kept.
- **Any query shape**: a join or `SelectMany` can repeat a row, so one page could end between two equal cursor positions;
  `AfterAsync` takes the set with `Where` only, refused otherwise at run.
