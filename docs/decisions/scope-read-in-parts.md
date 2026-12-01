---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# An app that parses its own scope key back into a tenant and a mode

Built: `WorkScope.Partitioned(partition, subscope)` makes a key of two parts, and `context.Scope.Partition` and
`context.Scope.Subscope` read them back, split where the database's partition policy splits it, the first `:`. A
partition holding the separator is refused where the key is made.

Held: the parts are text. The app's own types for them (a tenant's id, a mode) are its value objects, made from
`Partition` and `Subscope` as any value is made from what it's given; a key of the app's own type would have to flow
through every place a scope is named (a principal, an operation's input, a job, a process), each of them a string today.

**Why:** a key with parts was parsed again wherever it was read (an admission, a router), each by its own copy of the
split, and a row meant for one mode was made by writing that mode's key by hand. With the structure in `WorkScope`, the
key is made one way and read one way, by the same rule the database's policy splits it by.
