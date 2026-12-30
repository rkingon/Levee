---
bump: minor
---

## Levee
- **`SearchPage<T>`:** a page of a record search, best first, and whether its candidates were capped (`Truncated`).

## Levee.EntityFrameworkCore
- **Record search:** `e.HasSearch(s => s.Words(...).Email(...).Phone(...).Code(...))` on a table one scope's,
  `migrationBuilder.EnableDeclaredSearch(TargetModel)` in its migration, and `query.SearchAsync(text, take, ct)`: typos
  forgiven (a swap of neighbours one mistake), the last word a prefix, words in any order across fields with case, accents
  and punctuation ignored, identifiers matched whole by their own normalisation, a phone also by its end from seven digits;
  ranked, with the app's filters applied before the page, in one statement. Letters, digits and case are Unicode's, of any
  script, whatever the database's locale (folded under ICU's root collation, so the server needs ICU, as the official
  images and managed hosts have). On a million rows, 12 to 40 ms where a search by hand takes 165 to 560 ms. A table under
  any other isolation is refused with its fix.
- Search never makes one write wait on another over a word, nor deadlock with it: writers of rows sharing a word, a common
  name included, and two giving a scope the same new word never meet in Levee's tables. Read committed, repeatable read and
  serializable writes all keep the words exactly, refused only as contention to retry (`40001`) under the last two. A word a
  contended or repeatable-read delete leaves finds nothing, and is dropped by a later read committed write or `FillSearch`.
- **`LeveeSchema.FillSearch()`:** fills a searched table its migration left filling (more than 10,000 rows), a batch per
  transaction; the Tool runs it after the migrations. It gives way to the app's writes, passing over a row an open
  transaction holds and coming back to it, and says so in a notice while only those are left; and it drops every word a
  contended delete left that it can, without waiting.
- **`UpgradeLeveeSchema`** writes a search's code in place, safe to run again, a fill under way left where it was (unless
  folded under another ICU version, when it starts again). A changed
  declaration, or a server whose ICU folds under another version, fills a new generation while the old one answers, still
  kept by every write until the new one takes its place.
- A Host doesn't start while a declared search isn't installed as declared, kept by its triggers, under the isolation it was
  installed under, or runnable by the app's role.

## Levee.Testing
- `LeveePostgres` fills a searched table its migrations left filling, as the Tool does.

## Docs
- [Record search](https://github.com/rkingon/Levee/blob/main/docs/search.md), its benchmarks, and the Tool's fill step.
