---
status: built
release: 0.32.0
from: apps
---

# A search box that finds a record from what someone half remembers

Built: `e.HasSearch(s => s.Words(...).Email(...).Phone(...).Code(...))` on a table one scope's,
`migrationBuilder.EnableDeclaredSearch(TargetModel)` in its migration, and `query.SearchAsync(text, take, ct)` answering a
`SearchPage<T>` best first. Typos are forgiven by optimal string alignment (a swap of neighbours is one mistake: none in one
or two letters, one in three to five, two beyond, never with a digit), the last word is a prefix, words match in any order
across fields with case, accents and punctuation ignored, and identifiers match whole by their own normalisation (an email's
case folded, `+` and `.` kept; a code folded; a phone's digits, whole or, from seven typed digits, as its end). Levee keeps the
words in tables of its own, in step with every write in its transaction, and the app's role reaches them only through a
function that answers the rows whose stored scope is the caller's, as the policy compares it, re-read from the table.

**Why:** every product ends up with a search box, and the versions written by hand compile while wrong: `%` and `_` read as
patterns, case and accents folded differently by the row and the query, and every search reading the whole table, since
row-level security keeps Postgres from using a trigram or pattern index under the policy (on a million rows, 160 to 540 ms
by hand against 12 to 36 ms here; [benchmarks](../benchmarks.md#record-search)).

Not taken:
- **A trigram index on the app's table, or a normalised column of the app's own**: under the policy Postgres can't use
  either, since neither `%` nor `LIKE` is leakproof, so a large tenant's search reads all its rows.
- **A search across tables in one call, synonyms, facets, embeddings, an external engine**: each a request of its own.
- **Full text over long prose** (word forms, phrases, highlights): a search of its own, on this foundation.
