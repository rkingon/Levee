---
status: open
release: 0.0.1-alpha.6.1
from: a consumer
---

# `catalog.json` shows a list's items as nullable (`list<Driver?>`) where the C# element isn't

Reproduced, and not a bug: the catalog shows what the wire accepts, and System.Text.Json holds a member and a result to
their nullability but not a collection's elements, so a caller may send `[null]` where the C# says `List<Driver>`. It's
[the open decision on nullability inside collections](nullability-inside-result-collections.md), which now has a
consumer: holding elements on the wire to their annotation, and the catalog then showing `list<Driver>`.

**Why:** the catalog's `?` is a promise the platform keeps on input; writing `list<Driver>` without refusing `[null]`
would publish a contract the wire breaks. Holding it is a change of its own: each list an input carries refuses a null
it took before, which `levee diff` names, rightly, as breaking for a caller built on the old catalog (`x[] no longer
takes null`), so it ships as its own release's upgrade, not as a fix.
