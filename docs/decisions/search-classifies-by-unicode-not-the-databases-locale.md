---
status: built
release: 0.32.0
from: an audit
---

# What a search counts as a letter, a digit and a case, whatever the database's locale

Built: every value searched and every search is split, classified and folded under one collation, ICU's root
(`pg_catalog."und-x-icu"`), never the database's own: a letter or a digit is Unicode's, of any script, and lower case is
Unicode's, on every image and in a database created `locale 'C'`. A word with a digit of any script in it (`١٢٣٤`, `१२३४`,
`ab٣d`) is found whole and never forgiven a mistake; digits of two scripts stay two (`١٢٣٤` isn't `1234`), as nothing
promised otherwise, though full-width digits fold to their ASCII ones by the compatibility decomposition every value goes
through. A final sigma is folded to a sigma: ICU lowers `Σ` by where it stands, so `ΟΣ` typed would be no prefix of `ΟΣΚΑΡ`
stored. A Postgres built without ICU is refused as search installs, with its fix.

**Why:** classified by the database's collation, a search answered by the server's C library: its `[[:digit:]]` is ASCII's
alone on glibc and musl alike, so `١٢٣٥` found a stored `١٢٣٤` as a typo, and in a database created `locale 'C'` every letter
past ASCII was dropped, so a Cyrillic or Greek name stored nothing and found nothing. ICU's root collation is in every
official image and managed host's Postgres, and its classes are Unicode's (its digits are Unicode's decimal digits, as .NET's
`char.IsDigit`). It costs a typo search on a tenant of 500,000 about a tenth more (32 to 35 ms), and a write or a fill nothing
measurable. The database decides what a digit is; digits Unicode adds later count once its ICU knows them, so the server's
ICU and .NET may disagree on the newest, and nothing in C# depends on agreeing.

Each generation records the collation's version it was folded under; `UpgradeLeveeSchema` fills a new one beside any folded
under another (ICU upgraded with the server), the old one answering until it's ready ([installing and
upgrading](../search.md#installing-and-upgrading)).

Not taken:
- **Refusing a database whose locale doesn't classify letters past ASCII:** it takes search from an app that could have it,
  for a choice of locale made for other reasons.
- **A class of letters and digits, and a case folding, of Levee's own:** a table of Unicode to keep up to date by hand, with
  a cost on every row's words, where Postgres already carries Unicode's.
