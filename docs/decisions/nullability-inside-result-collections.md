---
status: open
release: 0.0.1-alpha.3
from: an audit
---

# Nullability inside a result's collections

Open. Waits for an app that hits it; then the descriptor carries the contract's nullability at every depth. The
published catalog shows each of them as taking null (`?`), as the wire holds it, so the change that holds them shows as
one.

**Why:** A result, a stream's item, every non-generic record member, and a generic record's member whose type parameter
is constrained `class` or `notnull` are held to their declared nullability on the wire (`ResultNullable`,
`RespectNullableAnnotations`); a collection's elements, a dictionary's values, and a generic record's member typed by an
unconstrained type parameter (`Box<string>`'s `Item`) aren't, since the generator carries no nullability below the top.

A consumer asked in 0.0.1-alpha.6.1, seeing `list<Driver?>` for a `List<Driver>`: the catalog's `?` is what the wire
accepts today, so it stays until elements are held on the wire. Holding them refuses a `[null]` an input took before,
which `levee diff` names, rightly, as breaking (`x[] no longer takes null`), so it ships as a release's upgrade of its
own, not as a fix.
