# Changelog

## 0.32.1 (2026-12-30)

`dotnet ef migrations add` writes a search's line itself. A search added, changed or removed used to leave an empty migration, which reads as nothing to do; now its `Up` gets `migrationBuilder.EnableDeclaredSearch(TargetModel)`, with nothing for an app to set up.

### Levee.EntityFrameworkCore
- **`dotnet ef migrations add` writes `migrationBuilder.EnableDeclaredSearch(TargetModel);` into the migration's `Up`**,
  last, whenever what a search installs changed since the snapshot (a search added, changed or removed, a searched column
  or the key renamed or retyped, Levee's schema moved), where it wrote an empty migration; a migration where no search
  changed gets none, and `Down` never does. Where the same `Up` makes a searched table or changes its declared isolation,
  a comment above the line says the table's isolation goes there. Levee's package names its design-time services in each
  project compiled against it, so an app configures nothing; a migration with the line by hand already is unchanged
  ([why](https://github.com/rkingon/Levee/blob/main/docs/decisions/search-line-written-by-ef.md)).
- **A searched table with no isolation is refused by its migration saying its isolation goes above
  `EnableDeclaredSearch(TargetModel)`**, naming `EnableDeclaredIsolation(TargetModel)` or `EnableScopeIsolation(...)`.

### Docs
- [Record search](https://github.com/rkingon/Levee/blob/main/docs/search.md#you-write): `dotnet ef migrations add` writes the search's line, and what it's for.

## 0.32.0 (2026-12-30)

Record search: a search box finds a record from whatever someone half remembers. `e.HasSearch(...)` names the fields a table's rows are found by, one line in a migration installs it, and `SearchAsync` answers a page, best first: typos forgiven, words in any order, the last one a prefix, case, accents and punctuation ignored, and emails, phones and codes matched by their own normalisation, never another tenant's row. It covers tables held to one scope; any other isolation is refused with its fix, for now.

**Upgrading:**

- **A Tool written before 0.32.0 adds `LeveeSchema.FillSearch()`, or a search on a table of more than 10,000 rows never
  becomes ready:** its migration leaves it filling, and a Host doesn't start on it (`customers: still filling`). Add, as
  the owner, after the migrations and outside any transaction of the Tool's own (the scaffold's runs it last, once the
  grants are committed, on the same `connection`):
  ```csharp
  connection.Notice += (_, e) => Console.WriteLine(e.Notice.MessageText);
  await using (var fill = new NpgsqlCommand(LeveeSchema.FillSearch(), connection) { CommandTimeout = 0 })
  {
      await fill.ExecuteNonQueryAsync();
  }
  ```
  It does nothing in an app declaring no search, so it's safe to add before any. An app's first search needs no
  `UpgradeLeveeSchema()`: its migration's `EnableDeclaredSearch(TargetModel)` installs everything it needs on a 0.31.0
  schema. EF writes the migration empty (a search is no column); its `Up` gets that line by hand, after the table's
  isolation.

### Levee
- **`SearchPage<T>`:** a page of a record search, best first, and whether rows the query's filters keep may have been left out
  (`Truncated`: the page is short past the ceiling of 100,000 candidates). A full page is never truncated: `Rows.Count == take`
  is the sign more may match.

### Levee.Cli
- **The Tool `dotnet levee new --tool` writes runs `LeveeSchema.FillSearch()`** last, once the grants are committed,
  writing each notice, so a search its migration left filling is ready before a Host starts. `dotnet levee dev` fills one
  itself for an app with no Tool, after `dotnet ef database update`.

### Levee.EntityFrameworkCore
- **Record search:** `e.HasSearch(s => s.Words(...).Email(...).Phone(...).Code(...))` on a table one scope's,
  `migrationBuilder.EnableDeclaredSearch(TargetModel)` in its migration, and `query.SearchAsync(text, take, ct)`: typos
  forgiven (a swap of neighbours one mistake), the last word a prefix, words in any order across fields with case, accents
  and punctuation ignored, identifiers matched whole by their own normalisation, a phone also by its end from seven digits;
  ranked, with the app's filters applied before the page. Letters, digits and case are Unicode's, of any
  script, whatever the database's locale (folded under ICU's root collation, so the server needs ICU, as the official
  images and managed hosts have). On a million rows, 12 to 40 ms where a search by hand takes 165 to 560 ms. A table under
  any other isolation is refused with its fix.
- **`SearchAsync(text, take, SearchTypos typos, ct)`:** a call asks how many typos it forgives, and gets the stricter of that and
  the table's declared `Typos`, so `SearchTypos.None` finds a word only as typed; the usual read asks none first and forgives typos
  only where that found nothing ([the guide](https://github.com/rkingon/Levee/blob/main/docs/search.md#you-write)). A one-letter typo that keeps the first letter ranks
  above one that changes it: `jon` ranks John above Ron.
- **A whole number searched as words:** a `smallint`, `integer` or `bigint` field (nullable, or a value converted to one) is found by
  its digits. An enum stored as a number, a decimal, a date, a flag and a number as an identifier are refused with their fix.
- **A field as words and one identifier:** `s.Words(x => x.Phone).Phone(x => x.Phone)`; an address typed among other words is that
  word matched where it's the row's email whole.
- **A filtered search reads past its best thousand candidates:** where the query's filters keep less than a page of them,
  `SearchAsync` ranks the best 10,000, then the best 100,000, until the page is full or every candidate is ranked. A page the
  first thousand fills is one ranking ([the guide](https://github.com/rkingon/Levee/blob/main/docs/search.md#a-page-and-when-its-capped)).
- Ties fall by the highest key first, in the key column's own collation: newest first where keys are time-ordered, a text key in
  reverse alphabetical order.
- A search reads its page's keys, then its rows by key through the same query, in the search's order: what a row
  auto-includes or owns is loaded, the query's filters, tracking and tags are kept, and the policy holds on both reads. A row
  deleted or no longer kept between the two is left out.
- Search never makes one write wait on another over a word, nor deadlock with it: writers of rows sharing a word, a common
  name included, and two giving a scope the same new word never meet in Levee's tables. Read committed, repeatable read and
  serializable writes all keep the words exactly, refused only as contention to retry (`40001`) under the last two. A word a
  contended or repeatable-read delete leaves finds nothing, and is dropped by a later read committed write or `FillSearch`.
- **`LeveeSchema.FillSearch()`:** fills a searched table its migration left filling (more than 10,000 rows), a batch per
  transaction; the Tool runs it after the migrations (see Upgrading for one written before 0.32.0). It gives way to the
  app's writes, passing over a row an open transaction holds and coming back to it, and says so in a notice while only
  those are left; and it drops every word a contended delete left that it can, without waiting. Every fill, a migration's
  included, analyzes the tables it fills as they grow and before the search is ready, waiting for no lock, and a write's
  statements stay on their indexes whatever the statistics say, so writes stay fast after a fill or a bulk load.
- **`UpgradeLeveeSchema`** writes a search's code in place, safe to run again, a fill under way left where it was (unless
  folded under another ICU version, when it starts again). A changed
  declaration, or a server whose ICU folds under another version, fills a new generation while the old one answers, still
  kept by every write until the new one takes its place.
- A Host doesn't start while a declared search isn't installed as declared, kept by its triggers, under the isolation it was
  installed under, or runnable by the app's role.

### Levee.Testing
- `LeveePostgres` fills a searched table its migrations left filling, as the Tool does.

### Docs
- [Record search](https://github.com/rkingon/Levee/blob/main/docs/search.md), its benchmarks, and the Tool's fill step. Levee's
  search tables hold copies of the searched values, personal data included: backups, exports and erasure treat them as the
  table itself.
