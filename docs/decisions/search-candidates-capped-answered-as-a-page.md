---
status: built
release: 0.32.0
from: the maintainer
---

# How many candidates a search ranks before the app's filters

A thousand: `SearchAsync` ranks at most a thousand candidates in the caller's scope, left joins them to the rows the query's
filters keep, and takes the page from those, so the filters are applied before any limit (its rows are then read by key:
[decision](search-page-reads-its-rows-by-key.md)). Past a thousand, the page's `Truncated` says rows the filters would
keep may have been left out, on an empty page too.

**Why:** the candidates are found in Levee's tables, outside the table's policy, and each is read back from the table by its
key: a two-letter prefix in a tenant of 500,000 rows matches tens of thousands, and reading every one back costs what a
search by hand does. A thousand keeps that bounded while a page of the best stays exact: the rows a filter keeps among the
best thousand are the first rows of every row it would keep, in order, so only a search too broad to be useful is cut, and
the page says so.

Not taken:
- **Every candidate, as an `IQueryable` the app composes**: the cost of a broad search grows with every match.
- **The app's filter inside Levee's function**: it can't read the app's query.
