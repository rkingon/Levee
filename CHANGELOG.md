# Changelog

## 0.32.2 (2026-12-30)

A search finds words typed together or apart: `maryann` finds Mary Ann, and `studio 54` finds Studio54. An email's name can be searched as words, with `s.Email(x => x.Email, nameAsWords: true)`.

### Levee.EntityFrameworkCore
- **A word typed together or apart finds the row**, under every `SearchTypos`, `None` included: `maryann` and `mary-ann` find
  Mary Ann, `northsta` as the last word finds North Star, `suite1500` finds Suite with 1500 in another field, and `studio 54`
  finds Studio54. Each part is three characters or more, never two digits apart, the letters' side four or more beside a digit,
  so `t1243` still finds no T1234 and `1500` is never 15 and 00. Ranked below the words as typed, as a word found inside
  another, above any typo. Read from the words already stored: upgrading (`UpgradeLeveeSchema`, or a migration replayed) fills
  nothing again, and a Host of the release before goes on answering through the same functions
  ([why](https://github.com/rkingon/Levee/blob/main/docs/decisions/search-words-typed-together-or-apart.md)).
- **`s.Email(x => x.Email, nameAsWords: true)` searches an email's name as words**, the part before its last `@` cut at a `+`
  tag: `maria.garcia`, `maria` and `garcia` find `maria.garcia370@example.com`, `example` and `co` don't; it's still matched
  whole. Turned on, its table's search is filled again and `dotnet ef migrations add` writes the line; the same field also in
  `Words` is refused as the model is built. `.Email(x => x.Email)` is unchanged
  ([why](https://github.com/rkingon/Levee/blob/main/docs/decisions/search-an-emails-name-as-words.md)).
- **A search runs with JIT off**, whose compiling could cost more than the search.

### Docs
- [Record search](https://github.com/rkingon/Levee/blob/main/docs/search.md#what-a-search-matches): words typed together or apart, and an email's name as words;
  [benchmarks](https://github.com/rkingon/Levee/blob/main/docs/benchmarks.md#words-typed-together-or-apart) of each against the build before.

