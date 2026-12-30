---
status: built
release: 0.32.0
from: a trial
---

# How many candidates a search ranks before the app's filters

A thousand first, and more only while the filters haven't filled the page: `SearchAsync` ranks the best thousand candidates in
the caller's scope, left joins them to the rows the query's filters keep, and takes the page from those, so the filters are
applied before any limit (its rows are then read by key: [decision](search-page-reads-its-rows-by-key.md)). Where they keep
less than a page and more candidates are left, it ranks the best 10,000, then the best 100,000, taking the whole page afresh
from each in one statement. 100,000 is the ceiling: a page short of its take with candidates left past it says `Truncated`,
on an empty page too. A full page never does: it's the first rows the filters keep, wherever they fell.

**Why:** the candidates are found in Levee's tables, outside the table's policy, and each is read back from the table by its
key: a two-letter prefix in a tenant of 500,000 rows matches tens of thousands, and reading every one back costs what a
search by hand does. Ranking a thousand first keeps the common case (a page filled from them, or fewer candidates than that)
one statement, costing what it did. But a filter that drops the best thousand (archived rows, every one named alike, their
keys ranking them first) found nothing past them, and said only that the search was capped, though there was nothing more to
type. Each step works out every match again, so the steps grow tenfold: on 500,000 rows of one word, a filter keeping none
takes 0.9 to 1.5 s through the ceiling, against 2.4 to 4.5 s ranking all 500,000; a search box shouldn't hold a connection
longer ([benchmarks](../benchmarks.md#a-filter-keeping-few-of-a-broad-search)).

Not taken:
- **Reading on from the last candidate seen, a (rank, key) cursor across steps**: a page pieced from two snapshots, read
  committed, can hold rows never kept together (one archived and another unarchived between the steps), and the cursor is a
  new argument on every signature. Ranking the best N afresh re-reads at most a tenth more candidates per step (the matching
  is worked out again either way), and each page is one statement's.
- **One statement that lets Postgres stop at the page**: `levee_search` is a security definer function in plpgsql, never
  inlined, so it materializes every candidate it answers, each re-read under the policy; answering every one makes the common
  case of a broad search pay what the cap is there to bound.
- **Steps of a thousand**: a broad search whose filter keeps little would take hundreds of them.
- **Every candidate, as an `IQueryable` the app composes**: the cost of a broad search grows with every match.
- **The app's filter inside Levee's function**: it can't read the app's query.
