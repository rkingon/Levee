---
status: held
release: 0.0.1-alpha.6.1
from: a consumer
---

# An app that parses its own scope key back into a tenant and a mode

Held: a key's parts are read as text, `context.Scope.Partition` and `context.Scope.Subscope`, made by
`WorkScope.Partitioned(partition, subscope)` ([how a key is split](scope-isolated-by-partition.md)). The app's own types for
them (a tenant's id, a mode) are its value objects, made from those as any value is made from what it's given.

**Why:** a key of the app's own type would have to flow through every place a scope is named (a principal, an
operation's input, a job, a process), each of them a string, for a parse the value object does once.
