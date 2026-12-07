---
status: built
release: 0.9.0
from: an audit
---

# Nullability inside a result's collections

Built: the contract wire holds null to the contract at every depth, a collection's elements, a dictionary's values and a
generic record's member typed by its parameter included (`Box<string>`'s `Item` takes none, `Box<string?>`'s does), and
the catalog publishes each place as it's held. An input, a route's body or a stream's subscription with a null where the
contract takes none is `invalid_input`, naming where; a result, a stream's item or a tracked event holding one is the
handler's bug, and a client reading one is answered unread. The generator carries the result's nullability below its top
on its descriptor, which no type holds at run time; a process's input and a step's result are held by their type alone,
so their own type's arguments take null, and the catalog says so. Schemas say the same.

**Why:** A result, a stream's item, every non-generic record member, and a generic record's member whose type parameter
was constrained `class` or `notnull` were held to their declared nullability on the wire (`ResultNullable`,
`RespectNullableAnnotations`); a collection's elements, a dictionary's values, and a generic record's member typed by an
unconstrained type parameter weren't, since `List<string>` and `List<string?>` are one type at run time, so the catalog
showed them taking null (`list<Driver?>` for a `List<Driver>`), as a consumer asked about in 0.0.1-alpha.6.1. Holding
them refuses a `[null]` an input took before, which `levee diff` names, rightly, as breaking (`x[] no longer takes null`),
so it shipped as an upgrade of its own.
