# Changelog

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
- **`SearchPage<T>`:** a page of a record search, best first, and whether its candidates were capped (`Truncated`).

### Levee.Cli
- **The Tool `dotnet levee new --tool` writes runs `LeveeSchema.FillSearch()`** last, once the grants are committed,
  writing each notice, so a search its migration left filling is ready before a Host starts. `dotnet levee dev` fills one
  itself for an app with no Tool, after `dotnet ef database update`.

### Levee.EntityFrameworkCore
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
  transaction; the Tool runs it after the migrations (see Upgrading for one written before 0.32.0). It gives way to the
  app's writes, passing over a row an open transaction holds and coming back to it, and says so in a notice while only
  those are left; and it drops every word a contended delete left that it can, without waiting.
- **`UpgradeLeveeSchema`** writes a search's code in place, safe to run again, a fill under way left where it was (unless
  folded under another ICU version, when it starts again). A changed
  declaration, or a server whose ICU folds under another version, fills a new generation while the old one answers, still
  kept by every write until the new one takes its place.
- A Host doesn't start while a declared search isn't installed as declared, kept by its triggers, under the isolation it was
  installed under, or runnable by the app's role.

### Levee.Testing
- `LeveePostgres` fills a searched table its migrations left filling, as the Tool does.

### Docs
- [Record search](https://github.com/rkingon/Levee/blob/main/docs/search.md), its benchmarks, and the Tool's fill step.

## 0.31.0 (2026-12-29)

An app's emails can be written as Razor components, set up by one command. `dotnet levee generate emails`, or `new --emails`, writes a project of templates on Mailboat, registers its renderer and holds each email to an accepted snapshot; the app references Mailboat itself, and no package of Levee's does.

### Levee.Cli
- **`dotnet levee generate emails`, and `new --emails`:** the app's emails as Razor components, on
  [Mailboat](https://github.com/rkingon/mailboat): `src/<App>.Emails` with a layout, a stylesheet and a first email (the
  sign-in code where a Host serves sign-in), its renderer registered by the Adapter project, a unit test holding each
  email to its accepted snapshot, and Mailboat's packages and tool pinned. The app references Mailboat itself; no package
  of Levee's does.
- `new`'s questions ask about emails, after sign-in, and the sign-in code's stub names the command.

### Docs
- [An email's templates](https://github.com/rkingon/Levee/blob/main/docs/providers.md#an-emails-templates), and its need in the brief.
