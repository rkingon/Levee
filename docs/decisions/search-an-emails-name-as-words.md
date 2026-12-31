---
status: built
release: 0.32.2
from: a trial
---

# An email's name searched as words

`s.Email(x => x.Email, nameAsWords: true)` finds `maria.garcia370@example.com` whole, as `.Email(x => x.Email)` does, and by the
words of the part before its `@`: `maria.garcia`, `maria`, `garcia`, `mariag` as it's typed. Never by its domain: `example`,
`com`, and `co` as the last word find nothing of it. `.Email(x => x.Email)` is as it was, and `nameAsWords: false` is it.

- The name is the part before the last `@` (a domain holds none, a quoted name may), cut at the first `+`: `jo.smith+news@x`
  is found by `jo.smith`, never `news`, and whole with its tag. A value with no `@` has no name: it's found whole alone.
- Its words are any field's: typos forgiven where they have no digit, the last word a prefix, split and joined.
- The same field also in `Words` is refused as the model is built (`FieldTwice`): both would make words of it, and `Words` would
  bring back the domain's.
- Turned on, the table's search is filled again, a new generation beside the old one, which answers until it's ready, and
  `dotnet ef migrations add` writes the line for it. A table that doesn't use it keeps its definition and its words through an
  upgrade.

**Why:** `s.Words(x => x.Email).Email(x => x.Email)` found an address by its name, but by its domain too, and the last word
typed is a prefix: `co` matched every .com address, `gm` every Gmail one. A person searching by email types the name, or the
address whole.

Not taken:
- **A method of its own (`EmailName`):** it would have to be named beside `.Email` to be found, and could be declared without the
  address it's the name of.
- **A flag after the field (`.Email(...).NameAsWords()`):** it would apply to whichever field came last.
