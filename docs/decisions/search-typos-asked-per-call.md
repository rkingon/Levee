---
status: built
release: 0.32.0
from: a trial
---

# A search's call asks how many typos it forgives

`SearchAsync(text, take, SearchTypos typos, ct)` forgives the stricter of what the call asks and what the table declares
(`s.Typos(...)`), so a call never loosens the declaration; `SearchAsync(text, take, ct)` forgives what's declared. The
declared strictness is the table's newest declaration's, from the moment its migration commits, even while the generation it
replaces still answers. A value `SearchTypos` doesn't define is refused as `Typos` refuses it, and called directly,
`levee_search` answers `input.invalid` for a strictness it doesn't know. The usual read searches with `None` first and forgives
typos only where that found nothing.

**Why:** a search that forgives typos can't say which of its answers were typed and which were guessed: `rob` finds Bob, Roi and
Ron beside Rob, ranked only by how far each is. Asking none first gives the rows the person typed, and only when there are none
does a guess beat nothing. The declaration stays the ceiling, since a table declared strict (codes, names that differ by a
letter) is strict for a reason no single call knows.

Not taken:
- **A flag on each hit saying it was a typo:** the reader would still be handed the guesses mixed into a page capped at a
  thousand candidates, so the typed rows could be cut by the guessed ones.
