---
status: built
release: 0.32.0
from: a trial
---

# A search's page: one statement, or its keys and then its rows?

Its keys, then its rows: `SearchAsync` takes the page's keys in one statement (the candidates left joined to the keys the
query's filters keep, ranked, `Take`n, with whether they were capped; again from more candidates where that left the page
short: [decision](search-candidates-capped-answered-as-a-page.md)), then reads those rows by key through the same query, and
puts them back in the search's order. So a row loads what it auto-includes and owns, the query's filters and the
table's policy hold on the second read too, and it's tracked and tagged as the query says. `IgnoreAutoIncludes` is taken,
as `AsNoTracking` is.

**Why:** a page read as one statement projected each row through its join to the candidates, which have no key of their
own, and EF can't read a collection (an auto-included one, or any `OwnsMany`) through a parent it can't identify: the search
of such an entity failed to translate. The second read is a lookup by primary key of at most 100 rows, under the same
policy, and the same for every entity, so one path serves all: none of the model needs to be read to choose between two.

What the two reads mean:
- **Between them** (read committed, another writer's commit), a row deleted or no longer kept by the filters is left out,
  never returned as it was, and the page isn't filled again from past its take. A row whose words changed but that the
  filters still keep is returned at its old rank as it is now, as a one-statement read returns a row that changes just after.
  Under repeatable read or serializable, both reads see one snapshot.
- **A required principal EF auto-includes** (a reference on the foreign key's side, its key required) is read by an inner
  join, so a row whose principal the caller can't see (its filter or its policy) is never returned by EF; the first read
  keeps only rows whose required auto-included principals are there, each of them and theirs, so the page is filled from the
  next rather than left short. A dependent, required or not, is left joined: hidden, its row is returned without it. With
  `IgnoreAutoIncludes`, no navigation is loaded (owned types still are, being part of the row), and none hides the row.
- **Tracked**, a row already tracked is returned as tracked, its local changes kept, as any tracked read returns it.

Not taken:
- **One statement where nothing needs a collection read, two where something does**: whether something does turns on the
  model's auto-includes, its owned types, recursively, and the query's `IgnoreAutoIncludes`; two paths to keep and prove for
  a primary-key lookup saved.
- **A key on the candidates' shape, so EF can identify them in one statement**: it changes every searching app's model
  snapshot, and still reads every auto-included collection through a join to a function's rows.
