---
status: built
release: 0.32.0
from: an audit
---

# What a searched table's writes wait on

Search never makes one write wait on another over a word, nor deadlock with it, at any isolation, and refuses no write for
its isolation. A word can outlive a contended delete, kept in Levee's owner-only tables, until a later write or the Tool's
fill cleans it.

**Why:** a search is one line an app adds to a table's mapping, so it mustn't make the table's writes wait, deadlock or fail
where the table alone wouldn't. Common names and words like `inc` would otherwise become a lock per scope, held for whole
transactions; and a write insisting on dropping a word's last copy itself has to wait for whoever else holds it, which in a
busy table makes one-row writes the victims of others' deadlocks.

**The invariant**, once the writers commit: every committed posting (a row's use of a word, `levee_search_<n>_terms`) names a
live copy of its word (`levee_search_<n>_words`), by a foreign key; and every copy no posting names is listed as loose
(`levee_search_<n>_loose`). A search reads the copies of the scope's words for typos, prefixes and words inside words, then
their postings, so a copy no posting names changes no answer.

**How each write keeps it** (`levee_search_<n>_rows`, run by the table's statement triggers and by the fill):

- A write stores only the postings that changed: a posting a row keeps is never rewritten, and a row's postings are exact
  when its write commits.
- A word given to a row: its lowest copy no other writer holds for update is held for key share, skipping any held, and its
  new postings name that copy alone, held until the write commits; a word with none free gets a copy of its own. A word has
  copies, not one row with a unique key, so two writers giving a scope the same new word never meet.
- A copy a row's posting named, and the write took: where another posting of it is untouched (`xmax` 0: committed, and nobody
  has deleted it or begun to), it's in use, and whoever deletes that posting judges it then. Otherwise, under read committed,
  it's locked for update, skipping it if anyone holds it, and dropped if a statement begun after the lock sees no posting
  naming it: an adder holds its copy until it commits, so none can appear under the lock, and the foreign key's own check
  finds none. A copy it couldn't lock, or whose postings are still being deleted by a writer still open, is recorded loose.
  Under repeatable read and serializable, whose snapshot can't see a posting added since, it's recorded loose without being
  judged. Nothing here waits.
- Up to four loose entries are judged again by each read committed write, those least lately tried first, and every one noted
  before it began, once, by the Tool's fill (`FillSearch`), each skipping any entry or copy another holds. An entry leaves the
  list only if that cleanup read it, and only if its copy is gone, or in use (a posting of it live: no delete touched it, or
  its deleter rolled back), or dropped by it (held by it, and no posting names it). Any other is marked tried and stays, so
  entries that can't be cleared yet never hide one that can.
- Nothing locks a posting: only its row's writer deletes it, so a posting's `xmax` is that deleter's id, never a lock or a
  multixact, and whether it's live is its deleter's fate (none, or rolled back, by savepoint or whole transaction), asked of
  Postgres. A repeatable-read or serializable writer whose snapshot still shows a posting of a key it writes that a deleter
  committed since (the row deleted, the key used again) is refused as contention (`40001`), never taken as still there; that
  fate is settled when it asks, since a key is used again only once the old row's deleter has finished, the table's unique key
  waiting for it; that rests on the key being checked at once, so a table whose key is deferrable is refused at install (a read
  committed writer's diff rests on it too). Such a writer is refused too where it would add to a copy dropped since its snapshot, and, on a table still
  filling, where a batch of the fill committed since (it holds the generation's registry row).

**Why nothing is missed.** A copy dropped had no posting under its own lock, and no posting can name it after: an adder holds
the copy it names, found with skip locked, from before its insert until its commit (released with its insert where a
savepoint rolls back), so a dropper never locks a copy an adder is using, an adder passes over a copy a dropper holds, and a
repeatable-read adder whose snapshot shows a dropped copy is refused; truncation empties all four tables together, after
taking the table every writer and every cleanup takes first, so neither waits on it; a replaced generation is dropped whole.
A copy left with no posting is listed: of the writers that took its postings, the last to commit found no untouched posting,
or found one that a later writer took while it was still open, which in turn found none or another; whoever finds none
either drops the copy or records it, in the same transaction as its own delete. An entry leaves the list only by a cleanup
that read it: if its copy was gone or dropped, there's nothing to list; if it was in use, a posting of it was live and nobody
was deleting it, so whoever takes that posting later judges the copy again, by the argument above, and records it anew if
it's emptied, in an entry no earlier cleanup read.

**What an app writing only at repeatable read or serializable is left with:** every copy its deletes may empty is listed, and
its word kept, until a read committed write to the table (any writer's, an operation's or the fill's) or the Tool's
`FillSearch` judges it. The Tool runs `FillSearch` on every deploy; an app that wants a deleted value's words gone sooner runs
it as the owner on a schedule.

**What can still wait or deadlock:** only what the table alone would. Under serializable, Postgres may also refuse a write
sharing words with another as a read/write dependency (`40001`, to retry), since both read Levee's tables; reading the loose
list adds none, since only read committed writes read it.

**The fill gives way, by its structure.** It never waits on a lock an app's write holds while holding one that write could
want: it takes a batch's rows for share skipping any already held (coming back to them, at most a thousand outstanding, past
which it goes no further until some are let go); as it adds postings it takes their copies skipping any held, and it never
removes one; the registry row it locks first, holding nothing else; and it drops the generation it replaces in a batch
holding no row, taking the table's lock only if it's free at once. An app's write can wait for a batch (a row the batch
holds), never the reverse. A lock timeout of 100 ms on each batch, undone and retried after a pause holding nothing, is a
backstop, not the argument. It says, as a notice, when it's waiting on held rows.

**What it costs:** a write's foreign-key check, about 5 microseconds a posting (see [benchmarks](../benchmarks.md#record-search)).
Reads are unchanged. Judging a copy needs no index beyond the postings' own: the untouched check stops at its first untouched
posting, and the foreign key's check on a copy dropped reads the postings of its word.

Not taken:
- **Every write drops the copies it empties, waiting for whoever holds them** (built before this): exact at every commit, but
  a write emptying a copy waits for that copy's open writers, and a bulk rewrite, holding its rows when its trigger asks for
  the copies, crosses one-row writers into deadlocks. On a table of 5,000 rows and 3,000 words, 8 writers, one write in ten
  rewriting 20 to 100 rows: 0.4 to 2.9 deadlocks per 1,000 transactions on Levee's tables and a statement p99 near the
  one-second deadlock timeout on some runs (13 to 992 ms), against none and 6 to 12 ms now.
- **No dictionary, postings alone** (nothing shared, nothing to lock): a search's typo and inside-a-word candidates then come
  from the scope's distinct words read off the postings' index, by a loose index scan at about 2.3 microseconds a word. One
  typo word's candidates on Postgres 17: in a tenant of 65,720 words 152 ms against 5.5 ms; of 196,437 words 445 ms against
  10 ms; of 1,322 words 3.0 ms against 0.26 ms. A whole typo or common-name search of the 500,000-row tenant would take about
  200 ms (500 ms at 200,000 words), slower than `ILIKE` by hand (170 ms). Bounding the scan by length helps only words of up
  to five letters (two typos span most lengths) and gives up words found inside words.
- **One row per word, settled at commit** (statement triggers note words gained and lost; a deferred trigger settles them in
  one sorted pass, so locks last only for the commit): a repeatable-read remover still judges on an old snapshot, so it needs
  this foreign key, or every settler updating the word's row, which fails repeatable-read writers of a busy word whenever
  another touched it since their snapshot. `SET CONSTRAINTS ALL IMMEDIATE` would bring back in-statement locks, and a
  transaction's own typo search wouldn't find its new words until commit.
- **One word row with a unique key, every writer holding it for key share and a removal locking it for update** (as first
  built): any write that dropped a word other rows still used locked it for update until commit, making every writer of a
  common name wait, and crossing writers deadlock; two writers giving a scope the same new word met on its unique index;
  and repeatable read couldn't see a concurrent use, so any write dropping a word was refused there.
