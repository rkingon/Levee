---
status: built
release: 0.32.0
from: a trial
---

# What a fill leaves the planner of a searched table's writes

A fill analyzes the tables it fills (`levee_search_<n>_keys`, `_terms`, `_words` and `_loose`): as they grow, each time one
has doubled since its statistics were made, and once the fill is whole, every table holding a row, before the search is
ready, on every path that fills (the Tool's `FillSearch`, a small table's fill in its migration, a new generation filled
beside the one it replaces, an upgrade's refill). A migration replayed, `UpgradeLeveeSchema` and every `FillSearch` also
analyze a ready search whose tables have outgrown their statistics by a tenth or have none (one an earlier 0.32.0 build
filled, or a table searched from empty and loaded since). The Tool's fill analyzes between batches, in a transaction of its
own holding no row (in a batch, holding only the search's registry row, where that missed a lock or an earlier build's fill
is calling); a migration's, in the migration's transaction. Each takes the searched table's lock first and its tables' `share
update exclusive` lock (which every write passes), and waits for nothing: where autovacuum, another analyze or a truncate
holds one, it's tried again later. A table holding no row, or under ten pages, is left never analyzed. And a write reads only
the postings and copies of words it's about whatever its plans were cached for: its diff of postings is restricted to its
keys, each copy it may drop is locked by its whole key, and those it drops are deleted where they are, held.

**Why:** a fill made the tables from empty, and nothing told the planner: measured with 170,000 rows and six writers on
connections open throughout, a write took 1.1 ms before the search, 14 to 55 ms while it filled, and 75.6 ms after, every
table never analyzed, until an `ANALYZE` brought it to 2.5 ms at once. The plan at fault was a write's diff of its postings,
cached by each connection while the tables were near empty: a scan of `_terms` whole, hashed against the row's few postings.
A table searched from empty and loaded after had the same fault on connections that wrote while it was empty (1.5 ms before
the load, 43 ms after; the same scan of `_words` where a write drops a word's copy), with no fill to analyze it. A new
analyze changes the tables' statistics, which invalidates every session's plans for them, so open connections replan without
reconnecting; the statements that now name exactly what they read are planned on their indexes whatever was cached (on
Postgres 16 as on 17: 16 keeps only a leading `scope = any (...)` of two such restrictions as its index's condition). A table
holding no row, or under ten pages, is left as it is because the planner takes a never-analyzed table for ten pages, where
analyzed it would plan scans for what the table holds now and keep them cached as it's written from small (measured: a table
of 84 rows filled in its migration and analyzed, then loaded by the app, had each new word's copy looked up by a scan of
`_words` whole). Analyzing needs the tables' owner, which is what the fill already runs as (on a managed host, the login that
ran the migrations).

Not taken:
- **Every statement of a write planned anew each time (`plan_cache_mode = force_custom_plan` on the upkeep):** it holds
  whatever the statistics, but costs a write about 0.4 ms more and a bulk insert about half again, since every foreign key
  check of a posting is planned again too.
- **Sequential scans turned off for the upkeep (`enable_seqscan = off`):** a merge join over the whole index stays open to the
  planner, so it isn't a guarantee.
- **Leaving it to autovacuum:** its first analyze comes a minute or more after the fill, while every write waits on the
  plans made before it.

What a bulk load into a searched table costs is its upkeep, not its plans: 100,000 rows inserted in one statement into an
empty searched table take about seven times as long as into an unsearched one (4.8 s against 0.7), and in statements of
1,000 rows the same, the words made row by row and each posting's key checked; a set-based upkeep is a later release's.
