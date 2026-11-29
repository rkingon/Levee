---
status: built
release: 0.0.1-alpha.5
from: an audit
---

# A value object's default is refused on the wire

Levee's contract wire refuses to write a struct value object's `default` as anything its `[ValueObject]` doesn't say it's
written as (a `null` where it's a string, or whatever its converter throws on a value it never expected): an `internal`
failure, its run-time check naming the type and the fix. A result carrying one rolls back; an input sent typed with one
runs nothing. A default its converter writes as its scalar (a count of 0) is written as it is, and reading was already
held: `null` or a member left out where the member takes none is refused before the converter sees it.

**Why:** A struct always has `default`, which no parse made, from `new T()`, an unassigned field or a `default` literal.
Its converter wrote it as `null` against a schema that says a string, so every client was answered what the catalog says
can't be. A guard in each app's converter is one to forget; Levee's wire is where every value object is written.
