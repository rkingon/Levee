---
bump: minor
---

## Levee.EntityFrameworkCore
- **A filtered search reads past the first thousand candidates:** where the query's filters keep less than a page of the best
  thousand, `SearchAsync` ranks the best 10,000, then the best 100,000, until the page is full or every candidate is ranked, so a
  filter that drops the first thousand (archived rows named alike) still finds what it keeps. A page the first thousand fills
  is one statement, as before ([the guide](docs/search.md#a-page-and-when-its-capped)).
- **`Truncated` says rows the filters keep may have been left out:** a page short of its take past the ceiling of 100,000
  candidates. A full page is never truncated, however many candidates are behind it: `Rows.Count == take` is the sign more may
  match, where a broad search's full page once said `Truncated`.
- **Ties fall by the highest key first**, in the key column's own collation: newest first where keys are time-ordered, a text
  key in reverse alphabetical order ([why](docs/decisions/search-ties-list-the-highest-key-first.md)).
- `levee_search` answers up to 100,000 candidates where its limit asks for more than a thousand (none asked: a thousand).

## Docs
- **Record search:** an email searched as words and as an email is found by the part before the `@` and by its domain's words
  too, which suits few apps.
