---
status: built
release: 0.32.0
from: the maintainer
---

# Rows a search ranks alike: which first?

The highest key first, in the key column's own collation: newest first where keys are time-ordered (a UUIDv7, an identity),
and a text key in reverse alphabetical order. It's the order `_find` ranks and caps in, and the page's.

**Why:** rows that tie are most often people or things of one name, and with keys that grow over time the highest is the
newest record, the one a search box is most often after. Falling by the lowest key, the oldest of a common name came first
and took every step's cap. The key's own collation, not ordinal's, so a page is in the order the app's own `ORDER BY` of the
column gives.

Not taken:
- **A secondary sort the app declares** (a date, a status): a column of the app's in Levee's ranking, kept beside every word;
  open if an app asks.
