---
bump: minor
---

## Levee.EntityFrameworkCore
- **`SearchAsync(text, take, SearchTypos typos, ct)`:** a call asks how many typos it forgives, and gets the stricter of that and
  the table's declared `Typos`, so `SearchTypos.None` finds a word only as typed; the usual read asks none first and forgives typos
  only where that found nothing ([the guide](docs/search.md#you-write)).
- **A whole number searched as words:** a `smallint`, `integer` or `bigint` field (nullable, or a value converted to one) is found by
  its digits; an enum stored as a number, a decimal, a date, a flag and a number as an identifier are refused with their fix, and a
  searched column changed from text to a number or back is named by a Host's start until its declaration is replayed.
- **A field as words and one identifier:** `s.Words(x => x.Phone).Phone(x => x.Phone)`; an address typed among other words is that
  word matched where it's the row's email whole.
- **A one-letter typo that keeps the first letter ranks above one that changes it:** `jon` ranks John above Ron.

## Docs
- **Record search:** Levee's search tables hold copies of the searched values, personal data included: backups, exports and
  erasure treat them as the table itself.
