---
status: built
release: next
from: an audit
---

# What a searched table's writes wait on

A searched table's writes wait on each other, and deadlock, no more than the same table unsearched does, except where a word
is at its last uses in a scope; at every isolation, with no write refused for its isolation.

**Why:** a search is one line an app adds to a table's mapping, so it mustn't make the table's writes wait, deadlock or fail
where the table alone wouldn't. Common names and words like `inc` would otherwise become a lock per scope, held for whole
transactions.

**The invariant**, once the writers commit: every committed posting (a row's use of a word, `levee_search_<n>_terms`) names a
live copy of its word (`levee_search_<n>_words`), by a foreign key; and every word kept has a posting whose deletion hasn't
committed. A search reads the copies of the scope's words for typos, prefixes and words inside words, then their postings.

**How each write keeps it** (`levee_search_<n>_rows`, run by the table's statement triggers and by the fill):

- A write stores only the postings that changed: a posting a row keeps is never rewritten.
- A word given to a row: its lowest copy no removal holds for update is held for key share, and its new postings name that
  copy alone; a word with none free gets a copy of its own. A word has copies, not one row with a unique key, so two writers
  giving a scope the same new word never meet, and none waits: key share never waits on key share.
- A word a row lost (and the write gave none): judged by word, all its copies at once. Where any posting of it is untouched
  (`xmax` 0: committed, and nobody has deleted it or begun to), its copies are held for key share and that's asked again once
  held. Otherwise its copies are locked for update, which waits for every open writer holding one, and dropped unless a
  posting of the word is left: under read committed, as a statement begun after the lock sees them; under repeatable read and
  serializable, whose snapshot is older than the lock, by the foreign key's own check, which reads the latest rows (Postgres
  16 and 17: a use deleted by a transaction committed since, under a released savepoint too, lets a copy go; one whose
  deleter rolled back, or one added since, keeps it). A copy left with no posting while its word has others on another copy
  stays until the word's last use: it holds nothing of a value no row has.
- A repeatable-read or serializable writer holds its rows' postings as its snapshot shows them, and, on a table still filling,
  the generation's registry row: a posting deleted since (its row deleted, its key used again) or a batch of the fill
  committed since is a serialization failure (`40001`), never something taken as it was.

**Who may wait, and why.** A write never waits on a word that had an untouched use when the removal it waits behind began.
Only a writer that finds a word with no untouched use, or none it can see, locks its copies for update: it waits for the
word's open writers, and until it commits, writers taking a use of that word wait for it (writers adding one take another
copy). If one of those it waited for gave the word a new use meanwhile, it still holds the word until it commits, so writers
of that word wait for that commit: the word had one committed use left when the removal began, the removal and the addition
truly overlapped, and only that word's writers wait, only until the removal commits. Two such writers can deadlock (`40P01`),
for instance each dropping one of a word's last two uses at once, or two words' last uses in crossed orders. Under repeatable
read, "untouched" is as its snapshot sees it; under serializable, Postgres may also refuse a write sharing words with
another as a read/write dependency (`40001`, to retry), since both read Levee's tables. A posting whose deletion was rolled
back, or that a repeatable-read writer of its own row holds, has a nonzero `xmax`, so its word may take the locking path: at
worst an extra wait, never a wrong answer.

Declined: letting go of the update lock once a word turns out to have gained a use while it was waited for. That needs the
lock taken in a subtransaction, rolled back when the word is in use: every ordinary removal of a word's last use (a unique
surname deleted) would then pay a subtransaction, and a transaction of more than 64 such statements overflows Postgres's
cache of them, slowing every other session's snapshots while it runs. A common cost, to cure a rare wait.

**The fill gives way, by its structure.** It never waits on a lock an app's write holds while holding one that write could
want: it takes a batch's rows for share skipping any already held (coming back to them, at most a thousand outstanding, past
which it goes no further until some are let go); as it adds postings it takes their copies skipping any held, and it never
removes one (a row's postings are kept exact by its triggers, so the fill only adds what's missing); the registry row it
locks first, holding nothing else; and it drops the generation it replaces in a batch holding no row, taking the table's lock
only if it's free at once. An app's write can wait for a batch (a row the batch holds), never the reverse, so no cycle can
include both. A lock timeout of 100 ms on each batch, undone and retried after a pause holding nothing, is a backstop, not the
argument. It says, as a notice, when it's waiting on held rows.

**What it costs:** a write's foreign-key check, about 5 microseconds a posting (see [benchmarks](../benchmarks.md#record-search)).
Reads are unchanged. A word's last use judged needs no index beyond the postings' own: the untouched check stops at the first
untouched posting of the word, and a copy is dropped only when the word has no posting, so the foreign key's check finds none.

Not taken:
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
