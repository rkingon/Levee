---
status: built
release: 0.32.2
from: a trial
---

# A word typed together or apart

One typed word finds a row holding it as two words: `northstar` finds North Star, `maryann` and `mary-ann` find Mary Ann,
`suite1500` finds a row of Suite with 1500 in another field. Two neighbouring typed words find a row holding them as one:
`studio 54` finds Studio54, `mary ann` finds Maryann. On for every search, under every `SearchTypos`, `None` included, read from
the words already stored: nothing is filled again, and no write costs more.

- **A split** is the typed word's first part and the rest, two words of the row, in any of its fields. Each part is three
  characters or more; never cut between two digits (`1500` is never 15 and 00); where letters meet digits, the letters' side is
  four or more (`ord4589` is never a code's prefix and a number from another field; `t1243` never t and 1243). The rest is a
  prefix as the last word, from those three characters: `northsta` finds North Star, `norths` doesn't.
- **A join** is the two typed words as one stored word, whole, or its prefix where the second is the last word and could be a
  prefix alone (`north sta` finds Northstar). Never between two digits (`15 00` is never 1500), nor past a word's 64
  characters.
- The parts match exactly, or as that prefix: never with a typo, never inside another word. A code or a number is still never
  guessed: a word with a digit forgives no typo, `t1243` finds no T1234.
- Every typed word is still matched, each once: a row's words cost the cheapest way to cover every typed word, each by its own
  match or two neighbours by a joined word (`a b c` doesn't find a row of only `ab` and `bc`).

**Rank.** A split scores 2, as a word found inside another does; a join scores 2 for its two words. So the words as typed rank
first (exact 0, the last word's prefix 1), a split or a join with a word found inside another, and above any typo (3 or more):
every letter was typed, only a space differs, where a typo changes a letter.

**Under `None` first.** The documented read searches with `SearchTypos.None` and forgives typos only where that found nothing.
A split or a join keeps every letter typed, so it's found under `None`, and can stop the read before a typo would be tried:
`northstar maryann` finds North Star Mary Ann (two splits, 6) under `None`, where forgiving alone would rank Northstar Maryan
(a word exact, one typo, 5) above it. That's the read's own rule, letters as typed before letters changed, as it already is for a
word found inside another; called once forgiving, each row ranks by its score.

**Why:** a name typed with a space missing or added is a miss a typo can't forgive: `northstar` is no word stored, and too far
from `north` or `star` for one. Stored words carry no position, so it's read from the words as the search already reads them,
and the bounds keep it from guessing: a part of one or two characters, or a number cut in two, finds rows by
coincidence. Tried over 15,000 rows of names, companies, products, addresses and codes, the parts of three or more and the
letters' side of four kept every example and left these: a word of two of a row's words in different fields (`rosemary`, a Mary
at Rose Garden; `goodman`, a Man at Good Year; `newman`, a Man at New York Life; `johnston` as the last word, a John on Stone
St), and one in the other order (`leeann`, Mary-Ann Lee), since a row's words have no order to read. Each ranks below every row
with the word itself.

Not taken:
- **Splitting at any length:** `life` found Li at Santa Fe, `deann` a De with Mary-Ann, `stjohn` St John (right, but `t1243`
  then finds a T and 1243 in a street number).
- **Two splits of one word, or a join of three:** `vanderberg` as van der berg is rarer than the false matches each extra cut
  adds.
- **Stored word order:** it'd need positions kept with every word, a fill of every table, and a slower write.
