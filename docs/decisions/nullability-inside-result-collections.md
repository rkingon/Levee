---
status: open
release: 0.8.0
from: an audit
---

# Nullability inside a result's collections

Slotted into 0.9.0, among the gaps an audit found, as an upgrade of its own: the descriptor carries the contract's nullability
at every depth, and the wire holds a collection's elements, a dictionary's values and a generic member to it. The
published catalog shows each of them as taking null (`?`) until then, as the wire holds it, so the change shows as one.

**Why:** A result, a stream's item, every non-generic record member, and a generic record's member whose type parameter
is constrained `class` or `notnull` are held to their declared nullability on the wire (`ResultNullable`,
`RespectNullableAnnotations`); a collection's elements, a dictionary's values, and a generic record's member typed by an
unconstrained type parameter (`Box<string>`'s `Item`) aren't, since the generator carries no nullability below the top.

A consumer asked in 0.0.1-alpha.6.1, seeing `list<Driver?>` for a `List<Driver>`: the catalog's `?` is what the wire
accepts today, so it stays until elements are held on the wire. Holding them refuses a `[null]` an input took before,
which `levee diff` names, rightly, as breaking (`x[] no longer takes null`), so it ships as a release's upgrade of its
own, not as a fix.
